using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using AutoBodyService.Application.Appointments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize(Policy = "Admin")]
[Route("api/admin/repair-planning")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RepairPlanningController(IRepairPlanning planning, IAdminAppointmentCommands commands) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Overview(CancellationToken cancellationToken) => Ok(await planning.OverviewAsync(cancellationToken));

    /// <summary>Set the workshop-wide reserve before a paused vehicle returns.</summary>
    [HttpPut("pause-buffer")]
    public async Task<IActionResult> SetPauseBuffer(SetPauseBufferRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        return await planning.SetPauseBufferAsync(request.Days!.Value, actor, cancellationToken) ? NoContent() : BadRequest();
    }

    [HttpGet("pause/{pauseId:guid}/offer")]
    public async Task<IActionResult> PauseOffer(Guid pauseId, CancellationToken cancellationToken)
    {
        var offer = await planning.PauseOfferAsync(pauseId, cancellationToken);
        return offer is null ? NotFound() : Ok(offer);
    }

    [HttpPost("pause/{pauseId:guid}/decline")]
    public async Task<IActionResult> Decline(Guid pauseId, DeclineOfferRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        return Result(await planning.DeclinePauseOfferAsync(pauseId, request.CandidateId!.Value, actor, cancellationToken));
    }

    /// <summary>Keep the agreed plan and hide the currently displayed offer.</summary>
    [HttpPost("{id:guid}/dismiss")]
    public async Task<IActionResult> Dismiss(Guid id, DismissOfferRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        if (request.PauseId is not null && (request.PauseBufferDays is null || request.PauseReturn is null) ||
            request.PauseId is null && (request.PauseBufferDays is not null || request.PauseReturn is not null)) return BadRequest();
        return Result(await planning.DismissOfferAsync(id, request.Version!.Value, request.PauseId, request.Start!.Value,
            request.PauseReturn, request.PauseBufferDays, actor, cancellationToken));
    }

    [HttpPost("{id:guid}/accept-earlier")]
    public async Task<IActionResult> AcceptEarlier(Guid id, AcceptEarlierRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        if (request.CustomerAgreed != true || (request.PauseId is not null && (request.PauseBufferDays is null || request.PauseReturn is null))) return BadRequest();
        return Result(await commands.AcceptEarlierAsync(id, request.Version!.Value, actor, request.PauseId, request.Start!.Value, request.PauseBufferDays, request.PauseReturn, cancellationToken));
    }

    /// <summary>Preview a full repair period for an order with an open date conflict.</summary>
    [HttpGet("{id:guid}/reschedule-preview")]
    public async Task<IActionResult> ReschedulePreview(Guid id, [FromQuery] DateOnly? start, CancellationToken cancellationToken)
    {
        var result = await planning.PreviewRescheduleAsync(id, start, cancellationToken);
        return result is null ? Conflict(new ProblemDetails { Title = "Конфлікт уже усунуто або дані змінилися.", Status = 409 }) : Ok(result);
    }

    /// <summary>Save a new agreed start after checking the complete period again.</summary>
    [HttpPost("{id:guid}/reschedule")]
    public async Task<IActionResult> Reschedule(Guid id, RescheduleRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        if (request.CustomerAgreed != true) return BadRequest();
        return Result(await commands.RescheduleRepairAsync(id, request.Version!.Value, actor, request.Start!.Value, true, cancellationToken));
    }

    [HttpGet("{id:guid}/delay-preview")]
    public async Task<IActionResult> DelayPreview(Guid id, [FromQuery] DateOnly? finish, CancellationToken cancellationToken)
    {
        if (finish is null) return BadRequest();
        var result = await planning.PreviewDelayAsync(id, finish.Value, cancellationToken);
        return result is null ? BadRequest() : Ok(result);
    }

    [HttpPost("{id:guid}/delay")]
    public async Task<IActionResult> Delay(Guid id, DelayRepairRequest request, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier); if (actor is null) return Unauthorized();
        if (request.Confirmed != true) return BadRequest();
        return Result(await commands.DelayAsync(id, request.Version!.Value, actor, request.Finish!.Value, request.ConfirmationToken, cancellationToken));
    }

    private IActionResult Result(AdminAppointmentResult result) => result switch
    {
        AdminAppointmentResult.Success => NoContent(),
        AdminAppointmentResult.NotFound => NotFound(),
        AdminAppointmentResult.Invalid => BadRequest(new ProblemDetails { Title = "Перевірте дані.", Status = 400 }),
        _ => Conflict(new ProblemDetails { Title = "Плани змінилися. Оновіть дані та перевірте знову.", Status = 409 })
    };
}

/// <summary>The candidate whose customer declined the current offer.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeclineOfferRequest([Required] Guid? CandidateId);
/// <summary>Identifies the offer whose agreed plan should remain unchanged.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DismissOfferRequest([Required] uint? Version, Guid? PauseId, [Required] DateOnly? Start, [Range(1, 15)] int? PauseBufferDays, DateOnly? PauseReturn);
/// <summary>Explicit agreement to move a candidate earlier.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AcceptEarlierRequest([Required] uint? Version, Guid? PauseId, [Required] bool? CustomerAgreed, [Required] DateOnly? Start, [Range(1, 15)] int? PauseBufferDays, DateOnly? PauseReturn);
/// <summary>The shared pause reserve, in calendar days.</summary>
public sealed record SetPauseBufferRequest([Required, Range(1, 15)] int? Days);
/// <summary>A customer-approved date for an order with an open repair conflict.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RescheduleRepairRequest([Required] uint? Version, [Required] DateOnly? Start, [Required] bool? CustomerAgreed);
/// <summary>Confirmed delay against the reviewed planning snapshot.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DelayRepairRequest([Required] uint? Version, [Required] DateOnly? Finish,
    [Required, StringLength(64, MinimumLength = 64)] string ConfirmationToken, [Required] bool? Confirmed);
