namespace AutoBodyService.Application.Landing;

public enum LandingSection { Brand, Hero, About, Contacts, Footer }

public abstract record LandingContent;

public sealed record LandingBrandText(string[]? NameWords, string? Tagline);
public sealed record LandingHeroText(string? Eyebrow, string? Title, string? Highlight, string? Description);
public sealed record LandingAdvantageText(string? Title, string? Description);
public sealed record LandingAboutText(string? Eyebrow, string? Title, string? Description, LandingAdvantageText[]? Advantages);
public sealed record LandingFooterText(string? Description);

public sealed record LandingBrand(string[] NameWords, string Tagline, string Style, string Favicon, LandingBrandText? Russian = null) : LandingContent
{
    public const string CustomFavicon = "custom";
}

public sealed record LandingPhotoPosition(int PositionX, int PositionY);

/// <summary>One of the three service advantages on the landing page.</summary>
public sealed record LandingAdvantage(string Title, string Description);

public sealed record LandingHero(string Eyebrow, string Title, string Highlight, string Description, LandingPhotoPosition Photo, LandingHeroText? Russian = null) : LandingContent;
public sealed record LandingAbout(string Eyebrow, string Title, string Description, LandingAdvantage[] Advantages, LandingPhotoPosition Photo, LandingAboutText? Russian = null) : LandingContent;
public sealed record LandingContacts(LandingPhotoPosition Photo) : LandingContent;
public sealed record LandingFooter(string Description, LandingFooterText? Russian = null) : LandingContent;

public sealed record PublishedLandingSection(LandingSection Section, int Version, LandingContent Content, Guid? MediaId);
public sealed record LandingMedia(string ContentType, byte[] Bytes);
public enum LandingSaveStatus { Saved, Conflict, MissingCustomFavicon }
public sealed record LandingSaveResult(LandingSaveStatus Status, PublishedLandingSection? Published = null);

public interface ILandingSettings
{
    Task<PublishedLandingSection[]> GetAsync(CancellationToken cancellationToken);
    Task<PublishedLandingSection> GetBrandAsync(CancellationToken cancellationToken);
    Task<LandingMedia?> GetMediaAsync(Guid id, CancellationToken cancellationToken);
    Task<LandingSaveResult> UpdateAsync(LandingSection section, int version, LandingContent content,
        LandingMedia? upload, bool removeMedia, string actorId, CancellationToken cancellationToken);
}

public interface ILandingImageProcessor
{
    Task<LandingMedia?> ProcessAsync(Stream input, bool favicon, CancellationToken cancellationToken);
}
