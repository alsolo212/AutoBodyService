namespace AutoBodyService.Domain.Appointments;

/// <summary>A recorded interruption. Ended interruptions remain part of the order history.</summary>
public sealed class RepairPause
{
    private RepairPause() { Reason = ActorId = null!; }
    public RepairPause(Guid appointmentId, string reason, int durationDays, bool workplaceReleased, DateOnly startedOn, string actorId, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (reason.Trim().Length > 500 || durationDays <= 0 || (long)startedOn.DayNumber + durationDays > DateOnly.MaxValue.DayNumber)
            throw new ArgumentException("Invalid pause duration or reason.");
        if (now.Offset != TimeSpan.Zero) throw new ArgumentException("Time must use UTC.", nameof(now));
        Id = Guid.NewGuid(); AppointmentId = appointmentId; Reason = reason.Trim(); DurationDays = durationDays;
        WorkplaceReleased = workplaceReleased; StartedOn = startedOn; ExpectedReturn = startedOn.AddDays(durationDays);
        ActorId = actorId; StartedAtUtc = now;
    }
    public Guid Id { get; private set; }
    public Guid AppointmentId { get; private set; }
    public string Reason { get; private set; }
    public int DurationDays { get; private set; }
    public bool WorkplaceReleased { get; private set; }
    public bool IsScheduled { get; private set; }
    public DateTimeOffset? ForecastBeforeSchedulingUtc { get; private set; }
    public DateTimeOffset? ForecastAfterSchedulingUtc { get; private set; }
    public int? RemainingWorkDays { get; private set; }

    public void Schedule(DateTimeOffset previousForecast, DateTimeOffset proposedForecast)
    {
        if (WorkplaceReleased || EndedAtUtc is not null) throw new InvalidOperationException("A scheduled pause cannot release a workplace.");
        IsScheduled = true;
        ForecastBeforeSchedulingUtc = previousForecast;
        ForecastAfterSchedulingUtc = proposedForecast;
    }

    public void Activate()
    {
        if (!IsScheduled || EndedAtUtc is not null) throw new InvalidOperationException("The pause is not scheduled.");
        IsScheduled = false;
    }

    public void UpdateScheduledForecast(DateTimeOffset previousForecast, DateTimeOffset proposedForecast)
    {
        if (!IsScheduled || EndedAtUtc is not null) throw new InvalidOperationException("The pause is not scheduled.");
        ForecastBeforeSchedulingUtc = previousForecast;
        ForecastAfterSchedulingUtc = proposedForecast;
    }

    public void ReleaseWorkplace()
    {
        if (IsScheduled || EndedAtUtc is not null || WorkplaceReleased) throw new InvalidOperationException("The workplace cannot be released.");
        WorkplaceReleased = true;
    }

    public void SetRemainingWorkDays(int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        RemainingWorkDays = days;
    }

    public void ChangeExpectedReturn(DateOnly date)
    {
        if (EndedAtUtc is not null || date <= StartedOn) throw new ArgumentException("Invalid return date.");
        ExpectedReturn = date;
        DurationDays = date.DayNumber - StartedOn.DayNumber;
    }
    public DateOnly StartedOn { get; private set; }
    public DateOnly ExpectedReturn { get; private set; }
    public string ActorId { get; private set; }
    public DateTimeOffset StartedAtUtc { get; private set; }
    public DateTimeOffset? EndedAtUtc { get; private set; }
    public string? EndedById { get; private set; }
    public void End(string actorId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (EndedAtUtc is not null || now.Offset != TimeSpan.Zero || now < StartedAtUtc) throw new InvalidOperationException("Pause cannot be ended.");
        EndedAtUtc = now; EndedById = actorId;
    }
}
