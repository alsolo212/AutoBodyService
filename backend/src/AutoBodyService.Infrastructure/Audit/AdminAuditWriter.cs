using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using AutoBodyService.Application.Audit;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Landing;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.Infrastructure.Audit;

public sealed class AdminAuditWriter(ApplicationDbContext db, TimeProvider clock) : IAdminAuditWriter
{
    public void RecordPauseBufferChange(string actorId, int before, int after) => Add(actorId, "PauseBufferChanged", "RepairCapacity", "1", new { before, after });
    public void RecordRepairCapacityChange(string actorId) => Add(actorId, "RepairCapacityChanged", "RepairCapacity", "1", new { });
    public void RecordRepairOfferDeclined(string actorId, Guid pauseId, Guid appointmentId) =>
        Add(actorId, "RepairOfferDeclined", "Appointment", appointmentId.ToString("D"), new { pauseId });
    public void RecordWorkshopContactChange(string actorId, bool phone) =>
        Add(actorId, phone ? "WorkshopPhoneChanged" : "WorkshopAddressChanged", "WorkshopContacts", "1", new { });
    public void RecordLandingSectionChange(string actorId, LandingSection section) =>
        Add(actorId, "LandingSectionChanged", "LandingSection", section.ToString(), new { });
    public void RecordRegistrationNumberChange(string actorId, Guid appointmentId) =>
        Add(actorId, "AppointmentRegistrationNumberChanged", "Appointment", appointmentId.ToString("D"), new { });
    public void RecordAppointmentDetailsChange(string actorId, Guid appointmentId) =>
        Add(actorId, "AppointmentDetailsChanged", "Appointment", appointmentId.ToString("D"), new { });
    public void RecordInspection(string actorId, Guid appointmentId, DateOnly date) =>
        Add(actorId, "InspectionPerformed", "Appointment", appointmentId.ToString("D"), new { date });
    public void RecordInspectionCleared(string actorId, Guid appointmentId, DateOnly? previousDate, string? previousActorId, DateTimeOffset? previousRecordedAt) =>
        Add(actorId, "InspectionCleared", "Appointment", appointmentId.ToString("D"), new { previousDate, previousActorId, previousRecordedAt });
    public void RecordPauseWorkplaceReleased(string actorId, Guid appointmentId, Guid pauseId) =>
        Add(actorId, "PauseWorkplaceReleased", "Appointment", appointmentId.ToString("D"), new { pauseId });
    public void RecordInspectionRescheduled(string actorId, Guid appointmentId, DateTimeOffset previous, DateTimeOffset next) =>
        Add(actorId, "InspectionRescheduled", "Appointment", appointmentId.ToString("D"), new { previous, next });

    public void RecordWeeklyScheduleChange(string actorId, IReadOnlyList<WeeklyInterval> before, IReadOnlyList<WeeklyInterval> after) =>
        Add(actorId, "InspectionScheduleChanged", "InspectionSchedule", "1", new { before, after });

    public void RecordDateExceptionChange(string actorId, DateOnly date, InspectionException? before, InspectionException? after) =>
        Add(actorId, "InspectionExceptionChanged", "InspectionDate", date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            new { before = SafeException(before), after = SafeException(after) });

    public void RecordAppointmentStatusChange(string actorId, Guid appointmentId, AppointmentStatus from, AppointmentStatus to, Guid? statusEventId = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        if (!Enum.IsDefined(from) || !Enum.IsDefined(to)) throw new ArgumentOutOfRangeException(nameof(to));
        Add(actorId, "AppointmentStatusChanged", "Appointment", appointmentId.ToString("D"), new { from = from.ToString(), to = to.ToString(), statusEventId });
    }

    public void RecordAssignmentChange(string actorId, Guid assignmentId, Guid appointmentId, Guid employeeId, bool released, bool automatic)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(employeeId, Guid.Empty);
        if (automatic && !released) throw new ArgumentException("Only release can be automatic.");
        Add(actorId, released ? "AssignmentReleased" : "AssignmentCreated", "EmployeeAssignment", assignmentId.ToString("D"),
            new { appointmentId, employeeId, automatic });
    }

    public async Task<AuditPage> ReadAsync(AuditQuery filter, CancellationToken cancellationToken)
    {
        var query = db.AdminAuditEvents.AsNoTracking().AsQueryable();
        if (filter.FromUtc is { } from) query = query.Where(e => e.OccurredAtUtc >= from);
        if (filter.ToUtc is { } to) query = query.Where(e => e.OccurredAtUtc < to);
        if (filter.Action is { } action) query = query.Where(e => e.Action == action);
        if (filter.ActorId is { } actor) query = query.Where(e => e.ActorId == actor);
        if (filter.ActorName is { } actorName)
        {
            var search = actorName.ToLowerInvariant();
            query = query.Where(e => db.Users.Any(user => user.Id == e.ActorId && user.Name.ToLower().Contains(search)));
        }
        var total = await query.CountAsync(cancellationToken);
        var ordered = filter.Descending
            ? query.OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.Id)
            : query.OrderBy(e => e.OccurredAtUtc).ThenBy(e => e.Id);
        var events = await ordered.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(cancellationToken);
        var actorIds = events.Select(e => e.ActorId).Distinct().ToArray();
        var names = await db.Users.AsNoTracking().Where(user => actorIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);
        var userIds = events.Where(e => e.ObjectType == "ApplicationUser").Select(e => e.ObjectId).Distinct().ToArray();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        Guid[] Ids(string type) => events.Where(e => e.ObjectType == type).Select(e => Guid.TryParse(e.ObjectId, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().ToArray();
        var priceIds = Ids("PriceListItem");
        var prices = await db.PriceListItems.AsNoTracking().Where(p => priceIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
        var appointmentIds = Ids("Appointment");
        var appointments = await db.Appointments.AsNoTracking().Where(a => appointmentIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Make + " " + a.Model, cancellationToken);
        var assignmentIds = Ids("EmployeeAssignment");
        var assignments = await db.EmployeeAssignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.NameSnapshot, cancellationToken);
        string? ObjectName(AdminAuditEvent e)
        {
            if (e.ObjectType == "ApplicationUser") return users.GetValueOrDefault(e.ObjectId);
            if (!Guid.TryParse(e.ObjectId, out var id)) return e.ObjectType == "InspectionDate" ? e.ObjectId : null;
            return e.ObjectType switch
            {
                "PriceListItem" => prices.GetValueOrDefault(id),
                "Appointment" => appointments.GetValueOrDefault(id),
                "EmployeeAssignment" => assignments.GetValueOrDefault(id),
                _ => null
            };
        }
        return new AuditPage(total, filter.Page, filter.PageSize, events.Select(e => new AuditEntry(
            e.Id, e.OccurredAtUtc, e.ActorId, e.Action, e.ObjectType, e.ObjectId, AuditDetails.Safe(e.Action, e.Details), names.GetValueOrDefault(e.ActorId), e.ActorRoles, ObjectName(e))).ToArray());
    }

    public void RecordRepairPlanChange(string actorId, Guid appointmentId, bool priceChanged, bool datesChanged)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        if (!priceChanged && !datesChanged) throw new ArgumentException("At least one plan value must change.");
        Add(actorId, "RepairPlanChanged", "Appointment", appointmentId.ToString("D"), new { priceChanged, datesChanged });
    }

    public void RecordPriceItemChange(string actorId, Guid priceItemId, bool created)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(priceItemId, Guid.Empty);
        Add(actorId, created ? "PriceItemCreated" : "PriceItemChanged", "PriceListItem", priceItemId.ToString("D"), new { });
    }

    public void RecordManualContact(string actorId, Guid appointmentId, ManualContactReason reason)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(appointmentId, Guid.Empty);
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        Add(actorId, "ManualContactRecorded", "Appointment", appointmentId.ToString("D"), new { reason = reason.ToString() });
    }

    public void RecordAccountAction(string actorId, string targetId, string action, bool? value)
    {
        if (action is not ("AccountPasswordReset" or "AccountAdminChanged" or "AccountBlockedChanged"))
            throw new ArgumentOutOfRangeException(nameof(action));
        Add(actorId, action, "ApplicationUser", targetId, new { value });
    }

    public void RecordExpenseChange(string actorId, Guid expenseId, decimal? beforeAmount, decimal afterAmount,
        bool beforeHasDescription, bool afterHasDescription, bool descriptionChanged)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(expenseId, Guid.Empty);
        if (afterAmount <= 0 || beforeAmount <= 0) throw new ArgumentOutOfRangeException(nameof(afterAmount));
        // Free text can contain private data; retain safe before/after metadata only.
        Add(actorId, beforeAmount is null ? "ExpenseCreated" : "ExpenseCorrected", "MonthlyExpense", expenseId.ToString("D"),
            new { before = beforeAmount is null ? null : new { amount = beforeAmount, hasDescription = beforeHasDescription },
                after = new { amount = afterAmount, hasDescription = afterHasDescription }, descriptionChanged });
    }

    // Reasons are free text and may contain private data; never copy them into audit details.
    private static object? SafeException(InspectionException? value) => value is null ? null : new
    {
        mode = value.Mode.ToString(),
        intervals = value.Intervals.Select(i => new { i.Start, i.End }).ToArray(),
        slots = value.Slots.Select(s => new { s.Start, mode = s.Mode.ToString() }).ToArray()
    };

    private void Add(string actorId, string action, string objectType, string objectId, object details)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Administrative audit requires the current business transaction.");
        db.AdminAuditEvents.Add(new AdminAuditEvent(actorId, action, objectType, objectId, clock.GetUtcNow(), JsonSerializer.Serialize(details)));
    }
}
