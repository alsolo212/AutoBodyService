using AutoBodyService.Application.Appointments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize(Policy = "Admin")]
[Route("api/admin/dashboard")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminDashboardController(IAdminOverviewQueries overview) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AdminDashboard>> Get(CancellationToken cancellationToken) =>
        Ok(await overview.GetDashboardAsync(cancellationToken));

    /// <summary>Returns current administrative navigation attention counts.</summary>
    [HttpGet("navigation-counts")]
    public async Task<ActionResult<AdminNavigationCounts>> NavigationCounts(CancellationToken cancellationToken) =>
        Ok(await overview.GetNavigationCountsAsync(cancellationToken));

    [HttpGet("items/{category}")]
    public async Task<IActionResult> Items(string category, [FromQuery] int offset = 0, [FromQuery] int limit = 3, CancellationToken cancellationToken = default)
    {
        var list = category switch { "upcoming" => DashboardList.Upcoming, "new" => DashboardList.New, "cancellations" => DashboardList.Cancellations, _ => (DashboardList?)null };
        if (list is null || !ValidPage(offset, limit)) return BadRequest(new ProblemDetails { Status = 400, Title = "Некоректні параметри списку." });
        return Ok(await overview.GetDashboardItemsAsync(list.Value, offset, limit, cancellationToken));
    }

    [HttpGet("contacts")]
    public async Task<IActionResult> ContactTasks([FromQuery] int offset = 0, [FromQuery] int limit = 3, CancellationToken cancellationToken = default)
    {
        if (!ValidPage(offset, limit)) return BadRequest(new ProblemDetails { Status = 400, Title = "Некоректні параметри списку." });
        return Ok(await overview.GetContactTasksAsync(offset, limit, cancellationToken));
    }

    private static bool ValidPage(int offset, int limit) => offset >= 0 && limit is >= 1 and <= 50 && offset <= int.MaxValue - limit - 1;
}
