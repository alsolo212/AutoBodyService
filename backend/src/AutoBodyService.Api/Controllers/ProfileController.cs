using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using AutoBodyService.Application.Profiles;
using AutoBodyService.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/profile")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProfileController(IProfileService profiles, UserManager<ApplicationUser> users) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var id = users.GetUserId(User);
        if (id is null) return Unauthorized();
        var profile = await profiles.GetAsync(id);
        return profile is null ? Unauthorized() : Ok(new ProfileResponse(profile.Name, profile.Phone, profile.Language));
    }

    /// <summary>Changes the signed-in account's interface language.</summary>
    [HttpPut("language")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateLanguage(UpdateProfileLanguageRequest request)
    {
        if (request.Language is not ("uk" or "ru"))
            return Problem(statusCode: 400, title: "Виберіть українську або російську мову.");
        var id = users.GetUserId(User);
        if (id is null) return Unauthorized();
        return await profiles.UpdateLanguageAsync(id, request.Language) switch
        {
            ProfileUpdateResult.Success => NoContent(),
            ProfileUpdateResult.NotFound => Unauthorized(),
            _ => Problem(statusCode: 409, title: "Дані профілю змінилися. Спробуйте ще раз.")
        };
    }

    [HttpPatch]
    public async Task<IActionResult> Update(UpdateProfileRequest request)
    {
        var name = request.Name.Trim();
        if (name.Length == 0) return BadRequest(new ProblemDetails { Status = 400, Title = "Invalid profile." });
        var id = users.GetUserId(User);
        if (id is null) return Unauthorized();
        return await profiles.UpdateNameAsync(id, name) switch
        {
            ProfileUpdateResult.Success => NoContent(),
            ProfileUpdateResult.NotFound => Unauthorized(),
            _ => Conflict(new ProblemDetails { Status = 409, Title = "Profile has changed. Please try again." })
        };
    }
}

/// <summary>Non-secret details of the current user's profile.</summary>
public sealed record ProfileResponse(string Name, string Phone, string Language);

/// <summary>The preferred interface language for the current account.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateProfileLanguageRequest
{
    [Required, StringLength(2)] public required string Language { get; init; }
}

/// <summary>The new name for the current user's profile.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateProfileRequest
{
    [Required, StringLength(200)] public required string Name { get; init; }
}
