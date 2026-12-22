namespace AutoBodyService.Domain.Appointments;

/// <summary>Hides one particular offer without recording a customer's refusal.</summary>
public sealed class RepairOfferDismissal
{
    private RepairOfferDismissal() { ActorId = null!; }

    public RepairOfferDismissal(Guid appointmentId, Guid? pauseId, DateOnly agreedStart, DateOnly agreedFinish,
        DateOnly proposedStart, DateOnly proposedFinish, DateOnly? pauseReturn, int? pauseBufferDays, string actorId, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (now.Offset != TimeSpan.Zero) throw new ArgumentException("Time must use UTC.", nameof(now));
        Id = Guid.NewGuid(); AppointmentId = appointmentId; PauseId = pauseId;
        AgreedStart = agreedStart; AgreedFinish = agreedFinish; ProposedStart = proposedStart; ProposedFinish = proposedFinish;
        PauseReturn = pauseReturn; PauseBufferDays = pauseBufferDays; ActorId = actorId; RecordedAtUtc = now;
    }

    public Guid Id { get; private set; }
    public Guid AppointmentId { get; private set; }
    public Guid? PauseId { get; private set; }
    public DateOnly AgreedStart { get; private set; }
    public DateOnly AgreedFinish { get; private set; }
    public DateOnly ProposedStart { get; private set; }
    public DateOnly ProposedFinish { get; private set; }
    public DateOnly? PauseReturn { get; private set; }
    public int? PauseBufferDays { get; private set; }
    public string ActorId { get; private set; }
    public DateTimeOffset RecordedAtUtc { get; private set; }
}
