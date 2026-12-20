using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Application.Appointments;

public sealed record RepairPlanningOrder(Guid Id, string CustomerName, string CustomerPhone, string Make, string Model,
    DateOnly Start, DateOnly Finish, DateOnly? AlternativeStart, uint Version, AppointmentStatus Status = AppointmentStatus.Scheduled)
{
    public DateOnly? AlternativeFinish => AlternativeStart?.AddDays(Finish.DayNumber - Start.DayNumber);
}
public sealed record RepairPauseOffer(Guid PauseId, DateOnly ExpectedReturn, RepairPlanningOrder? Candidate, int BufferDays = 2);
public sealed record RepairDelayPreview(Guid AppointmentId, DateOnly Finish, string ConfirmationToken, IReadOnlyList<RepairPlanningOrder> Conflicts);
public sealed record RepairReschedulePreview(Guid AppointmentId, uint Version, DateOnly AgreedStart, DateOnly AgreedFinish, int DurationDays, DateOnly? AlternativeStart, DateOnly? SelectedStart, DateOnly? SelectedFinish, bool Fits);
public sealed record RepairPlanningOverview(IReadOnlyList<RepairPlanningOrder> Conflicts, RepairPlanningOrder? EarlyOpportunity, IReadOnlyList<RepairPauseOffer> PauseOffers, IReadOnlyList<RepairPlanningOrder> Overdue, int PauseBufferDays);

public interface IRepairPlanning
{
    Task<bool> SetPauseBufferAsync(int days, string actorId, CancellationToken cancellationToken);
    Task<RepairPlanningOverview> OverviewAsync(CancellationToken cancellationToken);
    Task<RepairReschedulePreview?> PreviewRescheduleAsync(Guid id, DateOnly? start, CancellationToken cancellationToken);
    Task<RepairPauseOffer?> PauseOfferAsync(Guid pauseId, CancellationToken cancellationToken);
    Task<AdminAppointmentResult> DeclinePauseOfferAsync(Guid pauseId, Guid candidateId, string actorId, CancellationToken cancellationToken);
    Task<RepairDelayPreview?> PreviewDelayAsync(Guid id, DateOnly finish, CancellationToken cancellationToken);
    Task<bool> VerifyDelayAsync(Guid id, DateOnly finish, string token, CancellationToken cancellationToken);
}
