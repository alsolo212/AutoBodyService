using AutoBodyService.Application.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.Notifications;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class CancelAppointmentService(ApplicationDbContext db, TimeProvider clock, INotificationRealtimePublisher? publisher = null) : ICancelAppointmentService
{
    public async Task<CancelAppointmentResult> CancelOwnAsync(Guid appointmentId, string ownerId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Lock only the owner's row. Other writers remain protected by the xmin concurrency token.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Appointments\" WHERE \"Id\" = {appointmentId} AND \"UserId\" = {ownerId} FOR UPDATE", cancellationToken);
        var appointment = await db.Appointments.SingleOrDefaultAsync(a => a.Id == appointmentId && a.UserId == ownerId, cancellationToken);
        if (appointment is null) return CancelAppointmentResult.NotFound;

        var now = clock.GetUtcNow();
        var statusEvent = appointment.CancelByOwner(now);
        if (statusEvent is null) return CancelAppointmentResult.Conflict;
        db.AppointmentStatusEvents.Add(statusEvent);
        await db.ScheduledReminders.Where(r => r.AppointmentId == appointmentId && r.ProcessedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProcessedAtUtc, now).SetProperty(r => r.Outcome, "SkippedCancelled"), cancellationToken);

        var admins = await (from user in db.Users.AsNoTracking()
                            join userRole in db.Set<IdentityUserRole<string>>() on user.Id equals userRole.UserId
                            join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                            where !user.IsBlocked && (role.Name == ApplicationRoles.Admin || role.Name == ApplicationRoles.SuperAdmin)
                            select user.Id).Distinct().ToListAsync(cancellationToken);
        AddNotification(ownerId, NotificationAudience.Personal, "AppointmentCancelled", new NotificationText("Запис скасовано", "Запись отменена"), new NotificationText("Ваш запис на огляд скасовано.", "Ваша запись на осмотр отменена."));
        foreach (var admin in admins)
            AddNotification(admin, NotificationAudience.Administrator, "AdminAppointmentCancelled", new NotificationText("Запис скасовано", "Запись отменена"), new NotificationText("Клієнт скасував запис на огляд.", "Клиент отменил запись на осмотр."));

        var recipients = NotificationDispatch.PendingRecipients(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await NotificationDispatch.AfterCommitAsync(publisher, recipients);
            return CancelAppointmentResult.Cancelled;
        }
        catch (DbUpdateConcurrencyException)
        {
            return CancelAppointmentResult.Conflict;
        }

        void AddNotification(string recipient, NotificationAudience audience, string type, NotificationText title, NotificationText message) =>
            NotificationEvents.Add(db, recipient, appointmentId, audience, type, title, message, now, $"status:{statusEvent.Id}:{type}:{recipient}");
    }
}
