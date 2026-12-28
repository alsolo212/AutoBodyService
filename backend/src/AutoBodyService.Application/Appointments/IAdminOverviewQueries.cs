using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Appointments;

public sealed record AdminAppointmentFilter(AppointmentStatus? Status, string? Search, DateOnly? From, DateOnly? To,
    string Sort, bool Descending, int Page, int PageSize, bool IncludePaused = false, bool OnlyUninspected = false);
public sealed record AdminAppointmentListItem(Guid Id, string CustomerName, string? Vin, string Make, string Model,
    DateTimeOffset InspectionStartUtc, DateTimeOffset InspectionStartLocal, AppointmentStatus Status, AgreedRepairDetails? RepairPlan, uint Version, bool DateConflict = false, string? RegistrationNumber = null, bool InspectionPerformed = false, DateOnly? InspectionPerformedOn = null, bool NeedsReschedule = false, bool IsOverdue = false, DateOnly? PauseExpectedReturn = null, DateOnly? AlternativeStart = null, bool RepairTerminated = false, DateOnly? ActualRepairStartedOn = null, DateOnly? ActualRepairFinishedOn = null, bool IsOverCapacity = false, bool HasActivePause = false, DateOnly? ConflictDate = null);
public sealed record AdminAppointmentPage(IReadOnlyList<AdminAppointmentListItem> Items, int Page, int PageSize, int Total);
public sealed record AdminWorkingCounts(int AwaitingInspection, int Scheduled, int InProgress, int AwaitingPayment);
public sealed record AdminDashboardItem(Guid Id, string CustomerName, string Make, string Model, AppointmentStatus Status,
    DateTimeOffset InspectionStartUtc, DateTimeOffset InspectionStartLocal, DateTimeOffset OccurredAtUtc, Guid? EventId = null);
public sealed record AdminContactTask(Guid AppointmentId, string CustomerName, string Make, string Model, ManualContactReason Reason, DateTimeOffset? TriggeredAtUtc);
public sealed record AdminDashboard(AdminWorkingCounts Counts, IReadOnlyList<AdminDashboardItem> UpcomingInspections,
    IReadOnlyList<AdminDashboardItem> NewAppointments, IReadOnlyList<AdminDashboardItem> Cancellations, IReadOnlyList<AdminContactTask> ContactTasks);
public enum DashboardList { Upcoming, New, Cancellations }
public sealed record DashboardPage<T>(IReadOnlyList<T> Items, int Offset, bool HasMore);

/// <summary>Counts of unresolved items shown in administrative navigation.</summary>
public sealed record AdminNavigationCounts(int Workspace, int Orders);

public interface IAdminOverviewQueries
{
    Task<AdminNavigationCounts> GetNavigationCountsAsync(CancellationToken cancellationToken);
    Task<AdminAppointmentPage> GetAppointmentsAsync(AdminAppointmentFilter filter, CancellationToken cancellationToken);
    Task<AdminDashboard> GetDashboardAsync(CancellationToken cancellationToken);
    Task<DashboardPage<AdminDashboardItem>> GetDashboardItemsAsync(DashboardList list, int offset, int limit, CancellationToken cancellationToken);
    Task<DashboardPage<AdminContactTask>> GetContactTasksAsync(int offset, int limit, CancellationToken cancellationToken);
}
public enum ManualContactResult { Recorded, NotFound, Invalid, Conflict }
public interface IManualContactService
{
    Task<ManualContactResult> RecordAsync(Guid appointmentId, ManualContactReason reason, string actorId, uint expectedVersion, string expectedPhone, string expectedName, CancellationToken cancellationToken);
}
