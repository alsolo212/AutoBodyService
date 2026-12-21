using AutoBodyService.Domain.Appointments;
using AutoBodyService.Application.Authentication;

namespace AutoBodyService.Application.Appointments;

public sealed class AdminAppointmentCommands(IAdminAppointmentStore store) : IAdminAppointmentCommands
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public Task<AdminAppointmentResult> RescheduleInspectionAsync(Guid id, uint version, string actorId, DateTimeOffset startUtc, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var previous = appointment.InspectionStartUtc;
            appointment.RescheduleInspection(startUtc);
            return new(AdminAppointmentResult.Success, Reschedule: new InspectionRescheduleEvent(id, actorId, previous, startUtc, now));
        }), cancellationToken);

    public Task<AdminAppointmentResult> RecordInspectionAsync(Guid id, uint version, string actorId, DateOnly? date, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            appointment.RecordInspection(date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Kyiv).DateTime), actorId, now);
            return new(AdminAppointmentResult.Success, InspectionRecorded: true);
        }), cancellationToken);

    public Task<AdminAppointmentResult> ClearInspectionAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            appointment.ClearInspection();
            return new(AdminAppointmentResult.Success, InspectionCleared: true);
        }), cancellationToken);

    public Task<AdminAppointmentResult> CorrectStatusAsync(Guid id, uint version, string actorId, AppointmentStatus target,
        string reason, bool confirmed, DateTimeOffset? inspectionStartUtc, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            if (!confirmed) return new(AdminAppointmentResult.Invalid);
            var previous = appointment.Status; var oldSlot = appointment.InspectionStartUtc;
            if (previous == AppointmentStatus.Scheduled && target == AppointmentStatus.InProgress && appointment.RegistrationNumber is null)
                return new(AdminAppointmentResult.Invalid);
            appointment.CorrectStatus(target, inspectionStartUtc);
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForCorrection(id, previous, target, actorId, now, reason,
                previous == AppointmentStatus.Cancelled && !appointment.InspectionPerformed ? oldSlot : null,
                previous == AppointmentStatus.Cancelled && !appointment.InspectionPerformed ? appointment.InspectionStartUtc : null));
        }), cancellationToken);

    public Task<AdminAppointmentResult> PauseAsync(Guid id, uint version, string actorId, PauseRepairCommand command, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Kyiv).DateTime);
            if (command.ExpectedReturn is not { } expected) return new(AdminAppointmentResult.Invalid);
            var start = command.Start ?? today;
            if (start < today || expected <= start || (start > today && command.WorkplaceReleased)) return new(AdminAppointmentResult.Invalid);
            var duration = expected.DayNumber - start.DayNumber;
            var pause = new RepairPause(id, command.Reason, duration, command.WorkplaceReleased, start, actorId, now);
            if (start > today)
            {
                if (appointment.Status != AppointmentStatus.InProgress || appointment.RepairPlan is null) return new(AdminAppointmentResult.Conflict);
                return new(AdminAppointmentResult.Success, Pause: pause, RemainingWorkDays: command.RemainingWorkDays);
            }
            var from = appointment.Status; appointment.PauseRepair();
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now), Pause: pause, RemainingWorkDays: command.RemainingWorkDays);
        }), cancellationToken);

    public Task<AdminAppointmentResult> ActivateScheduledPauseAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var from = appointment.Status; appointment.PauseRepair();
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now), ActivateScheduledPause: true);
        }), cancellationToken);

    public Task<AdminAppointmentResult> CancelScheduledPauseAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => appointment.Status == AppointmentStatus.InProgress
            ? new(AdminAppointmentResult.Success, CancelScheduledPause: true) : new(AdminAppointmentResult.Conflict), cancellationToken);

    public Task<AdminAppointmentResult> ReleasePauseWorkplaceAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => appointment.Status == AppointmentStatus.Paused
            ? new(AdminAppointmentResult.Success, ReleasePauseWorkplace: true) : new(AdminAppointmentResult.Conflict), cancellationToken);

    public Task<AdminAppointmentResult> ResumeAsync(Guid id, uint version, string actorId, CancellationToken cancellationToken) =>
        ResumeWithForecastAsync(id, version, actorId, null, cancellationToken);

    public Task<AdminAppointmentResult> ResumeWithForecastAsync(Guid id, uint version, string actorId, DateOnly? finish, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var from = appointment.Status; appointment.ResumeRepair();
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now), ForecastFinish: finish, Resume: true);
        }), cancellationToken);

    public Task<AdminAppointmentResult> ChangePauseReturnAsync(Guid id, uint version, string actorId, DateOnly expectedReturn, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) =>
            appointment.Status == AppointmentStatus.Paused
                ? new(AdminAppointmentResult.Success, PauseReturn: expectedReturn)
                : new(AdminAppointmentResult.Conflict), cancellationToken);

    public Task<AdminAppointmentResult> DelayAsync(Guid id, uint version, string actorId, DateOnly finish, string confirmationToken, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var plan = appointment.RepairPlan;
            if (plan is null || appointment.Status is not (AppointmentStatus.InProgress or AppointmentStatus.Paused) ||
                finish <= DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(plan.ForecastFinishUtc ?? plan.EstimatedFinishUtc, Kyiv).DateTime) || confirmationToken.Length != 64)
                return new(AdminAppointmentResult.Invalid);
            return new(AdminAppointmentResult.Success, DelayToken: confirmationToken, ForecastFinish: finish);
        }), cancellationToken);

    public Task<AdminAppointmentResult> RescheduleRepairAsync(Guid id, uint version, string actorId, DateOnly start, bool customerAgreed, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) =>
            !customerAgreed ? new(AdminAppointmentResult.Invalid) : appointment.Status != AppointmentStatus.Scheduled || appointment.RepairPlan is null
                ? new(AdminAppointmentResult.Conflict) : new(AdminAppointmentResult.Success, RepairRescheduleStart: start), cancellationToken);

    public Task<AdminAppointmentResult> AcceptEarlierAsync(Guid id, uint version, string actorId, Guid? pauseId, DateOnly start, int? pauseBufferDays, DateOnly? pauseReturn, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) =>
            appointment.Status != AppointmentStatus.Scheduled || appointment.RepairPlan is null
                ? new(AdminAppointmentResult.Conflict)
                : new(AdminAppointmentResult.Success, OfferPauseId: pauseId,
                    OfferStart: start, OfferBufferDays: pauseBufferDays, OfferPauseReturn: pauseReturn), cancellationToken);

    public Task<AdminAppointmentResult> ScheduleAsync(Guid id, uint version, string actorId, ScheduleRepairCommand command, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Kyiv).DateTime);
            if (command.Start < today || command.Start > RepairPeriod.LatestStart(today) || command.Start.Year < 2 || command.DurationDays <= 0 ||
                !RepairPeriod.TryCreate(command.Start, command.DurationDays, out var period) || period.Finish.Year > 9998 || (!appointment.InspectionPerformed && !command.InspectionPerformed))
                return new(AdminAppointmentResult.Invalid);
            var recorded = !appointment.InspectionPerformed;
            if (recorded) appointment.RecordInspection(command.InspectionPerformedOn ?? today, actorId, now);
            var end = period.Finish;
            var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(command.Start.ToDateTime(TimeOnly.MinValue), Kyiv));
            var endUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(end.ToDateTime(TimeOnly.MinValue), Kyiv));
            var plan = new RepairPlan(id, command.Price, startUtc, endUtc, now, calendarDatesOnly: true);
            var priceChange = appointment.RepairPlan is { } old && old.AgreedPrice != command.Price
                ? new RepairPriceChange(id, old.AgreedPrice, command.Price, command.PriceReason ?? "", actorId, now) : null;
            var from = appointment.Status;
            if (command.RegistrationNumber is not null) appointment.SetRegistrationNumber(command.RegistrationNumber);
            appointment.AgreeRepairPlan(plan, true);
            appointment.Schedule(appointment.RepairPlan!, true);
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now), PriceChanged: true, DatesChanged: true, PriceChange: priceChange, InspectionRecorded: recorded);
        }), cancellationToken);

    public Task<AdminAppointmentResult> PutPlanAsync(Guid id, uint version, string actorId, RepairPlanCommand command, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            if (appointment.Status == AppointmentStatus.AwaitingInspection) return new(AdminAppointmentResult.Conflict);
            var plan = new RepairPlan(id, command.Price, command.PlannedStartUtc, command.EstimatedFinishUtc, now);
            var previous = appointment.RepairPlan;
            var priceChanged = previous is null || previous.AgreedPrice != plan.AgreedPrice;
            var datesChanged = previous is null || previous.PlannedStartUtc != plan.PlannedStartUtc || previous.EstimatedFinishUtc != plan.EstimatedFinishUtc;
            var priceChange = priceChanged && previous is not null
                ? new RepairPriceChange(id, previous.AgreedPrice, plan.AgreedPrice, command.PriceReason ?? "", actorId, now) : null;
            if (appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.Cancelled && datesChanged && !command.CustomerAgreed) return new(AdminAppointmentResult.Conflict);
            if (!priceChanged && !datesChanged)
            {
                if (appointment.Status is not (AppointmentStatus.AwaitingInspection or AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused or AppointmentStatus.AwaitingPayment)
                    || (appointment.Status == AppointmentStatus.AwaitingInspection && !command.InspectionPerformed))
                    return new(AdminAppointmentResult.Conflict);
                return new(AdminAppointmentResult.Success);
            }
            if (command.CalendarDatesOnly && (TimeZoneInfo.ConvertTime(plan.PlannedStartUtc, Kyiv).TimeOfDay != TimeSpan.Zero || TimeZoneInfo.ConvertTime(plan.EstimatedFinishUtc, Kyiv).TimeOfDay != TimeSpan.Zero))
                return new(AdminAppointmentResult.Invalid);
            if (appointment.Status == AppointmentStatus.AwaitingInspection) appointment.AgreeRepairPlan(plan, command.InspectionPerformed);
            else if (command.CalendarDatesOnly) appointment.ReviseCalendarRepairPlan(plan.AgreedPrice, plan.PlannedStartUtc, plan.EstimatedFinishUtc, now);
            else appointment.ReviseRepairPlan(plan.AgreedPrice, plan.PlannedStartUtc, plan.EstimatedFinishUtc, now);
            return new(AdminAppointmentResult.Success, PriceChanged: priceChanged, DatesChanged: datesChanged, PriceChange: priceChange);
        }), cancellationToken);

    public Task<AdminAppointmentResult> TransitionAsync(Guid id, uint version, string actorId, TransitionCommand command, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var from = appointment.Status;
            PaymentHandoverConfirmation? confirmation = null;
            switch (command.Target)
            {
                case AppointmentStatus.Scheduled:
                    return new(AdminAppointmentResult.Conflict);
                case AppointmentStatus.InProgress:
                    if (command.RegistrationNumber is not null) appointment.SetRegistrationNumber(command.RegistrationNumber);
                    if (appointment.RegistrationNumber is null) return new(AdminAppointmentResult.Invalid);
                    appointment.StartRepair(); break;
                case AppointmentStatus.AwaitingPayment: appointment.FinishRepair(); break;
                case AppointmentStatus.Completed:
                    appointment.Complete(command.PaymentReceived, command.VehicleHandedOver);
                    confirmation = new PaymentHandoverConfirmation(id, actorId, now);
                    break;
                default: return new(AdminAppointmentResult.Conflict);
            }
            var history = AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now);
            return new(AdminAppointmentResult.Success, history, confirmation);
        }), cancellationToken);

    public Task<AdminAppointmentResult> TerminateAsync(Guid id, uint version, string actorId, decimal price, string reason, bool workplaceReleased, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || price <= 0 || !workplaceReleased)
                return new(AdminAppointmentResult.Invalid);
            var from = appointment.Status;
            var oldPrice = appointment.RepairPlan?.AgreedPrice;
            appointment.TerminateRepair(price, workplaceReleased, now);
            var priceChange = oldPrice is { } previous && previous != price
                ? new RepairPriceChange(id, previous, price, "Ремонт припинено за домовленістю з клієнтом", actorId, now) : null;
            return new(AdminAppointmentResult.Success, AppointmentStatusEvent.ForTermination(id, from, actorId, now, reason),
                PriceChanged: priceChange is not null, Terminated: true, PriceChange: priceChange);
        }), cancellationToken);

    public Task<AdminAppointmentResult> CancelAsync(Guid id, uint version, string actorId, bool confirmed, string reason, CancellationToken cancellationToken, bool workplaceReleased = false) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var from = appointment.Status;
            if ((from is AppointmentStatus.InProgress or AppointmentStatus.Paused) && !workplaceReleased) return new(AdminAppointmentResult.Invalid);
            appointment.CancelByAdmin(confirmed, reason);
            var history = AppointmentStatusEvent.ForTransition(id, from, appointment.Status, actorId, now, reason);
            return new(AdminAppointmentResult.Success, history);
        }), cancellationToken);

    public Task<AdminAppointmentResult> SetRegistrationNumberAsync(Guid id, uint version, string actorId, string? registrationNumber, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            var previous = appointment.RegistrationNumber;
            appointment.SetRegistrationNumber(registrationNumber);
            return new(AdminAppointmentResult.Success, RegistrationNumberChanged: previous != appointment.RegistrationNumber);
        }), cancellationToken);

    public Task<AdminAppointmentResult> CorrectDetailsAsync(Guid id, uint version, string actorId, CorrectAppointmentDetailsCommand command, CancellationToken cancellationToken) =>
        store.ExecuteAsync(id, version, actorId, (appointment, now) => Guard(() =>
        {
            if (appointment.UserId is not null && (command.CustomerName is not null || command.CustomerPhone is not null))
                return new(AdminAppointmentResult.Invalid);
            var phone = appointment.UserId is null ? PhoneNumberNormalizer.Normalize(command.CustomerPhone ?? "") : null;
            if (appointment.UserId is null && phone is null) return new(AdminAppointmentResult.Invalid);
            var before = (appointment.Make, appointment.Model, appointment.Vin, appointment.RegistrationNumber, appointment.ProblemDescription, appointment.CustomerName, appointment.CustomerPhone);
            appointment.CorrectDetails(command.Make, command.Model, command.Vin, command.RegistrationNumber, command.ProblemDescription, command.CustomerName, phone);
            var after = (appointment.Make, appointment.Model, appointment.Vin, appointment.RegistrationNumber, appointment.ProblemDescription, appointment.CustomerName, appointment.CustomerPhone);
            return new(AdminAppointmentResult.Success, DetailsChanged: before != after);
        }), cancellationToken);

    private static AdminAppointmentMutation Guard(Func<AdminAppointmentMutation> action)
    {
        try { return action(); }
        catch (ArgumentException) { return new(AdminAppointmentResult.Invalid); }
        catch (InvalidOperationException) { return new(AdminAppointmentResult.Conflict); }
    }
}
