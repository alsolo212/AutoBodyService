namespace AutoBodyService.Domain.Appointments;

/// <summary>
/// Represents a customer's appointment for an initial vehicle inspection.
/// </summary>
public sealed class Appointment
{
    private readonly List<AppointmentStatusEvent> _statusEvents = [];

    // EF materialization must not create a second initial event.
    private Appointment()
    {
        CreatedById = Make = Model = ProblemDescription = null!;
    }

    public Appointment(
        Guid id,
        string userId,
        DateTimeOffset inspectionStartUtc,
        string? vin,
        string make,
        string model,
        string problemDescription,
        DateTimeOffset createdAtUtc) : this(id, userId, userId, null, null, inspectionStartUtc, vin, make, model, problemDescription, createdAtUtc)
    { }

    public static Appointment ForGuest(Guid id, string createdById, string customerName, string customerPhone,
        DateTimeOffset inspectionStartUtc, string? vin, string make, string model, string problemDescription, DateTimeOffset createdAtUtc) =>
        new(id, null, createdById, customerName, customerPhone, inspectionStartUtc, vin, make, model, problemDescription, createdAtUtc);

    private Appointment(Guid id, string? userId, string createdById, string? customerName, string? customerPhone,
        DateTimeOffset inspectionStartUtc, string? vin, string make, string model, string problemDescription, DateTimeOffset createdAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdById);
        if (userId is null && (string.IsNullOrWhiteSpace(customerName) || string.IsNullOrWhiteSpace(customerPhone)))
            throw new ArgumentException("Guest contact details are required.");
        if (userId is not null && (string.IsNullOrWhiteSpace(userId) || customerName is not null || customerPhone is not null))
            throw new ArgumentException("An appointment must have one customer identity.");
        ArgumentException.ThrowIfNullOrWhiteSpace(make);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (!ProblemDescriptionValidator.IsValid(problemDescription))
            throw new ArgumentException("A text description of the problem is required.", nameof(problemDescription));

        vin = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim();
        if (vin is not null && (vin.Length != 17 || vin.Any(c => !(c is >= '0' and <= '9' or >= 'A' and <= 'H' or >= 'J' and <= 'N' or 'P' or >= 'R' and <= 'Z'))))
        {
            throw new ArgumentException("VIN must contain exactly 17 permitted uppercase letters or digits.", nameof(vin));
        }

        if (inspectionStartUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Inspection time must use the UTC offset.", nameof(inspectionStartUtc));
        }

        if (createdAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Creation time must use the UTC offset.", nameof(createdAtUtc));
        }

        Id = id;
        UserId = userId;
        CreatedById = createdById;
        CustomerName = customerName?.Trim();
        CustomerPhone = customerPhone;
        InspectionStartUtc = inspectionStartUtc;
        Vin = vin;
        Make = make.Trim();
        Model = model.Trim();
        ProblemDescription = problemDescription.Trim();
        CreatedAtUtc = createdAtUtc;
        Status = AppointmentStatus.AwaitingInspection;
        _statusEvents.Add(new AppointmentStatusEvent(Guid.NewGuid(), Id, null, Status, CreatedById, CreatedAtUtc, null));
    }

    public Guid Id { get; }

    public string? UserId { get; }
    public string CreatedById { get; }
    public string? CustomerName { get; private set; }
    public string? CustomerPhone { get; private set; }

    public DateTimeOffset InspectionStartUtc { get; private set; }

    public void RescheduleInspection(DateTimeOffset newStartUtc)
    {
        if (Status != AppointmentStatus.AwaitingInspection || InspectionPerformed)
            throw new InvalidOperationException("Only an unperformed inspection can be rescheduled.");
        if (newStartUtc.Offset != TimeSpan.Zero || newStartUtc.Year is < 2 or > 9998 || newStartUtc == InspectionStartUtc)
            throw new ArgumentException("Invalid inspection slot.", nameof(newStartUtc));
        InspectionStartUtc = newStartUtc;
    }

    // Legacy facts can lack a reliable date or recording actor.
    public bool InspectionPerformed { get; private set; }
    public DateOnly? InspectionPerformedOn { get; private set; }
    public DateTimeOffset? InspectionRecordedAtUtc { get; private set; }
    public string? InspectionRecordedById { get; private set; }
    public DateTimeOffset? InspectedBookingStartUtc { get; private set; }

    public void RecordInspection(DateOnly performedOn, string actorId, DateTimeOffset nowUtc)
    {
        if (Status != AppointmentStatus.AwaitingInspection || InspectionPerformed)
            throw new InvalidOperationException("This inspection cannot be recorded.");
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        if (nowUtc.Offset != TimeSpan.Zero) throw new ArgumentException("Time must use UTC.", nameof(nowUtc));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        if (performedOn > today || performedOn.Year < 2) throw new ArgumentException("Invalid inspection date.", nameof(performedOn));
        InspectionPerformed = true;
        InspectionPerformedOn = performedOn;
        InspectionRecordedAtUtc = nowUtc;
        InspectionRecordedById = actorId;
        InspectedBookingStartUtc = InspectionStartUtc;
    }

    /// <summary>Corrects an inspection fact recorded in error; its audit remains intact.</summary>
    public void ClearInspection()
    {
        if (Status != AppointmentStatus.AwaitingInspection || !InspectionPerformed)
            throw new InvalidOperationException("This inspection cannot be cleared.");
        InspectionPerformed = false;
        InspectionPerformedOn = null;
        InspectionRecordedAtUtc = null;
        InspectionRecordedById = null;
        InspectedBookingStartUtc = null;
    }

    public string? Vin { get; private set; }
    public const int MaxRegistrationNumberLength = 32;
    public string? RegistrationNumber { get; private set; }

    public void SetRegistrationNumber(string? value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (normalized is { Length: > MaxRegistrationNumberLength } || (normalized?.Any(char.IsControl) ?? false))
            throw new ArgumentException("Invalid vehicle registration number.", nameof(value));
        RegistrationNumber = normalized;
    }

    public string Make { get; private set; }

    public string Model { get; private set; }

    public string ProblemDescription { get; private set; }

    /// <summary>Corrects order details without changing the customer account or inspection time.</summary>
    public void CorrectDetails(string make, string model, string? vin, string? registrationNumber,
        string problemDescription, string? guestName, string? guestPhone)
    {
        if (string.IsNullOrWhiteSpace(make) || make.Trim().Length > 200 || make.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(model) || model.Trim().Length > 200 || model.Any(char.IsControl) ||
            problemDescription is null || problemDescription.Length > 5000 || !ProblemDescriptionValidator.IsValid(problemDescription))
            throw new ArgumentException("Invalid appointment details.");
        var normalizedVin = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim();
        if (normalizedVin is not null && (normalizedVin.Length != 17 || normalizedVin.Any(c => !(c is >= '0' and <= '9' or >= 'A' and <= 'H' or >= 'J' and <= 'N' or 'P' or >= 'R' and <= 'Z'))))
            throw new ArgumentException("Invalid VIN.");
        var plate = string.IsNullOrWhiteSpace(registrationNumber) ? null : registrationNumber.Trim();
        if (plate is { Length: > MaxRegistrationNumberLength } || (plate?.Any(char.IsControl) ?? false))
            throw new ArgumentException("Invalid vehicle registration number.");
        if (UserId is not null && (guestName is not null || guestPhone is not null))
            throw new InvalidOperationException("Account contact details cannot be changed through an appointment.");
        if (UserId is null && (string.IsNullOrWhiteSpace(guestName) || guestName.Trim().Length > 200 || guestName.Any(char.IsControl) || string.IsNullOrWhiteSpace(guestPhone)))
            throw new ArgumentException("Guest contact details are required.");

        Make = make.Trim(); Model = model.Trim(); Vin = normalizedVin; RegistrationNumber = plate;
        ProblemDescription = problemDescription.Trim();
        if (UserId is null) { CustomerName = guestName!.Trim(); CustomerPhone = guestPhone; }
    }

    public AppointmentStatus Status { get; private set; }
    public bool RepairTerminated { get; private set; }
    // Calendar dates of observed events, independent of the agreement and forecast.
    public DateOnly? ActualRepairStartedOn { get; private set; }
    public DateOnly? ActualRepairFinishedOn { get; private set; }
    public DateTimeOffset? WorkplaceOccupiedAtUtc { get; private set; }

    /// <summary>Records when the current workplace occupancy began; null means unknown or unoccupied.</summary>
    public void SetWorkplaceOccupiedAt(DateTimeOffset? value)
    {
        if (value is { Offset: var offset } && offset != TimeSpan.Zero) throw new ArgumentException("Time must use UTC.", nameof(value));
        WorkplaceOccupiedAtUtc = value;
    }

    /// <summary>Updates current facts for a recorded transition; its UTC event remains in history.</summary>
    public void ApplyRepairStatusFacts(AppointmentStatusEvent change, DateOnly localDate)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.AppointmentId != Id || change.FromStatus is null || change.ToStatus != Status)
            throw new ArgumentException("The status event must describe this appointment's current transition.", nameof(change));

        var from = change.FromStatus.Value;
        if (change.IsCorrection && Status is (AppointmentStatus.AwaitingInspection or AppointmentStatus.Scheduled))
        {
            ActualRepairStartedOn = null;
            ActualRepairFinishedOn = null;
        }
        else if (change.IsCorrection && from == AppointmentStatus.Cancelled)
        {
            // A restored active stage retains a known start, but the cancellation is no longer its current end.
            ActualRepairFinishedOn = null;
        }
        else if (Status == AppointmentStatus.InProgress && from == AppointmentStatus.Scheduled)
        {
            ActualRepairStartedOn = localDate;
            ActualRepairFinishedOn = null;
        }
        else if (change.IsCorrection && Status is (AppointmentStatus.InProgress or AppointmentStatus.Paused))
        {
            ActualRepairFinishedOn = null;
        }
        else if (Status == AppointmentStatus.AwaitingPayment && from is (AppointmentStatus.InProgress or AppointmentStatus.Paused))
        {
            ActualRepairFinishedOn = localDate;
        }
        else if (Status == AppointmentStatus.Cancelled && from is (AppointmentStatus.InProgress or AppointmentStatus.Paused))
        {
            ActualRepairFinishedOn = localDate;
        }
    }

    /// <summary>Ends a partially performed repair after its terms and removal are confirmed.</summary>
    public void TerminateRepair(decimal price, bool workplaceReleased, DateTimeOffset nowUtc)
    {
        if (Status is not (AppointmentStatus.InProgress or AppointmentStatus.Paused) || RepairPlan is null)
            throw new InvalidOperationException("Only an active or paused repair can be terminated.");
        if (!workplaceReleased || price <= 0) throw new ArgumentException("Positive agreed price and removal are required.");
        ReviseRepairPlan(price, RepairPlan.PlannedStartUtc, RepairPlan.EstimatedFinishUtc, nowUtc);
        Status = AppointmentStatus.AwaitingPayment;
        RepairTerminated = true;
    }

    public bool CanRecordManualContact() => Status is not (AppointmentStatus.Completed or AppointmentStatus.Cancelled);

    public RepairPlan? RepairPlan { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; }

    public IReadOnlyCollection<AppointmentStatusEvent> StatusEvents => _statusEvents.AsReadOnly();

    /// <summary>Cancels a future inspection after the caller has verified ownership.</summary>
    public AppointmentStatusEvent? CancelByOwner(DateTimeOffset nowUtc)
    {
        if (nowUtc.Offset != TimeSpan.Zero) throw new ArgumentException("Time must use the UTC offset.", nameof(nowUtc));
        if (UserId is null || Status != AppointmentStatus.AwaitingInspection || InspectionPerformed || InspectionStartUtc <= nowUtc)
            return null;

        var statusEvent = new AppointmentStatusEvent(Guid.NewGuid(), Id, Status, AppointmentStatus.Cancelled, UserId, nowUtc, null);
        Status = AppointmentStatus.Cancelled;
        _statusEvents.Add(statusEvent);
        return statusEvent;
    }

    public void Schedule(RepairPlan repairPlan, bool inspectionPerformed)
    {
        ArgumentNullException.ThrowIfNull(repairPlan);

        if (Status != AppointmentStatus.AwaitingInspection)
        {
            throw new InvalidOperationException(
                "Only an appointment awaiting inspection can be scheduled.");
        }

        if (repairPlan.AppointmentId != Id)
        {
            throw new ArgumentException(
                "The repair plan must belong to this appointment.",
                nameof(repairPlan));
        }

        if (!inspectionPerformed)
            throw new InvalidOperationException("The inspection must be performed before scheduling.");

        RepairPlan = repairPlan;
        Status = AppointmentStatus.Scheduled;
    }

    /// <summary>Stores the agreement after inspection without advancing the status.</summary>
    public void AgreeRepairPlan(RepairPlan plan, bool inspectionPerformed)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (Status != AppointmentStatus.AwaitingInspection)
            throw new InvalidOperationException("An initial agreement requires an appointment awaiting inspection.");
        if (plan.AppointmentId != Id) throw new ArgumentException("The plan belongs to another appointment.", nameof(plan));
        if (!inspectionPerformed) throw new InvalidOperationException("The inspection must be performed before agreement.");
        if (RepairPlan is null) RepairPlan = plan;
        else
        {
            if (plan.UpdatedAtUtc < RepairPlan.UpdatedAtUtc) throw new ArgumentException("The agreement cannot be backdated.", nameof(plan));
            RepairPlan.Update(plan.AgreedPrice, plan.PlannedStartUtc, plan.EstimatedFinishUtc, plan.UpdatedAtUtc);
            RepairPlan.SetCalendarDatesOnly(plan.CalendarDatesOnly);
        }
    }

    public void StartRepair() => MoveFrom(AppointmentStatus.Scheduled, AppointmentStatus.InProgress);

    public void PauseRepair() => MoveFrom(AppointmentStatus.InProgress, AppointmentStatus.Paused);

    public void ResumeRepair() => MoveFrom(AppointmentStatus.Paused, AppointmentStatus.InProgress);

    public void ReviseRepairPlan(decimal agreedPrice, DateTimeOffset plannedStartUtc, DateTimeOffset estimatedFinishUtc, DateTimeOffset updatedAtUtc)
    {
        if ((Status is not (AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused or AppointmentStatus.AwaitingPayment) &&
             !(Status == AppointmentStatus.Cancelled && InspectionPerformed)) || RepairPlan is null)
            throw new InvalidOperationException("An eligible appointment with an agreed plan is required.");
        if (updatedAtUtc < RepairPlan.UpdatedAtUtc)
            throw new ArgumentException("The update cannot precede the previous agreement.", nameof(updatedAtUtc));
        var datesChanged = plannedStartUtc != RepairPlan.PlannedStartUtc || estimatedFinishUtc != RepairPlan.EstimatedFinishUtc;
        RepairPlan.Update(agreedPrice, plannedStartUtc, estimatedFinishUtc, updatedAtUtc);
        if (datesChanged) RepairPlan.SetCalendarDatesOnly(false);
    }

    public void ReviseCalendarRepairPlan(decimal agreedPrice, DateTimeOffset startUtc, DateTimeOffset finishUtc, DateTimeOffset updatedAtUtc)
    {
        ReviseRepairPlan(agreedPrice, startUtc, finishUtc, updatedAtUtc);
        RepairPlan!.SetCalendarDatesOnly(true);
    }

    public void FinishRepair() => MoveFrom(AppointmentStatus.InProgress, AppointmentStatus.AwaitingPayment);

    public void Complete(bool paymentReceived, bool vehicleHandedOver)
    {
        if (Status != AppointmentStatus.AwaitingPayment)
            throw new InvalidOperationException("Only an appointment awaiting payment can be completed.");
        if (!paymentReceived || !vehicleHandedOver)
            throw new InvalidOperationException("Payment and vehicle handover must both be confirmed.");

        Status = AppointmentStatus.Completed;
    }

    public void CorrectStatus(AppointmentStatus target, DateTimeOffset? inspectionStartUtc)
    {
        if (target is AppointmentStatus.Completed or AppointmentStatus.Cancelled || !Enum.IsDefined(target) || target == Status)
            throw new InvalidOperationException("Invalid correction target.");
        if (target != AppointmentStatus.AwaitingInspection && RepairPlan is null)
            throw new InvalidOperationException("A repair plan is required for this status.");
        if (Status == AppointmentStatus.AwaitingInspection && target != AppointmentStatus.AwaitingInspection && !InspectionPerformed)
            throw new InvalidOperationException("The inspection must be recorded before advancing the order.");
        if (inspectionStartUtc is not null)
        {
            if (InspectionPerformed && inspectionStartUtc != InspectionStartUtc)
                throw new InvalidOperationException("A completed inspection cannot be moved to another slot.");
            if (Status != AppointmentStatus.Cancelled || inspectionStartUtc.Value.Offset != TimeSpan.Zero || inspectionStartUtc.Value.Year is < 2 or > 9998)
                throw new ArgumentException("Only a cancelled inspection can be rescheduled.");
            InspectionStartUtc = inspectionStartUtc.Value;
        }
        Status = target;
        if (target != AppointmentStatus.AwaitingPayment) RepairTerminated = false;
    }

    /// <summary>Cancels a repair after the caller has verified operator authorization.</summary>
    public void CancelByAdmin(bool confirmed, string reason)
    {
        if (Status is not (AppointmentStatus.AwaitingInspection or AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused))
            throw new InvalidOperationException("This appointment cannot be cancelled.");
        if (!confirmed)
            throw new InvalidOperationException("Cancellation must be confirmed.");
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        Status = AppointmentStatus.Cancelled;
    }

    private void MoveFrom(AppointmentStatus expected, AppointmentStatus next)
    {
        if (Status != expected)
            throw new InvalidOperationException("This status transition is not allowed.");
        Status = next;
    }
}
