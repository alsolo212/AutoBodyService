using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.Notifications;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class AppointmentCreationStore(ApplicationDbContext db, IInspectionSlotsService slots, TimeProvider clock, INotificationRealtimePublisher? publisher = null) : IAppointmentCreationStore
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public async Task<CreateAppointmentResult> SaveIfAvailableAsync(CreateAppointmentCommand command, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // All booking writers serialize on the same row that schedule updates modify.
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM \"InspectionSchedules\" WHERE \"Id\" = 1 FOR UPDATE", cancellationToken);
        if (!await db.Users.AnyAsync(u => u.Id == command.OwnerId && !u.IsBlocked && !u.MustChangePassword, cancellationToken))
            return new(CreateAppointmentStatus.Unauthorized);
        var guest = command.GuestName is not null || command.GuestPhone is not null;
        if (guest && !await (from membership in db.UserRoles join role in db.Roles on membership.RoleId equals role.Id
            where membership.UserId == command.OwnerId && (role.Name == ApplicationRoles.Admin || role.Name == ApplicationRoles.SuperAdmin)
            select role.Id).AnyAsync(cancellationToken)) return new(CreateAppointmentStatus.Unauthorized);
        var now = clock.GetUtcNow();
        var appointment = CreateAppointmentService.Build(command, now);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(appointment.InspectionStartUtc, Zone).DateTime);
        var end = new DateOnly(today.Year, today.Month, 1).AddMonths(2);
        if (localDate < today || localDate >= end || !(await slots.GetAvailableAsync(localDate, cancellationToken)).Any(s => s.StartUtc == appointment.InspectionStartUtc))
            return new(CreateAppointmentStatus.Unavailable);
        if (appointment.InspectionStartUtc <= now) return new(CreateAppointmentStatus.Unavailable);
        if (!guest)
        {
            var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);
            var toUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.AddDays(1).ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);
            if (await db.Appointments.CountAsync(a => a.UserId == command.OwnerId && a.CreatedAtUtc >= fromUtc && a.CreatedAtUtc < toUtc, cancellationToken) >= 10)
                return new(CreateAppointmentStatus.DailyLimit);
        }
        db.Appointments.Add(appointment);
        var admins = await (from user in db.Users.AsNoTracking()
                            join userRole in db.Set<IdentityUserRole<string>>() on user.Id equals userRole.UserId
                            join role in db.Roles on userRole.RoleId equals role.Id
                            where !user.IsBlocked && (role.Name == ApplicationRoles.Admin || role.Name == ApplicationRoles.SuperAdmin)
                            select user.Id).Distinct().ToListAsync(cancellationToken);
        var local = TimeZoneInfo.ConvertTime(appointment.InspectionStartUtc, Zone);
        if (appointment.UserId is { } owner) AddNotification(owner, NotificationAudience.Personal, "AppointmentCreated", new NotificationText("Запис на огляд створено", "Запись на осмотр создана"), new NotificationText($"Огляд заплановано на {local:dd.MM.yyyy HH:mm} (Київ, UTC{local:zzz}).", $"Осмотр запланирован на {local:dd.MM.yyyy HH:mm} (Киев, UTC{local:zzz})."));
        foreach (var admin in admins) AddNotification(admin, NotificationAudience.Administrator, "AdminAppointmentCreated", new NotificationText("Новий запис на огляд", "Новая запись на осмотр"), new NotificationText("Створено новий запис на огляд. Перегляньте замовлення та зв’яжіться з клієнтом за потреби.", "Создана новая запись на осмотр. Просмотрите заказ и при необходимости свяжитесь с клиентом."));
        foreach (var (type, lead) in new[] { ("Client24Hours", TimeSpan.FromHours(24)), ("Client2Hours", TimeSpan.FromHours(2)), ("Admin30Minutes", TimeSpan.FromMinutes(30)) })
        {
            var due = appointment.InspectionStartUtc - lead;
            if (type != "Admin30Minutes" && appointment.UserId is null) continue;
            if (due > now) db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = appointment.Id, RecipientId = type == "Admin30Minutes" ? null : appointment.UserId, Type = type, DueAtUtc = due, EventKey = $"appointment:{appointment.Id}:reminder:{type}" });
        }
        var recipients = NotificationDispatch.PendingRecipients(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Appointments_InspectionStartUtc" })
        { return new(CreateAppointmentStatus.Unavailable); }
        await NotificationDispatch.AfterCommitAsync(publisher, recipients);
        return new(CreateAppointmentStatus.Created, appointment.Id, appointment.InspectionStartUtc);

        void AddNotification(string recipient, NotificationAudience audience, string type, NotificationText title, NotificationText message) =>
            NotificationEvents.Add(db, recipient, appointment.Id, audience, type, title, message, now, $"appointment:{appointment.Id}:{type}:{recipient}");
    }
}
