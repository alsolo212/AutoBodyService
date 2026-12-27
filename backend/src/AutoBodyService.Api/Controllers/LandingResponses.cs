using System.Text.Json.Serialization;
using AutoBodyService.Application.Landing;

namespace AutoBodyService.Api.Controllers;

/// <summary>Published brand text, color scheme and browser icon.</summary>
public sealed record LandingBrandResponse(string[] NameWords, string Tagline, string Style, string Favicon, string? FaviconUrl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LandingBrandText? Russian = null);

/// <summary>Published photo and the position of its focal point in percent.</summary>
public sealed record LandingPhotoResponse(string? Url, int PositionX, int PositionY);

/// <summary>Published introductory section.</summary>
public sealed record LandingHeroResponse(string Eyebrow, string Title, string Highlight, string Description, LandingPhotoResponse Photo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LandingHeroText? Russian = null);

/// <summary>Published service description and advantages.</summary>
public sealed record LandingAboutResponse(string Eyebrow, string Title, string Description, LandingAdvantage[] Advantages, LandingPhotoResponse Photo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LandingAboutText? Russian = null);

/// <summary>Published photo for the contacts section.</summary>
public sealed record LandingContactsResponse(LandingPhotoResponse Photo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version);

/// <summary>Published service description for the footer.</summary>
public sealed record LandingFooterResponse(string Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LandingFooterText? Russian = null);

/// <summary>One interval in the ordinary weekly schedule, in Kyiv local time.</summary>
public sealed record LandingWeeklyIntervalResponse(int DayOfWeek, string Start, string End);

/// <summary>Published settings for the landing page, with versions for staff or weekly hours for visitors.</summary>
public sealed record LandingResponse(LandingBrandResponse Brand, LandingHeroResponse Hero, LandingAboutResponse About,
    LandingContactsResponse Contacts, LandingFooterResponse Footer,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LandingWeeklyIntervalResponse[]? WeeklyHours);

internal static class LandingResponses
{
    public static LandingResponse All(PublishedLandingSection[] sections, bool includeVersions, LandingWeeklyIntervalResponse[]? weeklyHours = null)
    {
        var bySection = sections.ToDictionary(section => section.Section);
        return new(
            Brand(bySection[LandingSection.Brand], includeVersions),
            Hero(bySection[LandingSection.Hero], includeVersions),
            About(bySection[LandingSection.About], includeVersions),
            Contacts(bySection[LandingSection.Contacts], includeVersions),
            Footer(bySection[LandingSection.Footer], includeVersions),
            weeklyHours);
    }

    public static LandingBrandResponse Brand(PublishedLandingSection section, bool includeVersion)
    {
        var brand = (LandingBrand)section.Content;
        return new(brand.NameWords, brand.Tagline, brand.Style, brand.Favicon, MediaUrl(section.MediaId),
            includeVersion ? section.Version : null, brand.Russian);
    }

    public static LandingHeroResponse Hero(PublishedLandingSection section, bool includeVersion)
    {
        var hero = (LandingHero)section.Content;
        return new(hero.Eyebrow, hero.Title, hero.Highlight, hero.Description, Photo(hero.Photo, section.MediaId),
            includeVersion ? section.Version : null, hero.Russian);
    }

    public static LandingAboutResponse About(PublishedLandingSection section, bool includeVersion)
    {
        var about = (LandingAbout)section.Content;
        return new(about.Eyebrow, about.Title, about.Description, about.Advantages, Photo(about.Photo, section.MediaId),
            includeVersion ? section.Version : null, about.Russian);
    }

    public static LandingContactsResponse Contacts(PublishedLandingSection section, bool includeVersion)
    {
        var contacts = (LandingContacts)section.Content;
        return new(Photo(contacts.Photo, section.MediaId), includeVersion ? section.Version : null);
    }

    public static LandingFooterResponse Footer(PublishedLandingSection section, bool includeVersion) =>
        new(((LandingFooter)section.Content).Description, includeVersion ? section.Version : null, ((LandingFooter)section.Content).Russian);

    private static LandingPhotoResponse Photo(LandingPhotoPosition position, Guid? mediaId) =>
        new(MediaUrl(mediaId), position.PositionX, position.PositionY);

    private static string? MediaUrl(Guid? id) => id is null ? null : $"/api/public/landing/media/{id:D}";
}
