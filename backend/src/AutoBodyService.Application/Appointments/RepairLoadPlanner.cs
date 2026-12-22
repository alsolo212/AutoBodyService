using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Appointments;

/// <summary>An interval used when allocating the workshop's interchangeable workplaces.</summary>
public sealed record RepairLoad(Guid Id, AppointmentStatus Status, RepairPeriod Period, DateTimeOffset CreatedAtUtc, bool WorkplaceHeld = false);

public static class RepairLoadPlanner
{
    /// <summary>Reflect early starts and the expected return of paused repairs without inventing an overdue forecast.</summary>
    public static RepairPeriod EffectivePeriod(AppointmentStatus status, RepairPeriod planned, DateOnly today, DateOnly? expectedReturn, bool workplaceReleased)
    {
        var start = planned.Start; var finish = planned.Finish;
        if (status == AppointmentStatus.InProgress)
        {
            if (start > today) start = today;
        }
        if (status == AppointmentStatus.Paused && expectedReturn is { } returning)
        {
            if (workplaceReleased) start = returning;
            else if (start > today) start = today;
            if (finish < returning) finish = returning;
        }
        // An early start may later become overdue while its agreed start remains in the future.
        // Keep the known forecast unchanged; actual occupancy today is accounted for separately.
        if (status is (AppointmentStatus.InProgress or AppointmentStatus.Paused) && start > finish) start = finish;
        return new(start, finish);
    }

    /// <summary>Actual and paused repairs take precedence; scheduled repairs keep chronological priority.</summary>
    public static IReadOnlySet<Guid> Conflicts(IReadOnlyCollection<RepairLoad> loads, int capacity)
        => ConflictDates(loads, capacity).Keys.ToHashSet();

    public static IReadOnlyDictionary<Guid, DateOnly> ConflictDates(IReadOnlyCollection<RepairLoad> loads, int capacity)
    {
        var accepted = new List<RepairPeriod>();
        var conflicts = new Dictionary<Guid, DateOnly>();
        foreach (var load in loads.OrderBy(x => x.Status == AppointmentStatus.Paused && x.WorkplaceHeld ? 0 : x.Status == AppointmentStatus.InProgress ? 1 : x.Status == AppointmentStatus.Paused ? 2 : 3)
                     .ThenBy(x => x.Period.Start).ThenBy(x => x.CreatedAtUtc).ThenBy(x => x.Id))
        {
            if (load.Status != AppointmentStatus.InProgress && !(load.Status == AppointmentStatus.Paused && load.WorkplaceHeld))
            {
                var date = capacity <= 0 ? load.Period.Start : RepairAvailability.FirstConflictDate(load.Period, accepted, capacity);
                if (date is { } conflictDate) conflicts.Add(load.Id, conflictDate);
            }
            if (load.Status != AppointmentStatus.Scheduled || !conflicts.ContainsKey(load.Id)) accepted.Add(load.Period);
        }
        return conflicts;
    }

}
