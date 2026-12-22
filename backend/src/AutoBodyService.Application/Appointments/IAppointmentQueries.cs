using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Appointments;

/// <summary>Optional categories of a customer's appointments.</summary>
public enum AppointmentCategory { Active, Completed, Cancelled }

/// <summary>Customer-safe overview of an appointment.</summary>
public sealed record AppointmentSummary(Guid Id, string Make, string Model, string? MaskedVin,
    DateTimeOffset InspectionStartUtc, AppointmentStatus Status, AgreedRepairDetails? RepairPlan,
    string? RegistrationNumber = null, DateOnly? PauseExpectedReturn = null, bool InspectionPerformed = false, DateOnly? InspectionPerformedOn = null, bool RepairTerminated = false, DateOnly? ActualRepairStartedOn = null, DateOnly? ActualRepairFinishedOn = null);
/// <summary>Price and dates agreed after inspection.</summary>
public sealed record AgreedRepairDetails(decimal AgreedPrice, string Currency, DateTimeOffset PlannedStartUtc, DateTimeOffset EstimatedFinishUtc, bool CalendarDatesOnly = false, DateTimeOffset? ForecastFinishUtc = null, bool ForecastCalendarDatesOnly = false)
{
    public string AgreedPriceExact => AgreedPrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
/// <summary>Participant identity intended for the customer, without assignment internals.</summary>
public sealed record AppointmentParticipant(string Name, string Specialization);
/// <summary>Customer-visible status transition.</summary>
public sealed record CustomerStatusHistory(AppointmentStatus? FromStatus, AppointmentStatus ToStatus, DateTimeOffset ChangedAtUtc);
/// <summary>Administrative status transition including its actor and reason.</summary>
public sealed record AdminStatusHistory(AppointmentStatus? FromStatus, AppointmentStatus ToStatus, DateTimeOffset ChangedAtUtc, string ActorName, string? Reason,
    bool IsCorrection = false, DateTimeOffset? PreviousInspectionStartUtc = null, DateTimeOffset? NewInspectionStartUtc = null);
/// <summary>A recorded manual interaction, not a delivery receipt.</summary>
public sealed record AdminManualContact(ManualContactReason Reason, string ActorName, DateTimeOffset RecordedAtUtc);
public sealed record AdminInspectionReschedule(DateTimeOffset PreviousStartUtc, DateTimeOffset NewStartUtc, string ActorName, DateTimeOffset ChangedAtUtc);
/// <summary>Server-recorded confirmation of payment and handover.</summary>
public sealed record AdminPaymentConfirmation(string ActorName, DateTimeOffset PaidAtUtc, DateTimeOffset HandedOverAtUtc);
/// <summary>Assignment history with the actor and worker snapshot.</summary>
public sealed record AdminAssignmentDetails(Guid Id, Guid EmployeeId, string Name, string Specialization, string AssignedById,
    string AssignedByName, DateTimeOffset AssignedAtUtc, DateTimeOffset? ReleasedAtUtc, string? ReleasedById, string? ReleasedByName);
public sealed record AdminPauseDetails(Guid Id, string Reason, int DurationDays, bool WorkplaceReleased, DateOnly StartedOn, DateOnly ExpectedReturn, int? RemainingWorkDays = null, bool IsScheduled = false);
public sealed record AdminPauseHistory(string Reason, int DurationDays, bool WorkplaceReleased, DateOnly StartedOn, DateOnly ExpectedReturn, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc, string? StartedByName = null, string? EndedByName = null, int? RemainingWorkDays = null);
public sealed record ForecastChangeDetails(DateTimeOffset PreviousFinishUtc, DateTimeOffset NewFinishUtc, DateOnly? PreviousReturn, DateOnly? NewReturn, string ActorName, DateTimeOffset ChangedAtUtc);
public sealed record RepairRescheduleDetails(DateTimeOffset PreviousStartUtc, DateTimeOffset PreviousFinishUtc, bool PreviousCalendarDatesOnly,
    DateTimeOffset NewStartUtc, DateTimeOffset NewFinishUtc, bool NewCalendarDatesOnly, string ActorName, DateTimeOffset ChangedAtUtc);
public sealed record PriceChangeDetails(decimal OldPrice, decimal NewPrice, string Reason, DateTimeOffset ChangedAtUtc)
{
    public string OldPriceExact => OldPrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string NewPriceExact => NewPrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
public sealed record CustomerForecastChange(DateTimeOffset PreviousFinishUtc, DateTimeOffset NewFinishUtc, DateOnly? PreviousReturn, DateOnly? NewReturn, DateTimeOffset ChangedAtUtc);
public sealed record CustomerRepairReschedule(DateTimeOffset PreviousStartUtc, DateTimeOffset PreviousFinishUtc, bool PreviousCalendarDatesOnly,
    DateTimeOffset NewStartUtc, DateTimeOffset NewFinishUtc, bool NewCalendarDatesOnly, DateTimeOffset ChangedAtUtc);
/// <summary>Owner-visible details, including the workers who participated.</summary>
public sealed record CustomerAppointmentDetails(Guid Id, string? Vin, string Make, string Model, string ProblemDescription,
    DateTimeOffset InspectionStartUtc, AppointmentStatus Status, IReadOnlyList<CustomerStatusHistory> History,
    AgreedRepairDetails? RepairPlan, IReadOnlyList<AppointmentParticipant> Participants, IReadOnlyList<PriceChangeDetails>? PriceChanges = null,
    string? RegistrationNumber = null, bool InspectionPerformed = false, DateOnly? InspectionPerformedOn = null, DateOnly? PauseExpectedReturn = null, bool RepairTerminated = false, DateOnly? ActualRepairStartedOn = null, DateOnly? ActualRepairFinishedOn = null, IReadOnlyList<CustomerForecastChange>? ForecastHistory = null, IReadOnlyList<CustomerRepairReschedule>? RepairReschedules = null);
/// <summary>Administrative details of an appointment and its customer.</summary>
public sealed record AdminAppointmentDetails(Guid Id, string? Vin, string Make, string Model, string ProblemDescription,
    DateTimeOffset InspectionStartUtc, AppointmentStatus Status, string CustomerName, string CustomerPhone,
    IReadOnlyList<AdminStatusHistory> History, AgreedRepairDetails? RepairPlan, IReadOnlyList<AppointmentParticipant> Participants, uint Version,
    AdminPaymentConfirmation? PaymentConfirmation, IReadOnlyList<AdminManualContact> ManualContacts, IReadOnlyList<AdminAssignmentDetails> Assignments,
    AdminPauseDetails? ActivePause = null, bool DateConflict = false, DateOnly? AlternativeStart = null, IReadOnlyList<AdminPauseHistory>? PauseHistory = null,
    IReadOnlyList<AdminPaymentConfirmation>? PaymentHistory = null, IReadOnlyList<PriceChangeDetails>? PriceChanges = null, string? RegistrationNumber = null, bool IsGuest = false,
    bool InspectionPerformed = false, DateOnly? InspectionPerformedOn = null, DateTimeOffset? InspectionRecordedAtUtc = null, string? InspectionRecordedByName = null,
    bool NeedsReschedule = false, IReadOnlyList<AdminInspectionReschedule>? InspectionReschedules = null, bool IsOverdue = false, int? SuggestedRemainingWorkDays = null, IReadOnlyList<ForecastChangeDetails>? ForecastHistory = null, IReadOnlyList<RepairRescheduleDetails>? RepairReschedules = null, bool RepairTerminated = false, DateOnly? ActualRepairStartedOn = null, DateOnly? ActualRepairFinishedOn = null, DateOnly? ConflictDate = null);

public interface IAppointmentQueries
{
    Task<IReadOnlyList<AppointmentSummary>> GetMineAsync(string userId, AppointmentCategory? category, CancellationToken cancellationToken);
    Task<CustomerAppointmentDetails?> GetOwnAsync(Guid id, string userId, CancellationToken cancellationToken);
    Task<AdminAppointmentDetails?> GetForAdminAsync(Guid id, CancellationToken cancellationToken);
}
