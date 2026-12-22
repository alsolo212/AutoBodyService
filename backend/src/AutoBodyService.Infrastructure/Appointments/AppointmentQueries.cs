using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class AppointmentQueries(ApplicationDbContext db, IRepairPlanning planning, IInspectionCalendarService calendar, TimeProvider? clock = null) : IAppointmentQueries
{
    public async Task<IReadOnlyList<AppointmentSummary>> GetMineAsync(string userId, AppointmentCategory? category, CancellationToken cancellationToken)
    {
        var query = db.Appointments.AsNoTracking().Where(a => a.UserId == userId);
        query = category switch
        {
            AppointmentCategory.Active => query.Where(a => a.Status != AppointmentStatus.Completed && a.Status != AppointmentStatus.Cancelled),
            AppointmentCategory.Completed => query.Where(a => a.Status == AppointmentStatus.Completed),
            AppointmentCategory.Cancelled => query.Where(a => a.Status == AppointmentStatus.Cancelled),
            _ => query
        };
        var rows = await query.OrderByDescending(a => a.InspectionStartUtc).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.Make, a.Model, a.Vin, a.RegistrationNumber, a.InspectionStartUtc, a.Status, a.InspectionPerformed, a.InspectionPerformedOn, a.RepairTerminated, a.ActualRepairStartedOn, a.ActualRepairFinishedOn,
                PauseExpectedReturn = a.Status == AppointmentStatus.Paused
                    ? db.RepairPauses.Where(p => p.AppointmentId == a.Id && p.EndedAtUtc == null).Select(p => (DateOnly?)p.ExpectedReturn).FirstOrDefault()
                    : null,
                Plan = a.RepairPlan == null || (a.Status == AppointmentStatus.AwaitingInspection && a.InspectionPerformed) ? null : new AgreedRepairDetails(a.RepairPlan.AgreedPrice, a.RepairPlan.Currency, a.RepairPlan.PlannedStartUtc, a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.CalendarDatesOnly, a.RepairPlan.ForecastFinishUtc ?? a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.ForecastFinishUtc != null || a.RepairPlan.CalendarDatesOnly) }).ToListAsync(cancellationToken);
        return rows.Select(a => new AppointmentSummary(a.Id, a.Make, a.Model, a.Vin is null ? null : new string('*', 13) + a.Vin[^4..], a.InspectionStartUtc, a.Status, a.Plan, a.RegistrationNumber, a.PauseExpectedReturn, a.InspectionPerformed, a.InspectionPerformedOn, a.RepairTerminated, a.ActualRepairStartedOn, a.ActualRepairFinishedOn)).ToArray();
    }

    public async Task<CustomerAppointmentDetails?> GetOwnAsync(Guid id, string userId, CancellationToken cancellationToken)
    {
        var row = await db.Appointments.AsNoTracking().Where(a => a.Id == id && a.UserId == userId)
            .Select(a => new { a.Id, a.Vin, a.RegistrationNumber, a.Make, a.Model, a.ProblemDescription, a.InspectionStartUtc, a.Status, a.InspectionPerformed, a.InspectionPerformedOn, a.RepairTerminated, a.ActualRepairStartedOn, a.ActualRepairFinishedOn,
                Plan = a.RepairPlan == null || (a.Status == AppointmentStatus.AwaitingInspection && a.InspectionPerformed) ? null : new AgreedRepairDetails(a.RepairPlan.AgreedPrice, a.RepairPlan.Currency, a.RepairPlan.PlannedStartUtc, a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.CalendarDatesOnly, a.RepairPlan.ForecastFinishUtc ?? a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.ForecastFinishUtc != null || a.RepairPlan.CalendarDatesOnly),
                PauseExpectedReturn = a.Status == AppointmentStatus.Paused ? db.RepairPauses.Where(p => p.AppointmentId == a.Id && p.EndedAtUtc == null).Select(p => (DateOnly?)p.ExpectedReturn).FirstOrDefault() : null,
                History = a.StatusEvents.OrderBy(e => e.ChangedAtUtc).ThenBy(e => e.Id)
                    .Select(e => new CustomerStatusHistory(e.FromStatus, e.ToStatus, e.ChangedAtUtc)).ToList() })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        var participants = await ParticipantsAsync(id, cancellationToken);
        var prices = await PricesAsync(id, cancellationToken);
        var forecasts = await db.RepairForecastChanges.AsNoTracking().Where(c => c.AppointmentId == id)
            .OrderByDescending(c => c.ChangedAtUtc).ThenByDescending(c => c.Id)
            .Select(c => new CustomerForecastChange(c.PreviousFinishUtc, c.NewFinishUtc, c.PreviousReturn, c.NewReturn, c.ChangedAtUtc)).ToListAsync(cancellationToken);
        var reschedules = await db.RepairRescheduleEvents.AsNoTracking().Where(c => c.AppointmentId == id)
            .OrderByDescending(c => c.ChangedAtUtc).ThenByDescending(c => c.Id)
            .Select(c => new CustomerRepairReschedule(c.PreviousStartUtc, c.PreviousFinishUtc, c.PreviousCalendarDatesOnly,
                c.NewStartUtc, c.NewFinishUtc, c.NewCalendarDatesOnly, c.ChangedAtUtc)).ToListAsync(cancellationToken);
        return new CustomerAppointmentDetails(row.Id, row.Vin, row.Make, row.Model, row.ProblemDescription,
            row.InspectionStartUtc, row.Status, row.History, row.Plan, participants, prices, row.RegistrationNumber, row.InspectionPerformed, row.InspectionPerformedOn, row.PauseExpectedReturn, row.RepairTerminated, row.ActualRepairStartedOn, row.ActualRepairFinishedOn, forecasts, reschedules);
    }

    public async Task<AdminAppointmentDetails?> GetForAdminAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await (from a in db.Appointments.AsNoTracking()
                         join owner in db.Users.AsNoTracking() on a.UserId equals owner.Id into owners
                         from owner in owners.DefaultIfEmpty()
                         where a.Id == id
                         select new { a.Id, a.Vin, a.RegistrationNumber, a.Make, a.Model, a.ProblemDescription, a.InspectionStartUtc, a.Status, a.InspectionPerformed, a.InspectionPerformedOn, a.RepairTerminated, a.ActualRepairStartedOn, a.ActualRepairFinishedOn, a.InspectionRecordedAtUtc,
                             InspectionRecordedByName = db.Users.Where(u => u.Id == a.InspectionRecordedById).Select(u => u.Name).SingleOrDefault(), IsGuest = a.UserId == null,
                             Version = EF.Property<uint>(a, "Version"),
                             Plan = a.RepairPlan == null ? null : new AgreedRepairDetails(a.RepairPlan.AgreedPrice, a.RepairPlan.Currency, a.RepairPlan.PlannedStartUtc, a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.CalendarDatesOnly, a.RepairPlan.ForecastFinishUtc ?? a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.ForecastFinishUtc != null || a.RepairPlan.CalendarDatesOnly),
                             CustomerName = owner != null ? owner.Name : a.CustomerName!, CustomerPhone = owner != null ? owner.PhoneNormalized : a.CustomerPhone! })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        var history = await (from e in db.AppointmentStatusEvents.AsNoTracking()
                             join actor in db.Users.AsNoTracking() on e.ActorId equals actor.Id
                             where e.AppointmentId == id
                             orderby e.ChangedAtUtc, e.Id
                             select new AdminStatusHistory(e.FromStatus, e.ToStatus, e.ChangedAtUtc, actor.Name, e.Reason, e.IsCorrection, e.PreviousInspectionStartUtc, e.NewInspectionStartUtc))
            .ToListAsync(cancellationToken);
        var payment = await (from p in db.PaymentHandoverConfirmations.AsNoTracking()
                             join actor in db.Users.AsNoTracking() on p.ActorId equals actor.Id
                             where p.AppointmentId == id
                             orderby p.PaidAtUtc descending, p.Id descending
                             select new AdminPaymentConfirmation(actor.Name, p.PaidAtUtc, p.HandedOverAtUtc)).ToListAsync(cancellationToken);
        var contacts = await (from e in db.ManualContactEvents.AsNoTracking()
                              join actor in db.Users.AsNoTracking() on e.ActorId equals actor.Id
                              where e.AppointmentId == id
                              orderby e.RecordedAtUtc descending, e.Id
                              select new AdminManualContact(e.Reason, actor.Name, e.RecordedAtUtc)).ToListAsync(cancellationToken);
        var inspectionReschedules = await (from e in db.InspectionRescheduleEvents.AsNoTracking()
                                           join actor in db.Users.AsNoTracking() on e.ActorId equals actor.Id
                                           where e.AppointmentId == id
                                           orderby e.ChangedAtUtc descending, e.Id
                                           select new AdminInspectionReschedule(e.PreviousStartUtc, e.NewStartUtc, actor.Name, e.ChangedAtUtc)).ToListAsync(cancellationToken);
        var assignments = await (from a in db.EmployeeAssignments.AsNoTracking()
                                 join actor in db.Users.AsNoTracking() on a.AssignedById equals actor.Id
                                 where a.AppointmentId == id
                                 orderby a.AssignedAtUtc, a.Id
                                 select new AdminAssignmentDetails(a.Id, a.EmployeeId, a.NameSnapshot, a.SpecializationSnapshot,
                                     a.AssignedById, actor.Name, a.AssignedAtUtc, a.ReleasedAtUtc, a.ReleasedById,
                                     db.Users.Where(u => u.Id == a.ReleasedById).Select(u => u.Name).SingleOrDefault())).ToListAsync(cancellationToken);
        var participants = await ParticipantsAsync(id, cancellationToken);
        var pause = await db.RepairPauses.AsNoTracking().Where(p => p.AppointmentId == id && p.EndedAtUtc == null)
            .Select(p => new AdminPauseDetails(p.Id, p.Reason, p.DurationDays, p.WorkplaceReleased, p.StartedOn, p.ExpectedReturn, p.RemainingWorkDays, p.IsScheduled))
            .SingleOrDefaultAsync(cancellationToken);
        var conflict = (await planning.OverviewAsync(cancellationToken)).Conflicts.SingleOrDefault(c => c.Id == id);
        var pauseHistory = await db.RepairPauses.AsNoTracking().Where(p => p.AppointmentId == id).OrderByDescending(p => p.StartedAtUtc)
            .Select(p => new AdminPauseHistory(p.Reason, p.DurationDays, p.WorkplaceReleased, p.StartedOn, p.ExpectedReturn, p.StartedAtUtc, p.EndedAtUtc, db.Users.Where(u => u.Id == p.ActorId).Select(u => u.Name).SingleOrDefault(), db.Users.Where(u => u.Id == p.EndedById).Select(u => u.Name).SingleOrDefault(), p.RemainingWorkDays)).ToListAsync(cancellationToken);
        var forecastHistory = await (from change in db.RepairForecastChanges.AsNoTracking()
            join actor in db.Users.AsNoTracking() on change.ActorId equals actor.Id
            where change.AppointmentId == id
            orderby change.ChangedAtUtc descending, change.Id
            select new ForecastChangeDetails(change.PreviousFinishUtc, change.NewFinishUtc, change.PreviousReturn, change.NewReturn, actor.Name, change.ChangedAtUtc)).ToListAsync(cancellationToken);
        var repairReschedules = await (from e in db.RepairRescheduleEvents.AsNoTracking()
            join actor in db.Users.AsNoTracking() on e.ActorId equals actor.Id
            where e.AppointmentId == id
            orderby e.ChangedAtUtc descending, e.Id
            select new RepairRescheduleDetails(e.PreviousStartUtc, e.PreviousFinishUtc, e.PreviousCalendarDatesOnly,
                e.NewStartUtc, e.NewFinishUtc, e.NewCalendarDatesOnly, actor.Name, e.ChangedAtUtc)).ToListAsync(cancellationToken);
        var today = RepairCapacityStore.LocalDate((clock ?? TimeProvider.System).GetUtcNow());
        var finish = row.Plan is null ? (DateOnly?)null : RepairCapacityStore.LocalDate(row.Plan.ForecastFinishUtc ?? row.Plan.EstimatedFinishUtc);
        if (pause is not null && finish is { } pausedFinish)
            pause = pause with { RemainingWorkDays = Math.Max(1, pausedFinish.DayNumber - pause.ExpectedReturn.DayNumber + 1) };
        var overdue = row.Status == AppointmentStatus.InProgress && finish < today;
        var remaining = row.Status == AppointmentStatus.InProgress && finish >= today ? finish.Value.DayNumber - today.DayNumber + 1 : (int?)null;
        return new AdminAppointmentDetails(row.Id, row.Vin, row.Make, row.Model, row.ProblemDescription, row.InspectionStartUtc,
            row.Status, row.CustomerName, row.CustomerPhone, history, row.Plan, participants, row.Version,
            row.Status == AppointmentStatus.Completed ? payment.FirstOrDefault() : null, contacts, assignments, pause, conflict is not null, conflict?.AlternativeStart, pauseHistory,
            payment, await PricesAsync(id, cancellationToken), row.RegistrationNumber, row.IsGuest, row.InspectionPerformed, row.InspectionPerformedOn, row.InspectionRecordedAtUtc, row.InspectionRecordedByName,
            (await calendar.GetConflictingIdsAsync([id], cancellationToken)).Contains(id), inspectionReschedules, overdue, remaining, forecastHistory, repairReschedules, row.RepairTerminated, row.ActualRepairStartedOn, row.ActualRepairFinishedOn, conflict?.ConflictDate);
    }
    private async Task<IReadOnlyList<PriceChangeDetails>> PricesAsync(Guid id, CancellationToken ct) =>
        await db.RepairPriceChanges.AsNoTracking().Where(p => p.AppointmentId == id).OrderByDescending(p => p.ChangedAtUtc).ThenByDescending(p => p.Id)
            .Select(p => new PriceChangeDetails(p.OldPrice, p.NewPrice, p.Reason, p.ChangedAtUtc)).ToListAsync(ct);
    private async Task<IReadOnlyList<AppointmentParticipant>> ParticipantsAsync(Guid id, CancellationToken cancellationToken)
    {
        // Use the most recent assignment snapshot once per employee, including inactive workers.
        var rows = await db.EmployeeAssignments.AsNoTracking().Where(a => a.AppointmentId == id)
            .OrderByDescending(a => a.AssignedAtUtc).ThenByDescending(a => a.Id)
            .Select(a => new { a.EmployeeId, a.NameSnapshot, a.SpecializationSnapshot }).ToListAsync(cancellationToken);
        return rows.DistinctBy(a => a.EmployeeId).Select(a => new AppointmentParticipant(a.NameSnapshot, a.SpecializationSnapshot)).ToArray();
    }
}
