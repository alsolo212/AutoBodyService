using AutoBodyService.Application.Profiles;
using Microsoft.AspNetCore.Identity;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.Notifications;
using Microsoft.EntityFrameworkCore;
using AutoBodyService.Application.Authentication;
using Npgsql;

namespace AutoBodyService.Infrastructure.Identity;

public sealed class ProfileService(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, ApplicationDbContext db, TimeProvider clock, INotificationRealtimePublisher? publisher = null) : IProfileService
{
    public async Task<OwnProfile?> GetAsync(string userId)
    {
        var user = await users.FindByIdAsync(userId);
        return user is null || user.IsBlocked ? null : new OwnProfile(user.Name, user.PhoneNormalized, user.Language);
    }

    public async Task<ProfileUpdateResult> UpdateNameAsync(string userId, string name)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.IsBlocked) return ProfileUpdateResult.NotFound;
        user.Name = name;
        var result = await users.UpdateAsync(user);
        return result.Succeeded ? ProfileUpdateResult.Success : ProfileUpdateResult.Conflict;
    }

    public async Task<ProfileUpdateResult> UpdateLanguageAsync(string userId, string language)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.IsBlocked) return ProfileUpdateResult.NotFound;
        if (user.Language == language) return ProfileUpdateResult.Success;
        user.Language = language;
        var result = await users.UpdateAsync(user);
        return result.Succeeded ? ProfileUpdateResult.Success : ProfileUpdateResult.Conflict;
    }

    public async Task<PhoneChangeResult> ChangePhoneAsync(string userId, string expectedPhone, string newPhone, string currentPassword)
    {
        var phone = PhoneNumberNormalizer.Normalize(newPhone);
        if (phone is null) return PhoneChangeResult.InvalidPhone;
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.IsBlocked) return PhoneChangeResult.NotFound;
        if (user.PhoneNormalized != expectedPhone) return PhoneChangeResult.Conflict;
        if (!(await signIn.CheckPasswordSignInAsync(user, currentPassword, lockoutOnFailure: true)).Succeeded)
            return PhoneChangeResult.InvalidPassword;
        if (phone == user.PhoneNormalized) return PhoneChangeResult.InvalidPhone;
        var existing = await users.FindByNameAsync(phone);
        if (existing is not null && existing.Id != user.Id) return PhoneChangeResult.PhoneTaken;

        // Update all Identity representations and invalidate old cookies in one optimistic-concurrency save.
        user.UserName = phone;
        user.PhoneNumber = phone;
        user.PhoneNormalized = phone;
        user.PhoneNumberConfirmed = false;
        user.SecurityStamp = Guid.NewGuid().ToString();
        try
        {
            var result = await users.UpdateAsync(user);
            if (result.Succeeded) return PhoneChangeResult.Success;
            if (result.Errors.Any(error => error.Code == users.ErrorDescriber.DuplicateUserName(phone).Code))
                return PhoneChangeResult.PhoneTaken;
            return PhoneChangeResult.Conflict;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_AspNetUsers_PhoneNormalized" or "UserNameIndex" })
        {
            return PhoneChangeResult.PhoneTaken;
        }
    }

    public async Task<PasswordChangeResult> ChangePasswordAsync(string userId, string currentPassword, string newPassword)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.IsBlocked) return PasswordChangeResult.NotFound;
        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal)) return PasswordChangeResult.Invalid;

        // Identity uses this same DbContext; its save and the notification share one transaction.
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync() : null;
        var mustChangePassword = user.MustChangePassword;
        user.MustChangePassword = false;
        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (result.Succeeded)
        {
            var eventId = Guid.NewGuid();
            NotificationEvents.Add(db, userId, null, NotificationAudience.Personal, "PasswordChanged", new NotificationText("Пароль змінено", "Пароль изменён"),
                new NotificationText("Пароль вашого облікового запису змінено. Якщо це були не ви, зв’яжіться з адміністрацією.", "Пароль вашего аккаунта изменён. Если вы его не меняли, свяжитесь с администрацией."),
                clock.GetUtcNow(), $"password-change:{eventId}:{userId}");
            var recipients = NotificationDispatch.PendingRecipients(db);
            await db.SaveChangesAsync();
            if (transaction is not null) await transaction.CommitAsync();
            await NotificationDispatch.AfterCommitAsync(publisher, recipients);
            return PasswordChangeResult.Success;
        }
        user.MustChangePassword = mustChangePassword;
        return result.Errors.Any(error => error.Code == users.ErrorDescriber.ConcurrencyFailure().Code)
            ? PasswordChangeResult.Conflict : PasswordChangeResult.Invalid;
    }
}
