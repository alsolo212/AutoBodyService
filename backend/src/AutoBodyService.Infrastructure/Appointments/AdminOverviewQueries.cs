using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class AdminOverviewQueries(ApplicationDbContext db, IInspectionCalendarService calendar, TimeProvider clock, IRepairPlanning planning) : IAdminOverviewQueries
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static DateTimeOffset Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);
    private static DateTimeOffset MidnightUtc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);

    public async Task<AdminAppointmentPage> GetAppointmentsAsync(AdminAppointmentFilter filter, CancellationToken cancellationToken)
    {
        var query = from a in db.Appointments.AsNoTracking()
                    join user in db.Users.AsNoTracking() on a.UserId equals user.Id into users
                    from user in users.DefaultIfEmpty()
                    select new { Appointment = a, Customer = user != null ? user.Name : a.CustomerName!, Phone = user != null ? user.PhoneNormalized : a.CustomerPhone! };
        if (filter.IncludePaused && filter.Status == AppointmentStatus.InProgress)
            query = query.Where(x => x.Appointment.Status == AppointmentStatus.InProgress || x.Appointment.Status == AppointmentStatus.Paused);
        else if (filter.Status.HasValue) query = query.Where(x => x.Appointment.Status == filter.Status.Value);
        if (filter.OnlyUninspected) query = query.Where(x => !x.Appointment.InspectionPerformed);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            var escaped = search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            var term = "%" + escaped + "%";
            var compact = search.Replace(" ", "").Replace("-", "");
            var compactTerm = "%" + compact.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(x => EF.Functions.ILike(x.Customer, term, "\\") || EF.Functions.ILike(x.Phone, term, "\\") ||
                (x.Appointment.Vin != null && EF.Functions.ILike(x.Appointment.Vin, term, "\\")) ||
                (x.Appointment.RegistrationNumber != null && (EF.Functions.ILike(x.Appointment.RegistrationNumber, term, "\\") ||
                    (compact != "" && EF.Functions.ILike(x.Appointment.RegistrationNumber.Replace(" ", "").Replace("-", ""), compactTerm, "\\")))) ||
                EF.Functions.ILike(x.Appointment.Make, term, "\\") || EF.Functions.ILike(x.Appointment.Model, term, "\\"));
        }
        if (filter.From.HasValue) { var from = MidnightUtc(filter.From.Value); query = query.Where(x => x.Appointment.InspectionStartUtc >= from); }
        if (filter.To.HasValue) { var to = MidnightUtc(filter.To.Value.AddDays(1)); query = query.Where(x => x.Appointment.InspectionStartUtc < to); }
        var total = await query.CountAsync(cancellationToken);
        query = (filter.Sort, filter.Descending) switch
        {
            ("lateststatus", true) => query
                .OrderByDescending(x => x.Appointment.StatusEvents.Any(e => e.ToStatus == x.Appointment.Status))
                .ThenByDescending(x => x.Appointment.StatusEvents.Where(e => e.ToStatus == x.Appointment.Status).Max(e => (DateTimeOffset?)e.ChangedAtUtc))
                .ThenBy(x => x.Appointment.Id),
            ("created", false) => query.OrderBy(x => x.Appointment.CreatedAtUtc).ThenBy(x => x.Appointment.Id),
            ("created", true) => query.OrderByDescending(x => x.Appointment.CreatedAtUtc).ThenBy(x => x.Appointment.Id),
            ("customer", false) => query.OrderBy(x => x.Customer).ThenBy(x => x.Appointment.Id),
            ("customer", true) => query.OrderByDescending(x => x.Customer).ThenBy(x => x.Appointment.Id),
            (_, true) => query.OrderByDescending(x => x.Appointment.InspectionStartUtc).ThenBy(x => x.Appointment.Id),
            _ => query.OrderBy(x => x.Appointment.InspectionStartUtc).ThenBy(x => x.Appointment.Id)
        };
        var rows = await query.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize)
            .Select(x => new { x.Appointment.Id, x.Customer, x.Appointment.Vin, x.Appointment.RegistrationNumber, x.Appointment.Make, x.Appointment.Model, x.Appointment.InspectionStartUtc,
                x.Appointment.Status, x.Appointment.RepairTerminated, x.Appointment.ActualRepairStartedOn, x.Appointment.ActualRepairFinishedOn, x.Appointment.InspectionPerformed, x.Appointment.InspectionPerformedOn,
                HasActivePause = db.RepairPauses.Any(p => p.AppointmentId == x.Appointment.Id && p.EndedAtUtc == null),
                PauseExpectedReturn = x.Appointment.Status == AppointmentStatus.Paused ? db.RepairPauses.Where(p => p.AppointmentId == x.Appointment.Id && p.EndedAtUtc == null).Select(p => (DateOnly?)p.ExpectedReturn).FirstOrDefault() : null, Version = EF.Property<uint>(x.Appointment, "Version"), Plan = x.Appointment.RepairPlan == null ? null : new AgreedRepairDetails(x.Appointment.RepairPlan.AgreedPrice,
                    x.Appointment.RepairPlan.Currency, x.Appointment.RepairPlan.PlannedStartUtc, x.Appointment.RepairPlan.EstimatedFinishUtc, x.Appointment.RepairPlan.CalendarDatesOnly, x.Appointment.RepairPlan.ForecastFinishUtc ?? x.Appointment.RepairPlan.EstimatedFinishUtc, x.Appointment.RepairPlan.ForecastFinishUtc != null || x.Appointment.RepairPlan.CalendarDatesOnly) }).ToListAsync(cancellationToken);
        var conflicts = (await planning.OverviewAsync(cancellationToken)).Conflicts.ToDictionary(c => c.Id);
        var inspectionConflicts = await calendar.GetConflictingIdsAsync(rows.Select(x => x.Id).ToArray(), cancellationToken);
        var workplaces = await db.RepairCapacity.AsNoTracking().Select(c => c.Workplaces).SingleAsync(cancellationToken);
        var occupied = await db.Appointments.AsNoTracking().Where(a => a.Status == AppointmentStatus.InProgress ||
                a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased))
            .OrderBy(a => a.WorkplaceOccupiedAtUtc != null).ThenBy(a => a.WorkplaceOccupiedAtUtc).ThenBy(a => a.Id)
            .Select(a => a.Id).ToListAsync(cancellationToken);
        var excess = workplaces is int count ? occupied.Skip(count).ToHashSet() : [];
        return new(rows.Select(x => new AdminAppointmentListItem(x.Id, x.Customer, x.Vin, x.Make, x.Model, x.InspectionStartUtc,
            Local(x.InspectionStartUtc), x.Status, x.Plan, x.Version, conflicts.ContainsKey(x.Id), x.RegistrationNumber, x.InspectionPerformed, x.InspectionPerformedOn, inspectionConflicts.Contains(x.Id), x.Status == AppointmentStatus.InProgress && x.Plan is not null && RepairCapacityStore.LocalDate(x.Plan.ForecastFinishUtc ?? x.Plan.EstimatedFinishUtc) < RepairCapacityStore.LocalDate(clock.GetUtcNow()), x.PauseExpectedReturn, conflicts.GetValueOrDefault(x.Id)?.AlternativeStart, x.RepairTerminated, x.ActualRepairStartedOn, x.ActualRepairFinishedOn, excess.Contains(x.Id), x.HasActivePause, conflicts.GetValueOrDefault(x.Id)?.ConflictDate)).ToArray(), filter.Page, filter.PageSize, total);
    }

    public async Task<AdminDashboard> GetDashboardAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var totals = await db.Appointments.AsNoTracking().GroupBy(a => a.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        int Count(AppointmentStatus status) => totals.FirstOrDefault(x => x.Status == status)?.Count ?? 0;
        var uninspected = await db.Appointments.AsNoTracking().CountAsync(a => a.Status == AppointmentStatus.AwaitingInspection && !a.InspectionPerformed, cancellationToken);
        var counts = new AdminWorkingCounts(uninspected, Count(AppointmentStatus.Scheduled), Count(AppointmentStatus.InProgress), Count(AppointmentStatus.AwaitingPayment));
        var upcoming = await GetDashboardItemsAsync(DashboardList.Upcoming, 0, 10, cancellationToken);
        var recent = await GetDashboardItemsAsync(DashboardList.New, 0, 10, cancellationToken);
        var cancellations = await GetDashboardItemsAsync(DashboardList.Cancellations, 0, 10, cancellationToken);
        var tasks = await GetContactTasksAsync(0, 20, cancellationToken);
        return new AdminDashboard(counts, upcoming.Items, recent.Items, cancellations.Items, tasks.Items);
    }

    public async Task<DashboardPage<AdminDashboardItem>> GetDashboardItemsAsync(DashboardList list, int offset, int limit, CancellationToken cancellationToken)
    {
        if (list == DashboardList.Cancellations)
        {
            var cancellations = await (from e in db.AppointmentStatusEvents.AsNoTracking()
                                       join a in db.Appointments.AsNoTracking() on e.AppointmentId equals a.Id
                                       join u in db.Users.AsNoTracking() on a.UserId equals u.Id into users
                                       from u in users.DefaultIfEmpty()
                                       where e.ToStatus == AppointmentStatus.Cancelled
                                       orderby e.ChangedAtUtc descending, e.Id
                                       select new { e.Id, AppointmentId = a.Id, Customer = u != null ? u.Name : a.CustomerName!, a.Make, a.Model, a.Status, a.InspectionStartUtc, Occurred = e.ChangedAtUtc })
                .Skip(offset).Take(limit + 1).ToListAsync(cancellationToken);
            return new(cancellations.Take(limit).Select(x => new AdminDashboardItem(x.AppointmentId, x.Customer, x.Make, x.Model, x.Status,
                x.InspectionStartUtc, Local(x.InspectionStartUtc), x.Occurred, x.Id)).ToArray(), offset, cancellations.Count > limit);
        }
        var now = clock.GetUtcNow();
        var rows = from a in db.Appointments.AsNoTracking()
                   join u in db.Users.AsNoTracking() on a.UserId equals u.Id into users
                   from u in users.DefaultIfEmpty()
                   select new { Appointment = a, Customer = u != null ? u.Name : a.CustomerName! };
        var ordered = list == DashboardList.Upcoming
            ? rows.Where(x => x.Appointment.Status == AppointmentStatus.AwaitingInspection && !x.Appointment.InspectionPerformed && x.Appointment.InspectionStartUtc > now)
                .OrderBy(x => x.Appointment.InspectionStartUtc).ThenBy(x => x.Appointment.Id)
            : rows.OrderByDescending(x => x.Appointment.CreatedAtUtc).ThenBy(x => x.Appointment.Id);
        var items = await ordered.Skip(offset).Take(limit + 1)
            .Select(x => new { x.Appointment.Id, x.Customer, x.Appointment.Make, x.Appointment.Model, x.Appointment.Status, x.Appointment.InspectionStartUtc, x.Appointment.CreatedAtUtc }).ToListAsync(cancellationToken);
        return new(items.Take(limit).Select(x => new AdminDashboardItem(x.Id, x.Customer, x.Make, x.Model, x.Status, x.InspectionStartUtc,
            Local(x.InspectionStartUtc), list == DashboardList.Upcoming ? x.InspectionStartUtc : x.CreatedAtUtc)).ToArray(), offset, items.Count > limit);
    }

    public async Task<AdminNavigationCounts> GetNavigationCountsAsync(CancellationToken cancellationToken)
    {
        var overview = await planning.OverviewAsync(cancellationToken);
        var inspectionConflicts = await calendar.GetCurrentConflictsAsync(cancellationToken);
        var (_, contactCount) = await ContactTasksAsync(0, 1, overview, inspectionConflicts, true, cancellationToken);
        var attentionCount = overview.Overdue.Count + overview.EarlyOpportunities.Count + overview.PauseOffers.Count(o => o.Candidate is not null);
        var ordersCount = overview.Conflicts.Select(c => c.Id)
            .Union(inspectionConflicts.Select(c => c.Id))
            .Union(overview.Overdue.Select(c => c.Id)).Count();
        return new(contactCount + attentionCount, ordersCount);
    }

    public async Task<DashboardPage<AdminContactTask>> GetContactTasksAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        var (page, _) = await ContactTasksAsync(offset, limit, null, null, false, cancellationToken);
        return page!;
    }

    private async Task<(DashboardPage<AdminContactTask>? Page, int Count)> ContactTasksAsync(int offset, int limit,
        RepairPlanningOverview? overview, IReadOnlyList<CalendarAppointment>? inspectionConflicts, bool countOnly, CancellationToken cancellationToken)
    {
        var rows = from a in db.Appointments.AsNoTracking()
                   join u in db.Users.AsNoTracking() on a.UserId equals u.Id into users
                   from u in users.DefaultIfEmpty()
                   select new { Appointment = a, Customer = u != null ? u.Name : a.CustomerName! };
        // Pending tasks are derived suggestions. Only explicit ManualContactEvent records mark a purpose as contacted.
        var candidates = from x in rows
                         where x.Appointment.Status == AppointmentStatus.AwaitingInspection || x.Appointment.Status == AppointmentStatus.Scheduled || x.Appointment.Status == AppointmentStatus.AwaitingPayment
                         let reason = x.Appointment.Status == AppointmentStatus.AwaitingInspection ? (x.Appointment.InspectionPerformed ? ManualContactReason.AwaitingAgreement : ManualContactReason.NewAppointment) :
                             x.Appointment.Status == AppointmentStatus.Scheduled ? ManualContactReason.Agreement : ManualContactReason.ReadyForPayment
                         let transition = db.AppointmentStatusEvents.Where(e => e.AppointmentId == x.Appointment.Id && e.ToStatus == x.Appointment.Status)
                             .OrderByDescending(e => e.ChangedAtUtc).Select(e => (DateTimeOffset?)e.ChangedAtUtc).FirstOrDefault()
                         let trigger = x.Appointment.Status == AppointmentStatus.AwaitingInspection ? (x.Appointment.InspectionPerformed ? x.Appointment.InspectionRecordedAtUtc : (DateTimeOffset?)x.Appointment.CreatedAtUtc) :
                             x.Appointment.Status == AppointmentStatus.Scheduled && x.Appointment.RepairPlan != null && (transition == null || x.Appointment.RepairPlan.UpdatedAtUtc > transition)
                             ? x.Appointment.RepairPlan.UpdatedAtUtc : transition
                         where reason == ManualContactReason.AwaitingAgreement || !db.ManualContactEvents.Any(c => c.AppointmentId == x.Appointment.Id && c.Reason == reason && (trigger == null || c.RecordedAtUtc >= trigger))
                         orderby trigger == null, trigger descending, x.Appointment.Id
                         select new { x.Appointment.Id, x.Customer, x.Appointment.Make, x.Appointment.Model, Reason = reason, Trigger = trigger };
        // Guest customers cannot receive an internal notification. Keep a call task
        // after a date change in any active repair stage until contact is recorded.
        var guestChanges = from x in rows
            where x.Appointment.UserId == null && x.Appointment.Status != AppointmentStatus.Cancelled && x.Appointment.Status != AppointmentStatus.Completed
            let trigger = db.Notifications.Where(n => n.AppointmentId == x.Appointment.Id && n.Type == "AdminContactPlanChanged")
                .Max(n => (DateTimeOffset?)n.CreatedAtUtc)
            where trigger != null && !db.ManualContactEvents.Any(c => c.AppointmentId == x.Appointment.Id &&
                c.Reason == ManualContactReason.Agreement && c.RecordedAtUtc >= trigger)
            orderby trigger descending, x.Appointment.Id
            select new { x.Appointment.Id, x.Customer, x.Appointment.Make, x.Appointment.Model, Trigger = trigger };
        var guestIds = guestChanges.Select(g => g.Id);
        var guestAgreements = candidates.Where(t => t.Reason == ManualContactReason.Agreement && guestIds.Contains(t.Id));
        if (countOnly)
        {
            var ordinary = await candidates.CountAsync(cancellationToken);
            var additional = await guestChanges.CountAsync(g => !guestAgreements.Select(t => t.Id).Contains(g.Id), cancellationToken);
            var schedule = inspectionConflicts ?? await calendar.GetCurrentConflictsAsync(cancellationToken);
            var repairs = overview ?? await planning.OverviewAsync(cancellationToken);
            return (null, ordinary + additional + schedule.Count + repairs.Conflicts.Count(c => c.Status == AppointmentStatus.Scheduled));
        }
        var tasks = new List<AdminContactTask>();
        var guestChangeIds = new HashSet<Guid>();
        // Each queue needs at most this many candidates to produce the requested
        // round-robin window, including one item to determine whether more exist.
        var window = offset + limit + 1;
        foreach (var reason in new[] { ManualContactReason.NewAppointment, ManualContactReason.ReadyForPayment, ManualContactReason.AwaitingAgreement })
        {
            var pending = await candidates.Where(t => t.Reason == reason).Take(window).ToListAsync(cancellationToken);
            tasks.AddRange(pending.Select(t => new AdminContactTask(t.Id, t.Customer, t.Make, t.Model, t.Reason, t.Trigger)));
        }
        var ordinaryAgreements = await candidates.Where(t => t.Reason == ManualContactReason.Agreement && !guestIds.Contains(t.Id)).Take(window).ToListAsync(cancellationToken);
        tasks.AddRange(ordinaryAgreements.Select(t => new AdminContactTask(t.Id, t.Customer, t.Make, t.Model, t.Reason, t.Trigger)));
        var pendingGuestAgreements = await guestAgreements.Take(window).ToListAsync(cancellationToken);
        foreach (var task in pendingGuestAgreements)
        {
            guestChangeIds.Add(task.Id);
            tasks.Add(new AdminContactTask(task.Id, task.Customer, task.Make, task.Model, task.Reason, task.Trigger));
        }
        var additionalGuests = await guestChanges.Where(g => !guestAgreements.Select(t => t.Id).Contains(g.Id)).Take(window).ToListAsync(cancellationToken);
        foreach (var guest in additionalGuests)
        {
            guestChangeIds.Add(guest.Id);
            tasks.Add(new AdminContactTask(guest.Id, guest.Customer, guest.Make, guest.Model, ManualContactReason.Agreement, guest.Trigger));
        }
        // Contact is recorded separately; a schedule conflict remains open until resolved.
        var conflicts = inspectionConflicts ?? await calendar.GetCurrentConflictsAsync(cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var conflict in conflicts.OrderBy(c => c.InspectionStartUtc < now)
                     .ThenBy(c => c.InspectionStartUtc >= now ? c.InspectionStartUtc : DateTimeOffset.MaxValue)
                     .ThenByDescending(c => c.InspectionStartUtc))
            tasks.Add(new AdminContactTask(conflict.Id, conflict.CustomerName, conflict.Make, conflict.Model, ManualContactReason.ScheduleConflictOrReschedule, null));
        var repairConflicts = (overview ?? await planning.OverviewAsync(cancellationToken)).Conflicts;
        foreach (var conflict in repairConflicts.Where(c => c.Status == AppointmentStatus.Scheduled).OrderBy(c => c.Start).ThenBy(c => c.Id))
            tasks.Add(new AdminContactTask(conflict.Id, conflict.CustomerName, conflict.Make, conflict.Model, ManualContactReason.RepairDateConflict, null));
        // Round-robin keeps each reason visible when another reason has a large backlog.
        var queues = tasks.GroupBy(t => (t.Reason, GuestPlanChange: t.Reason == ManualContactReason.Agreement && guestChangeIds.Contains(t.AppointmentId)))
            .OrderBy(g => g.Key.Reason).ThenByDescending(g => g.Key.GuestPlanChange).Select(g => new Queue<AdminContactTask>(g)).ToArray();
        var selected = new List<AdminContactTask>();
        var skipped = 0;
        while (selected.Count <= limit && queues.Any(q => q.Count != 0))
            foreach (var queue in queues)
            {
                if (queue.Count == 0 || selected.Count > limit) continue;
                var item = queue.Dequeue();
                if (skipped < offset) skipped++; else selected.Add(item);
            }
        return (new DashboardPage<AdminContactTask>(selected.Take(limit).ToArray(), offset, selected.Count > limit), 0);
    }
}
