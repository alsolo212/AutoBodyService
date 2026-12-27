using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Audit;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AutoBodyService.Infrastructure.InspectionSchedule;

public sealed class InspectionCalendarService(ApplicationDbContext db, IInspectionScheduleService weekly,
    IInspectionExceptionsService exceptions, IAdminAuditWriter audit, TimeProvider clock, INotificationRealtimePublisher? publisher = null) : IInspectionCalendarService
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public async Task<IReadOnlyList<CalendarAppointment>> GetDayAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var from = TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Zone);
        var to = TimeZoneInfo.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), Zone);
        var rows = await Appointments(from, to, false, date).ToListAsync(cancellationToken);
        var candidates = rows.Where(a => a.Status == AppointmentStatus.AwaitingInspection && !a.InspectionPerformed).ToList();
        var conflicts = (await FindConflictsAsync(candidates, date, cancellationToken)).Select(c => c.Id).ToHashSet();
        return rows.Select(row => row with { NeedsReschedule = conflicts.Contains(row.Id) }).ToArray();
    }

    public async Task<IReadOnlyList<CalendarAppointment>> GetCurrentConflictsAsync(CancellationToken cancellationToken)
    {
        var rows = await Appointments(clock.GetUtcNow(), null, true).ToListAsync(cancellationToken);
        return (await FindConflictsAsync(rows, null, cancellationToken)).Select(row => row with { NeedsReschedule = true }).ToArray();
    }

    public async Task<IReadOnlySet<Guid>> GetConflictingIdsAsync(IReadOnlyCollection<Guid> appointmentIds, CancellationToken cancellationToken)
    {
        if (appointmentIds.Count == 0) return new HashSet<Guid>();
        var ids = appointmentIds.ToArray();
        var rows = await Appointments(clock.GetUtcNow(), null, true, ids: ids).ToListAsync(cancellationToken);
        return (await FindConflictsAsync(rows, null, cancellationToken)).Select(a => a.Id).ToHashSet();
    }

    public Task<ScheduleChangeResult> ChangeWeeklyAsync(string actorId, Guid version, IReadOnlyList<WeeklyInterval> intervals, bool preview, string? confirmationToken, CancellationToken cancellationToken) =>
        ChangeAsync(version, null, new { kind = "weekly", intervals }, preview, confirmationToken,
            async () => (await weekly.GetAsync(cancellationToken)).Intervals,
            () => weekly.UpdateAsync(version, intervals, cancellationToken),
            before => audit.RecordWeeklyScheduleChange(actorId, before, intervals), cancellationToken);

    public Task<ScheduleChangeResult> ChangeDateAsync(string actorId, Guid version, DateOnly date, InspectionException? exception, bool preview, string? confirmationToken, CancellationToken cancellationToken) =>
        ChangeAsync(version, date, new { kind = "date", date, exception }, preview, confirmationToken,
            async () => (await exceptions.GetAsync(date, cancellationToken)).Exception,
            () => exceptions.UpdateAsync(version, exception, date, cancellationToken),
            before => audit.RecordDateExceptionChange(actorId, date, before, exception), cancellationToken);

    private async Task<ScheduleChangeResult> ChangeAsync<T>(Guid version, DateOnly? date, object proposal, bool preview, string? confirmationToken,
        Func<Task<T>> readBefore, Func<Task<ScheduleUpdateResult>> update, Action<T> recordAudit, CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Booking creation takes this same lock. Nothing can book against a stale preview while applying.
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM \"InspectionSchedules\" WHERE \"Id\" = 1 FOR UPDATE", cancellationToken);
        var before = await readBefore();
        var now = clock.GetUtcNow();
        var rowsBefore = await Appointments(now, null, true).ToListAsync(cancellationToken);
        var previousConflicts = (await FindConflictsAsync(rowsBefore, date, cancellationToken)).Select(x => x.Id).ToHashSet();
        var result = await update();
        if (result != ScheduleUpdateResult.Success) return new(result);
        var rows = await Appointments(now, null, true).ToListAsync(cancellationToken);
        var conflicts = await FindConflictsAsync(rows, date, cancellationToken);
        // Bind the preview to the proposal, original version, and the exact affected records.
        var data = JsonSerializer.Serialize(new { version, proposal, conflicts });
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
        var response = new SchedulePreview(fingerprint, conflicts);
        if (preview) { await transaction.RollbackAsync(cancellationToken); return new(ScheduleUpdateResult.Success, response); }
        if ((confirmationToken is not null && confirmationToken != fingerprint) || (conflicts.Count > 0 && confirmationToken != fingerprint))
            return new(ScheduleUpdateResult.Conflict, response);
        recordAudit(before);
        var currentConflicts = conflicts.Select(c => c.Id).ToHashSet();
        var closed = currentConflicts.Except(previousConflicts).ToArray();
        var reopened = previousConflicts.Except(currentConflicts).ToArray();
        if (closed.Length != 0)
            await db.ScheduledReminders.Where(r => closed.Contains(r.AppointmentId) && r.ProcessedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, "SuspendedSchedule"), cancellationToken);
        if (reopened.Length != 0)
            await db.ScheduledReminders.Where(r => reopened.Contains(r.AppointmentId) && r.ProcessedAtUtc == null && r.Outcome == "SuspendedSchedule")
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, "ResumedSchedule"), cancellationToken);
        foreach (var conflict in conflicts.Where(c => !previousConflicts.Contains(c.Id) && c.Status is not (AppointmentStatus.Cancelled or AppointmentStatus.Completed)))
            await NotificationEvents.AddForAdministratorsAsync(db, conflict.Id, "AdminCalendarConflict", new NotificationText("Конфлікт розкладу", "Конфликт расписания"),
                new NotificationText("Зміна графіка вплинула на запис. Зв’яжіться з клієнтом вручну.", "Изменение графика затронуло запись. Свяжитесь с клиентом."), now,
                $"schedule:{version}:{conflict.Id}", cancellationToken);
        var recipients = NotificationDispatch.PendingRecipients(db);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await NotificationDispatch.AfterCommitAsync(publisher, recipients);
        return new(ScheduleUpdateResult.Success, response);
    }

    private async Task<List<CalendarAppointment>> FindConflictsAsync(IReadOnlyList<CalendarAppointment> rows, DateOnly? date, CancellationToken cancellationToken)
    {
        var conflicts = new List<CalendarAppointment>();
        var dates = rows.GroupBy(a => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(a.InspectionStartUtc, Zone).DateTime))
            .Where(group => !date.HasValue || date == group.Key);
        foreach (var month in dates.GroupBy(group => (group.Key.Year, group.Key.Month)))
        {
            var templates = (await exceptions.GetRangeAsync(month.Min(group => group.Key), month.Max(group => group.Key), cancellationToken))
                .ToDictionary(schedule => schedule.Date, schedule => schedule.TemplateSlots.Select(slot => slot.StartUtc).ToHashSet());
            foreach (var group in month)
                conflicts.AddRange(group.Where(appointment => !templates[group.Key].Contains(appointment.InspectionStartUtc)));
        }
        return conflicts;
    }

    private IQueryable<CalendarAppointment> Appointments(DateTimeOffset from, DateTimeOffset? to, bool onlyActive, DateOnly? day = null, Guid[]? ids = null)
    {
        var appointments = db.Appointments.AsNoTracking();
        if (ids is not null) appointments = appointments.Where(a => ids.Contains(a.Id));
        if (day.HasValue && to.HasValue)
            appointments = appointments.Where(a => a.InspectionPerformed && a.InspectionPerformedOn != null
                ? a.InspectionPerformedOn == day : a.InspectionStartUtc >= from && a.InspectionStartUtc < to.Value);
        else if (!onlyActive) appointments = appointments.Where(a => a.InspectionStartUtc >= from);
        if (onlyActive) appointments = appointments.Where(a => a.Status == AppointmentStatus.AwaitingInspection && !a.InspectionPerformed);
        return from a in appointments
               join customer in db.Users.AsNoTracking() on a.UserId equals customer.Id into customers
               from customer in customers.DefaultIfEmpty()
               orderby a.InspectionStartUtc, a.Id
               select new CalendarAppointment(a.Id, a.Make, a.Model, customer != null ? customer.Name : a.CustomerName!, a.InspectionStartUtc, a.Status,
                   a.InspectionPerformed, a.InspectionPerformedOn);
    }
}
