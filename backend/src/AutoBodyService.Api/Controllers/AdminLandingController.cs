using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoBodyService.Application.Landing;
using AutoBodyService.Infrastructure.Landing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AutoBodyService.Api.Controllers;

[ApiController]
[Authorize(Policy = "Admin")]
[Route("api/admin/landing")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(LandingImageProcessor.MaxPhotoBytes + 32768)]
[RequestFormLimits(MultipartBodyLengthLimit = LandingImageProcessor.MaxPhotoBytes + 32768, ValueLengthLimit = 16384, ValueCountLimit = 8)]
public sealed class AdminLandingController(ILandingSettings landing, ILandingImageProcessor images) : ControllerBase
{
    private static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    [HttpGet]
    public async Task<LandingResponse> Get(CancellationToken cancellationToken) =>
        LandingResponses.All(await landing.GetAsync(cancellationToken), includeVersions: true);

    [HttpPut("brand")]
    [Consumes("multipart/form-data")]
    public Task<ActionResult<LandingBrandResponse>> UpdateBrand([FromForm] LandingSectionForm form, CancellationToken cancellationToken) =>
        Save<LandingBrandUpdate, LandingBrandResponse>(LandingSection.Brand, form, LandingResponses.Brand, cancellationToken);

    [HttpPut("hero")]
    [Consumes("multipart/form-data")]
    public Task<ActionResult<LandingHeroResponse>> UpdateHero([FromForm] LandingSectionForm form, CancellationToken cancellationToken) =>
        Save<LandingHeroUpdate, LandingHeroResponse>(LandingSection.Hero, form, LandingResponses.Hero, cancellationToken);

    [HttpPut("about")]
    [Consumes("multipart/form-data")]
    public Task<ActionResult<LandingAboutResponse>> UpdateAbout([FromForm] LandingSectionForm form, CancellationToken cancellationToken) =>
        Save<LandingAboutUpdate, LandingAboutResponse>(LandingSection.About, form, LandingResponses.About, cancellationToken);

    [HttpPut("contacts")]
    [Consumes("multipart/form-data")]
    public Task<ActionResult<LandingContactsResponse>> UpdateContacts([FromForm] LandingSectionForm form, CancellationToken cancellationToken) =>
        Save<LandingContactsUpdate, LandingContactsResponse>(LandingSection.Contacts, form, LandingResponses.Contacts, cancellationToken);

    [HttpPut("footer")]
    [Consumes("multipart/form-data")]
    public Task<ActionResult<LandingFooterResponse>> UpdateFooter([FromForm] LandingSectionForm form, CancellationToken cancellationToken) =>
        Save<LandingFooterUpdate, LandingFooterResponse>(LandingSection.Footer, form, LandingResponses.Footer, cancellationToken);

    private async Task<ActionResult<TResponse>> Save<TRequest, TResponse>(LandingSection section, LandingSectionForm form,
        Func<PublishedLandingSection, bool, TResponse> response, CancellationToken cancellationToken)
        where TRequest : LandingUpdateRequest
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actorId is null) return Unauthorized();
        if (Request.Form.Files.Count != (form.File is null ? 0 : 1) || Request.Form["settings"].Count != 1 || form.Settings is null)
            return Invalid("Передайте налаштування одного розділу та щонайбільше один файл.");

        TRequest? request;
        try { request = JsonSerializer.Deserialize<TRequest>(form.Settings, SettingsJson); }
        catch (JsonException) { return Invalid("Перевірте формат налаштувань розділу."); }
        if (request is null || request.Version < 1 || request.Validate() is not { } content)
            return Invalid("Перевірте обов’язкові поля, довжину тексту та положення фото.");

        if (form.RemoveMedia && (form.File is not null || section is LandingSection.Brand or LandingSection.Footer) ||
            form.File is not null && (section == LandingSection.Footer ||
                content is LandingBrand { Favicon: not LandingBrand.CustomFavicon }))
            return Invalid("У цьому розділі не можна виконати вибрану дію із зображенням.");

        LandingMedia? media = null;
        if (form.File is not null)
        {
            await using var input = form.File.OpenReadStream();
            var favicon = section == LandingSection.Brand;
            media = await images.ProcessAsync(input, favicon, cancellationToken);
            if (media is null)
                return Invalid(favicon
                    ? "Виберіть справний значок PNG до 512 КіБ і 512 × 512 пікселів."
                    : "Виберіть справне зображення JPEG, PNG або WebP до 5 МіБ, 4096 пікселів з кожного боку та 12 мегапікселів.");
        }

        var result = await landing.UpdateAsync(section, request.Version, content, media, form.RemoveMedia, actorId, cancellationToken);
        return result.Status switch
        {
            LandingSaveStatus.Saved => Ok(response(result.Published!, true)),
            LandingSaveStatus.Conflict => Problem(statusCode: StatusCodes.Status409Conflict, title: "Розділ було оновлено.",
                detail: "Завантажте актуальні налаштування розділу перед повторним збереженням."),
            LandingSaveStatus.MissingCustomFavicon => Invalid("Завантажте власний значок PNG або виберіть готовий."),
            _ => throw new InvalidOperationException("Unexpected landing update result.")
        };
    }

    private ObjectResult Invalid(string detail) => Problem(statusCode: StatusCodes.Status400BadRequest,
        title: "Налаштування розділу не збережено.", detail: detail);
}
