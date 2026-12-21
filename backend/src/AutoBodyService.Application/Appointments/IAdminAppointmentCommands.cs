using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Appointments;

public enum AdminAppointmentResult { Success, NotFound, Conflict, Invalid }
public sealed record RepairPlanCommand(decimal Price, DateTimeOffset PlannedStartUtc, DateTimeOffset EstimatedFinishUtc, bool InspectionPerformed, bool CustomerAgreed = false, string? PriceReason = null, bool CalendarDatesOnly = false);
public sealed record TransitionCommand(AppointmentStatus Target, bool InspectionPerformed, bool PaymentReceived, bool VehicleHandedOver, string? RegistrationNumber = null);
public sealed record ScheduleRepairCommand(DateOnly Start, int DurationDays, decimal Price, bool InspectionPerformed, string? PriceReason = null, string? RegistrationNumber = null, DateOnly? InspectionPerformedOn = null);
public sealed record PauseRepairCommand(string Reason, int DurationDays, bool WorkplaceReleased, int? RemainingWorkDays = null, DateOnly? ExpectedReturn = null, DateOnly? Start = null);
public sealed record CorrectAppointmentDetailsCommand(string Make, string Model, string? Vin, string? RegistrationNumber, string ProblemDescription, string? CustomerName, string? CustomerPhone);

public interface IAdminAppointmentCommands
{
    Task<AdminAppointmentResult> RescheduleInspectionAsync(Guid id, uint version, string actorId, DateTimeOffset startUtc, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> RecordInspectionAsync(Guid id, uint version, string actorId, DateOnly? date, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ClearInspectionAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> PutPlanAsync(Guid id, uint version, string actorId, RepairPlanCommand command, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ScheduleAsync(Guid id, uint version, string actorId, ScheduleRepairCommand command, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> TransitionAsync(Guid id, uint version, string actorId, TransitionCommand command, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> TerminateAsync(Guid id, uint version, string actorId, decimal price, string reason, bool workplaceReleased, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> CancelAsync(Guid id, uint version, string actorId, bool confirmed, string reason, CancellationToken cancellationToken, bool workplaceReleased = false);
    Task<AdminAppointmentResult> PauseAsync(Guid id, uint version, string actorId, PauseRepairCommand command, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ActivateScheduledPauseAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> CancelScheduledPauseAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ReleasePauseWorkplaceAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ResumeAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ResumeWithForecastAsync(Guid id, uint version, string actorId, DateOnly? finish, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> ChangePauseReturnAsync(Guid id, uint version, string actorId, DateOnly expectedReturn, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> DelayAsync(Guid id, uint version, string actorId, DateOnly finish, string confirmationToken, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> RescheduleRepairAsync(Guid id, uint version, string actorId, DateOnly start, bool customerAgreed, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> AcceptEarlierAsync(Guid id, uint version, string actorId, Guid? pauseId, DateOnly start, int? pauseBufferDays, DateOnly? pauseReturn, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> CorrectStatusAsync(Guid id, uint version, string actorId, AppointmentStatus target, string reason, bool confirmed, DateTimeOffset? inspectionStartUtc, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> SetRegistrationNumberAsync(Guid id, uint version, string actorId, string? registrationNumber, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> CorrectDetailsAsync(Guid id, uint version, string actorId, CorrectAppointmentDetailsCommand command, CancellationToken cancellationToken);
}

/// <summary>Describes writes staged together with one appointment change.</summary>
public sealed record AdminAppointmentMutation(AdminAppointmentResult Result, AppointmentStatusEvent? StatusEvent = null,
    PaymentHandoverConfirmation? Confirmation = null, bool PriceChanged = false, bool DatesChanged = false, bool Terminated = false, RepairPause? Pause = null,
    string? DelayToken = null, Guid? OfferPauseId = null, DateOnly? OfferStart = null, int? OfferBufferDays = null, DateOnly? OfferPauseReturn = null, RepairPriceChange? PriceChange = null, bool RegistrationNumberChanged = false, bool DetailsChanged = false, bool InspectionRecorded = false, InspectionRescheduleEvent? Reschedule = null, int? RemainingWorkDays = null, DateOnly? ForecastFinish = null, DateOnly? PauseReturn = null, bool Resume = false, DateOnly? RepairRescheduleStart = null, bool InspectionCleared = false, bool ActivateScheduledPause = false, bool CancelScheduledPause = false, bool ReleasePauseWorkplace = false);

/// <summary>Loads and locks an appointment and commits all staged writes atomically.</summary>
public interface IAdminAppointmentStore
{
    Task<AdminAppointmentResult> ExecuteAsync(Guid id, uint version, string actorId,
        Func<Appointment, DateTimeOffset, AdminAppointmentMutation> mutate, CancellationToken cancellationToken);
}
