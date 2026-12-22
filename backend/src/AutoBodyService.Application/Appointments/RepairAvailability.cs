namespace AutoBodyService.Application.Appointments;

/// <summary>A repair occupies every calendar date from start through finish, inclusive.</summary>
public readonly record struct RepairPeriod(DateOnly Start, DateOnly Finish)
{
    public int Days => Finish.DayNumber - Start.DayNumber + 1;
    public static DateOnly LastSupportedDate => new(9998, 12, 31);
    public static DateOnly LatestStart(DateOnly today) => today.Year >= 9998 ? LastSupportedDate : today.AddYears(1);

    public static bool TryCreate(DateOnly start, int days, out RepairPeriod period)
    {
        period = default;
        if (days <= 0 || (long)start.DayNumber + days - 1 > DateOnly.MaxValue.DayNumber) return false;
        period = new(start, start.AddDays(days - 1));
        return true;
    }
}

/// <summary>Calendar-only capacity calculations; actual occupancy is checked separately.</summary>
public static class RepairAvailability
{
    public static bool Fits(RepairPeriod candidate, IEnumerable<RepairPeriod> reservations, int capacity)
    {
        if (capacity <= 0 || candidate.Finish < candidate.Start) return false;
        return FirstConflictDate(candidate, reservations, capacity) is null;
    }

    public static DateOnly? FirstConflictDate(RepairPeriod candidate, IEnumerable<RepairPeriod> reservations, int capacity)
    {
        if (capacity <= 0 || candidate.Finish < candidate.Start) throw new ArgumentException("Invalid capacity or repair period.");
        var changes = new SortedDictionary<int, int>();
        foreach (var period in reservations)
        {
            if (period.Finish < period.Start) throw new ArgumentException("Invalid repair period.", nameof(reservations));
            if (period.Start > candidate.Finish || period.Finish < candidate.Start) continue;
            var first = Math.Max(period.Start.DayNumber, candidate.Start.DayNumber);
            var afterLast = Math.Min(period.Finish.DayNumber, candidate.Finish.DayNumber) + 1;
            changes[first] = changes.GetValueOrDefault(first) + 1;
            changes[afterLast] = changes.GetValueOrDefault(afterLast) - 1;
        }
        var occupied = 0;
        foreach (var change in changes)
        {
            occupied += change.Value;
            if (occupied >= capacity) return DateOnly.FromDayNumber(change.Key);
        }
        return null;
    }

    /// <summary>Finds the first full period, allowing the finish beyond the latest start.</summary>
    public static DateOnly? Nearest(DateOnly earliest, DateOnly latest, int durationDays,
        IReadOnlyCollection<RepairPeriod> reservations, int capacity, DateOnly? lastFinish = null)
    {
        if (durationDays < 1 || capacity <= 0 || earliest > latest) return null;
        var candidates = reservations.Where(p => p.Finish.DayNumber < DateOnly.MaxValue.DayNumber)
            .Select(p => p.Finish.AddDays(1)).Where(d => d >= earliest && d <= latest)
            .Append(earliest).Distinct().Order();
        foreach (var start in candidates)
        {
            if (RepairPeriod.TryCreate(start, durationDays, out var period) && period.Finish <= (lastFinish ?? DateOnly.MaxValue) && Fits(period, reservations, capacity)) return start;
        }
        return null;
    }
}
