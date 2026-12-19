namespace AutoBodyService.Domain.Appointments;

/// <summary>An administrative change to the booked inspection, separate from status and contact history.</summary>
public sealed class InspectionRescheduleEvent
{
    private InspectionRescheduleEvent() { ActorId = null!; }
    public InspectionRescheduleEvent(Guid appointmentId, string actorId, DateTimeOffset previousStartUtc, DateTimeOffset newStartUtc, DateTimeOffset changedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (previousStartUtc.Offset != TimeSpan.Zero || newStartUtc.Offset != TimeSpan.Zero || changedAtUtc.Offset != TimeSpan.Zero || previousStartUtc == newStartUtc)
            throw new ArgumentException("Invalid reschedule event.");
        Id = Guid.NewGuid(); AppointmentId = appointmentId; ActorId = actorId;
        PreviousStartUtc = previousStartUtc; NewStartUtc = newStartUtc; ChangedAtUtc = changedAtUtc;
    }
    public Guid Id { get; private set; }
    public Guid AppointmentId { get; private set; }
    public string ActorId { get; private set; }
    public DateTimeOffset PreviousStartUtc { get; private set; }
    public DateTimeOffset NewStartUtc { get; private set; }
    public DateTimeOffset ChangedAtUtc { get; private set; }
}
