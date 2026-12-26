using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Landing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/public/landing")]
public sealed class PublicLandingController(ILandingSettings landing, IInspectionScheduleService schedule) : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<LandingResponse> Get(CancellationToken cancellationToken)
    {
        var published = await landing.GetAsync(cancellationToken);
        var weekly = await schedule.GetAsync(cancellationToken);
        return LandingResponses.All(published, includeVersions: false, PublicWeeklyHours.Intervals(weekly));
    }

    [HttpGet("brand")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<LandingBrandResponse> GetBrand(CancellationToken cancellationToken) =>
        LandingResponses.Brand(await landing.GetBrandAsync(cancellationToken), includeVersion: false);

    [HttpGet("media/{id:guid}")]
    [HttpHead("media/{id:guid}")]
    public async Task<IActionResult> GetMedia(Guid id, CancellationToken cancellationToken)
    {
        var media = await landing.GetMediaAsync(id, cancellationToken);
        if (media is null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(media.Bytes, media.ContentType, lastModified: null, entityTag: new EntityTagHeaderValue($"\"{id:N}\""));
    }
}
