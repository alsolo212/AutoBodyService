using AutoBodyService.Api.Validation;
using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize(Policy = "Admin")]
[Route("api/admin/appointments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminAppointmentsController(IAdminAppointmentCommands commands, IAdminOverviewQueries overview, IManualContactService contacts, ICreateAppointmentService creation) : ControllerBase
{
    /// <summary>Create an inspection for a customer without an account.</summary>
    [HttpPost("guest")]
    public async Task<IActionResult> CreateGuest(CreateGuestAppointmentRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        var result = await creation.CreateAsync(new(actor, request.InspectionStartUtc!.Value, request.Vin, request.Make,
            request.Model, request.ProblemDescription, request.CustomerName, request.CustomerPhone, request.RegistrationNumber), cancellationToken);
        return result.Status switch
        {
            CreateAppointmentStatus.Created => Created($"/api/appointments/{result.Id}", new AppointmentCreatedResponse(result.Id!.Value, result.InspectionStartUtc!.Value, "AwaitingInspection")),
            CreateAppointmentStatus.Invalid => BadRequest(new ProblemDetails { Status = 400, Title = "Перевірте дані запису." }),
            CreateAppointmentStatus.Unauthorized => Forbid(),
            _ => Conflict(new ProblemDetails { Status = 409, Title = "Обраний час недоступний. Оберіть інший слот." })
        };
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AppointmentStatus? status, [FromQuery] string? search,
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? sort,
        [FromQuery] string? direction, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] bool includePaused = false, [FromQuery] bool onlyUninspected = false, CancellationToken cancellationToken = default)
    {
        sort = (sort ?? "inspection").ToLowerInvariant();
        direction = (direction ?? "asc").ToLowerInvariant();
        if ((status.HasValue && !Enum.IsDefined(status.Value)) || (includePaused && status != AppointmentStatus.InProgress) || (onlyUninspected && status != AppointmentStatus.AwaitingInspection) || search?.Length > 100 ||
            sort is not ("inspection" or "created" or "customer" or "lateststatus") || direction is not ("asc" or "desc") ||
            (sort == "lateststatus" && (status is not (AppointmentStatus.Completed or AppointmentStatus.Cancelled) || direction != "desc")) ||
            page is < 1 or > 1000000 || pageSize is < 1 or > 100 ||
            (from.HasValue && from.Value.Year is < 2 or > 9998) || (to.HasValue && to.Value.Year is < 2 or > 9998) ||
            (from.HasValue && to.HasValue && from.Value > to.Value))
            return BadRequest(new ProblemDetails { Status = 400, Title = "Некоректні параметри пошуку." });
        return Ok(await overview.GetAppointmentsAsync(new(status, search, from, to, sort, direction == "desc", page, pageSize, includePaused, onlyUninspected), cancellationToken));
    }

    [HttpPost("{id:guid}/manual-contact")]
    public async Task<IActionResult> RecordManualContact(Guid id, ManualContactRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        var result = await contacts.RecordAsync(id, request.Reason!.Value, actor, request.Version!.Value, request.CustomerPhone, request.CustomerName, cancellationToken);
        return result switch
        {
            ManualContactResult.Recorded => NoContent(),
            ManualContactResult.NotFound => NotFound(new ProblemDetails { Status = 404, Title = "Замовлення не знайдено." }),
            ManualContactResult.Conflict => Conflict(new ProblemDetails { Status = 409, Title = "Замовлення завершено або скасовано." }),
            _ => BadRequest(new ProblemDetails { Status = 400, Title = "Некоректний привід зв'язку." })
        };
    }

    [HttpPut("{id:guid}/repair-plan")]
    public async Task<IActionResult> PutPlan(Guid id, RepairPlanRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        if (!ExactDecimal.TryNonnegative(request.Price, out var price))
            return BadRequest(new ProblemDetails { Status = 400, Title = "Вкажіть точну невід’ємну вартість ремонту." });
        var command = new RepairPlanCommand(price, request.PlannedStartUtc!.Value, request.EstimatedFinishUtc!.Value, request.InspectionPerformed == true, request.CustomerAgreed == true, request.PriceReason, request.CalendarDatesOnly == true);
        return Result(await commands.PutPlanAsync(id, request.Version!.Value, actor, command, cancellationToken));
    }

    /// <summary>Move an unperformed inspection to an available slot.</summary>
    [HttpPost("{id:guid}/reschedule-inspection")]
    public async Task<IActionResult> RescheduleInspection(Guid id, RescheduleInspectionRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.RescheduleInspectionAsync(id, request.Version!.Value, actor, request.InspectionStartUtc!.Value, cancellationToken));
    }

    /// <summary>Record a completed inspection while the customer considers the repair.</summary>
    [HttpPost("{id:guid}/inspection-performed")]
    public async Task<IActionResult> RecordInspection(Guid id, InspectionPerformedRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.RecordInspectionAsync(id, request.Version!.Value, actor, request.Date, cancellationToken));
    }

    /// <summary>Correct an inspection fact recorded in error.</summary>
    [HttpPost("{id:guid}/inspection-performed/clear")]
    public async Task<IActionResult> ClearInspection(Guid id, InspectionClearRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.ClearInspectionAsync(id, request.Version!.Value, actor, cancellationToken));
    }

    /// <summary>Agree a repair plan and schedule the order in one transaction.</summary>
    [HttpPost("{id:guid}/schedule")]
    public async Task<IActionResult> Schedule(Guid id, ScheduleRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        if (!ExactDecimal.TryNonnegative(request.Price, out var price)) return BadRequest();
        return Result(await commands.ScheduleAsync(id, request.Version!.Value, actor,
            new(request.Start!.Value, request.DurationDays!.Value, price, request.InspectionPerformed == true, request.PriceReason, request.RegistrationNumber, request.InspectionPerformedOn), cancellationToken));
    }

    [HttpPost("{id:guid}/transition")]
    public async Task<IActionResult> Transition(Guid id, TransitionRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        var command = new TransitionCommand(request.Target!.Value, request.InspectionPerformed == true, request.PaymentReceived == true, request.VehicleHandedOver == true, request.RegistrationNumber);
        return Result(await commands.TransitionAsync(id, request.Version!.Value, actor, command, cancellationToken));
    }

    /// <summary>Correct the vehicle registration number using the current order version.</summary>
    [HttpPut("{id:guid}/registration-number")]
    public async Task<IActionResult> SetRegistrationNumber(Guid id, RegistrationNumberRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.SetRegistrationNumberAsync(id, request.Version!.Value, actor, request.RegistrationNumber, cancellationToken));
    }

    /// <summary>Correct order and guest contact details using the current version.</summary>
    [HttpPut("{id:guid}/details")]
    public async Task<IActionResult> CorrectDetails(Guid id, CorrectAppointmentDetailsRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.CorrectDetailsAsync(id, request.Version!.Value, actor,
            new(request.Make, request.Model, request.Vin, request.RegistrationNumber, request.ProblemDescription, request.CustomerName, request.CustomerPhone), cancellationToken));
    }

    /// <summary>Pause a repair and record its expected return and workspace state.</summary>
    [HttpPost("{id:guid}/pause")]
    public async Task<IActionResult> Pause(Guid id, PauseRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.PauseAsync(id, request.Version!.Value, actor,
            new(request.Reason, request.DurationDays ?? 0, request.WorkplaceReleased!.Value, request.RemainingWorkDays, request.ExpectedReturn, request.Start), cancellationToken));
    }

    /// <summary>Cancel a pause before it starts.</summary>
    [HttpPost("{id:guid}/pause/scheduled/cancel")]
    public async Task<IActionResult> CancelScheduledPause(Guid id, InspectionClearRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.CancelScheduledPauseAsync(id, request.Version!.Value, actor, cancellationToken));
    }

    /// <summary>Confirm that the paused vehicle has been removed from the workplace.</summary>
    [HttpPost("{id:guid}/pause/release-workplace")]
    public async Task<IActionResult> ReleasePauseWorkplace(Guid id, InspectionClearRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.ReleasePauseWorkplaceAsync(id, request.Version!.Value, actor, cancellationToken));
    }

    /// <summary>Resume a paused repair after checking actual occupancy.</summary>
    [HttpPost("{id:guid}/resume")]
    public async Task<IActionResult> Resume(Guid id, ResumeRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.ResumeWithForecastAsync(id, request.Version!.Value, actor, request.ForecastFinish, cancellationToken));
    }

    /// <summary>Change the expected return date of the active pause.</summary>
    [HttpPut("{id:guid}/pause/expected-return")]
    public async Task<IActionResult> ChangePauseReturn(Guid id, ChangePauseReturnRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.ChangePauseReturnAsync(id, request.Version!.Value, actor, request.ExpectedReturn!.Value, cancellationToken));
    }

    /// <summary>Terminate a partially performed repair after removal and agreement on its price.</summary>
    [HttpPost("{id:guid}/terminate")]
    public async Task<IActionResult> Terminate(Guid id, TerminateRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        if (!ExactDecimal.TryNonnegative(request.Price, out var price) || price <= 0 || request.WorkplaceReleased != true) return BadRequest();
        return Result(await commands.TerminateAsync(id, request.Version!.Value, actor, price, request.Reason, true, cancellationToken));
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, AdminCancelRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        return Result(await commands.CancelAsync(id, request.Version!.Value, actor, request.Confirmed == true, request.Reason, cancellationToken, request.WorkplaceReleased == true));
    }

    [HttpPost("{id:guid}/correct-status")]
    public async Task<IActionResult> CorrectStatus(Guid id, StatusCorrectionRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null) return Unauthorized();
        var result = await commands.CorrectStatusAsync(id, request.Version!.Value, actor, request.Target!.Value,
            request.Reason, request.Confirmed == true, request.InspectionStartUtc, cancellationToken);
        return result == AdminAppointmentResult.Conflict
            ? Conflict(new ProblemDetails { Status = 409, Title = "Замовлення, час огляду або план ремонту змінилися чи недоступні. Перевірте актуальний стан, терміни та завантаження." })
            : Result(result);
    }

    private IActionResult Result(AdminAppointmentResult result) => result switch
    {
        AdminAppointmentResult.Success => NoContent(),
        AdminAppointmentResult.NotFound => NotFound(new ProblemDetails { Status = 404, Title = "Замовлення не знайдено." }),
        AdminAppointmentResult.Invalid => BadRequest(new ProblemDetails { Status = 400, Title = "Перевірте дані замовлення." }),
        _ => Conflict(new ProblemDetails { Status = 409, Title = "Замовлення змінилося або дія недоступна." })
    };
}

/// <summary>Customer contact and inspection details supplied by an administrator.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateGuestAppointmentRequest
{
    [Required, StringLength(200)] public required string CustomerName { get; init; }
    [Required, StringLength(32)] public required string CustomerPhone { get; init; }
    [Required] public required DateTimeOffset? InspectionStartUtc { get; init; }
    public string? RegistrationNumber { get; init; }
    [StringLength(19)] public string? Vin { get; init; }
    [Required, StringLength(200)] public required string Make { get; init; }
    [Required, StringLength(200)] public required string Model { get; init; }
    [Required, StringLength(5000)] public required string ProblemDescription { get; init; }
}

/// <summary>Records a manual interaction without claiming message delivery.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManualContactRequest
{
    [Required] public required ManualContactReason? Reason { get; init; }
    [Required] public required uint? Version { get; init; }
    [Required, StringLength(32)] public required string CustomerPhone { get; init; }
    [Required, StringLength(200)] public required string CustomerName { get; init; }
}

/// <summary>Agreed repair terms and the version returned by the existing administrative details endpoint.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairPlanRequest
{
    [Required] public required uint? Version { get; init; }
    public JsonElement Price { get; init; }
    [Required] public required DateTimeOffset? PlannedStartUtc { get; init; }
    [Required] public required DateTimeOffset? EstimatedFinishUtc { get; init; }
    public bool? InspectionPerformed { get; init; }
    public bool? CustomerAgreed { get; init; }
    [StringLength(1000)] public string? PriceReason { get; init; }
    public bool? CalendarDatesOnly { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StatusCorrectionRequest([Required] uint? Version, [Required] AppointmentStatus? Target,
    [Required, StringLength(500)] string Reason, [Required] bool? Confirmed, DateTimeOffset? InspectionStartUtc);

/// <summary>Current order version and proposed inspection time in UTC.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RescheduleInspectionRequest([Required] uint? Version, [Required] DateTimeOffset? InspectionStartUtc);

/// <summary>Calendar dates and agreed price for the initial repair plan.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InspectionPerformedRequest([Required] uint? Version, DateOnly? Date);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InspectionClearRequest([Required] uint? Version);

/// <summary>Calendar dates and agreed price for the initial repair plan.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScheduleRepairRequest
{
    [Required] public required uint? Version { get; init; }
    [Required] public required DateOnly? Start { get; init; }
    [Required] public required int? DurationDays { get; init; }
    public JsonElement Price { get; init; }
    public bool? InspectionPerformed { get; init; }
    public DateOnly? InspectionPerformedOn { get; init; }
    [StringLength(1000)] public string? PriceReason { get; init; }
    [StringLength(32)] public string? RegistrationNumber { get; init; }
}

/// <summary>One forward transition, with explicit facts where required.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransitionRequest
{
    [Required] public required uint? Version { get; init; }
    [Required] public required AppointmentStatus? Target { get; init; }
    public bool? InspectionPerformed { get; init; }
    public bool? PaymentReceived { get; init; }
    public bool? VehicleHandedOver { get; init; }
    [StringLength(32)] public string? RegistrationNumber { get; init; }
}

/// <summary>The corrected registration number, or null to clear it.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RegistrationNumberRequest
{
    [Required] public required uint? Version { get; init; }
    [JsonRequired, StringLength(32)] public required string? RegistrationNumber { get; init; }
}

/// <summary>Correctable appointment fields and guest-only contact details.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CorrectAppointmentDetailsRequest
{
    [Required] public required uint? Version { get; init; }
    [Required, StringLength(200)] public required string Make { get; init; }
    [Required, StringLength(200)] public required string Model { get; init; }
    [JsonRequired, StringLength(17)] public required string? Vin { get; init; }
    [JsonRequired, StringLength(32)] public required string? RegistrationNumber { get; init; }
    [Required, StringLength(5000)] public required string ProblemDescription { get; init; }
    [StringLength(200)] public string? CustomerName { get; init; }
    [StringLength(32)] public string? CustomerPhone { get; init; }
}

/// <summary>Required facts about a temporary interruption.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PauseRepairRequest
{
    [Required] public required uint? Version { get; init; }
    [Required, StringLength(500)] public required string Reason { get; init; }
    public int? DurationDays { get; init; }
    [Required] public DateOnly? ExpectedReturn { get; init; }
    public DateOnly? Start { get; init; }
    [Required] public required bool? WorkplaceReleased { get; init; }
    public int? RemainingWorkDays { get; init; }
}

/// <summary>Version of the paused order to resume.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResumeRepairRequest([Required] uint? Version, DateOnly? ForecastFinish = null);

/// <summary>Updated expected return date of an existing pause.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangePauseReturnRequest([Required] uint? Version, [Required] DateOnly? ExpectedReturn);

/// <summary>An explicit administrative cancellation and its reason.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AdminCancelRequest
{
    public bool? WorkplaceReleased { get; init; }
    [Required] public required uint? Version { get; init; }
    [Required] public required bool? Confirmed { get; init; }
    [Required, StringLength(500)] public required string Reason { get; init; }
}

/// <summary>Agreement for partially performed work; the reason is internal.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TerminateRepairRequest
{
    [Required] public required uint? Version { get; init; }
    public JsonElement Price { get; init; }
    [Required, StringLength(500)] public required string Reason { get; init; }
    [Required] public required bool? WorkplaceReleased { get; init; }
}
