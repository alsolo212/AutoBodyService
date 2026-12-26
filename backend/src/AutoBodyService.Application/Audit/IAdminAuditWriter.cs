using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Landing;
using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Audit;

/// <summary>Stages safe administrative events in the current business transaction.</summary>
public interface IAdminAuditWriter
{
    void RecordPauseBufferChange(string actorId, int before, int after);
    void RecordRepairCapacityChange(string actorId);
    void RecordRepairOfferDeclined(string actorId, Guid pauseId, Guid appointmentId);
    void RecordWorkshopContactChange(string actorId, bool phone);
    void RecordLandingSectionChange(string actorId, LandingSection section);
    void RecordWeeklyScheduleChange(string actorId, IReadOnlyList<WeeklyInterval> before, IReadOnlyList<WeeklyInterval> after);
    void RecordDateExceptionChange(string actorId, DateOnly date, InspectionException? before, InspectionException? after);
    void RecordAppointmentStatusChange(string actorId, Guid appointmentId, AppointmentStatus from, AppointmentStatus to, Guid? statusEventId = null);
    void RecordRegistrationNumberChange(string actorId, Guid appointmentId);
    void RecordAppointmentDetailsChange(string actorId, Guid appointmentId);
    void RecordInspection(string actorId, Guid appointmentId, DateOnly date);
    void RecordInspectionCleared(string actorId, Guid appointmentId, DateOnly? previousDate, string? previousActorId, DateTimeOffset? previousRecordedAt);
    void RecordPauseWorkplaceReleased(string actorId, Guid appointmentId, Guid pauseId);
    void RecordInspectionRescheduled(string actorId, Guid appointmentId, DateTimeOffset previous, DateTimeOffset next);
    void RecordAssignmentChange(string actorId, Guid assignmentId, Guid appointmentId, Guid employeeId, bool released, bool automatic);
    Task<AuditPage> ReadAsync(AuditQuery query, CancellationToken cancellationToken);
    void RecordRepairPlanChange(string actorId, Guid appointmentId, bool priceChanged, bool datesChanged);
    void RecordPriceItemChange(string actorId, Guid priceItemId, bool created);
    void RecordManualContact(string actorId, Guid appointmentId, ManualContactReason reason);
    void RecordAccountAction(string actorId, string targetId, string action, bool? value);
    void RecordExpenseChange(string actorId, Guid expenseId, decimal? beforeAmount, decimal afterAmount,
        bool beforeHasDescription, bool afterHasDescription, bool descriptionChanged);
}
