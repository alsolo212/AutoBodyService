namespace AutoBodyService.Domain.Appointments;

/// <summary>Immutable record of a change to the estimated completion or a pause return.</summary>
public sealed class RepairForecastChange
{
    private RepairForecastChange() { ActorId = null!; }
    public RepairForecastChange(Guid appointmentId, Guid? pauseId, DateTimeOffset previousFinishUtc,
        DateTimeOffset newFinishUtc, DateOnly? previousReturn, DateOnly? newReturn, string actorId, DateTimeOffset changedAtUtc)
    {
        Id = Guid.NewGuid(); AppointmentId = appointmentId; PauseId = pauseId;
        PreviousFinishUtc = previousFinishUtc; NewFinishUtc = newFinishUtc;
        PreviousReturn = previousReturn; NewReturn = newReturn; ActorId = actorId; ChangedAtUtc = changedAtUtc;
    }
    public Guid Id { get; private set; }
    public Guid AppointmentId { get; private set; }
    public Guid? PauseId { get; private set; }
    public DateTimeOffset PreviousFinishUtc { get; private set; }
    public DateTimeOffset NewFinishUtc { get; private set; }
    public DateOnly? PreviousReturn { get; private set; }
    public DateOnly? NewReturn { get; private set; }
    public string ActorId { get; private set; }
    public DateTimeOffset ChangedAtUtc { get; private set; }
}
