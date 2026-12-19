namespace AutoBodyService.Domain.Appointments;

/// <summary>Records the known agreed dates before and after an administrative change.</summary>
public sealed class RepairRescheduleEvent
{
    private RepairRescheduleEvent() { ActorId = null!; }
    public RepairRescheduleEvent(Guid appointmentId, string actorId, DateTimeOffset previousStartUtc, DateTimeOffset previousFinishUtc,
        bool previousCalendarDatesOnly, DateTimeOffset newStartUtc, DateTimeOffset newFinishUtc, bool newCalendarDatesOnly, DateTimeOffset changedAtUtc)
    {
        Id = Guid.NewGuid(); AppointmentId = appointmentId; ActorId = actorId;
        PreviousStartUtc = previousStartUtc; PreviousFinishUtc = previousFinishUtc; PreviousCalendarDatesOnly = previousCalendarDatesOnly;
        NewStartUtc = newStartUtc; NewFinishUtc = newFinishUtc; NewCalendarDatesOnly = newCalendarDatesOnly; ChangedAtUtc = changedAtUtc;
    }
    public Guid Id { get; private set; }
    public Guid AppointmentId { get; private set; }
    public string ActorId { get; private set; }
    public DateTimeOffset PreviousStartUtc { get; private set; }
    public DateTimeOffset PreviousFinishUtc { get; private set; }
    public bool PreviousCalendarDatesOnly { get; private set; }
    public DateTimeOffset NewStartUtc { get; private set; }
    public DateTimeOffset NewFinishUtc { get; private set; }
    public bool NewCalendarDatesOnly { get; private set; }
    public DateTimeOffset ChangedAtUtc { get; private set; }
}
