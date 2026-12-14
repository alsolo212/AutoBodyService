using System.Security.Claims;
using AutoBodyService.Application.Notifications;
using AutoBodyService.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize(Policy = "User")]
[Route("api/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NotificationsController(INotificationHistory notifications) : ControllerBase
{
    /// <summary>Returns a bounded page of the current account's notifications and total and unread counts in response headers.</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] bool? unread, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken cancellationToken = default)
    {
        if (page is < 1 or > 1_000_000 || pageSize is < 1 or > 100) return BadRequest(new ProblemDetails { Title = "Invalid pagination parameters.", Status = 400 });
        var recipient = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (recipient is null) return Unauthorized();
        var total = await notifications.CountAsync(recipient, unread, cancellationToken);
        var unreadCount = unread == true ? total : await notifications.CountAsync(recipient, true, cancellationToken);
        Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers["X-Unread-Count"] = unreadCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Ok(await notifications.GetAsync(recipient, unread, cancellationToken, page, pageSize));
    }

    /// <summary>Marks an accessible notification as read; repeating the operation is harmless.</summary>
    [HttpPatch("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken cancellationToken)
    {
        var recipient = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (recipient is null) return Unauthorized();
        return await notifications.MarkReadAsync(recipient, id, cancellationToken) ? NoContent() : NotFound();
    }

    /// <summary>Marks all notifications belonging to the current account as read.</summary>
    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken cancellationToken)
    {
        var recipient = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (recipient is null) return Unauthorized();
        await notifications.MarkAllReadAsync(recipient, cancellationToken);
        return NoContent();
    }
}
