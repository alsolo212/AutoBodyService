using AutoBodyService.Application.Landing;

namespace AutoBodyService.Api.Controllers;

/// <summary>Multipart form with the edited section as JSON and an optional image change.</summary>
public sealed record LandingSectionForm(string? Settings, IFormFile? File, bool RemoveMedia);

internal abstract record LandingUpdateRequest(int Version)
{
    public abstract LandingContent? Validate();

    protected static string? Clean(string? value, int limit, bool optional = false, bool multiline = false)
    {
        if (value?.Length > limit || value is not null && value.Any(c => char.IsControl(c) && !(multiline && c is '\n' or '\r')))
            return null;
        if (multiline) value = value?.ReplaceLineEndings("\n");
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? optional ? "" : null : trimmed;
    }
}

internal sealed record LandingBrandUpdate(int Version, string?[]? NameWords, string? Tagline, string? Style, string? Favicon)
    : LandingUpdateRequest(Version)
{
    public override LandingContent? Validate()
    {
        if (NameWords is not { Length: >= 1 and <= 10 } ||
            Style is not ("dark" or "green" or "darkGreen" or "greenDark") ||
            Favicon is not ("car" or "wheel" or "abstract" or LandingBrand.CustomFavicon) ||
            Clean(Tagline, 100, optional: true) is not string tagline)
            return null;

        var words = new List<string>();
        foreach (var nameWord in NameWords)
        {
            if (Clean(nameWord, 40) is not string word || word.Any(char.IsWhiteSpace)) return null;
            words.Add(word);
        }
        return words.Sum(word => word.Length) <= 100 ? new LandingBrand([.. words], tagline, Style, Favicon) : null;
    }
}

internal sealed record LandingPhotoUpdate(int? PositionX, int? PositionY)
{
    public LandingPhotoPosition? Validate() => PositionX is >= 0 and <= 100 && PositionY is >= 0 and <= 100
        ? new(PositionX.Value, PositionY.Value) : null;
}

internal sealed record LandingHeroUpdate(int Version, string? Eyebrow, string? Title, string? Highlight, string? Description,
    LandingPhotoUpdate? Photo) : LandingUpdateRequest(Version)
{
    public override LandingContent? Validate() => Clean(Eyebrow, 100) is string eyebrow && Clean(Title, 180) is string title &&
        Clean(Highlight, 100, optional: true) is string highlight && Clean(Description, 800, multiline: true) is string description &&
        Photo?.Validate() is { } position ? new LandingHero(eyebrow, title, highlight, description, position) : null;
}

internal sealed record LandingAdvantageUpdate(string? Title, string? Description);

internal sealed record LandingAboutUpdate(int Version, string? Eyebrow, string? Title, string? Description,
    LandingAdvantageUpdate?[]? Advantages, LandingPhotoUpdate? Photo) : LandingUpdateRequest(Version)
{
    public override LandingContent? Validate()
    {
        if (Clean(Eyebrow, 100) is not string eyebrow || Clean(Title, 180) is not string title ||
            Clean(Description, 800, multiline: true) is not string description ||
            Advantages is not { Length: 3 } || Photo?.Validate() is not { } position)
            return null;

        var advantages = new List<LandingAdvantage>(3);
        foreach (var item in Advantages)
        {
            if (Clean(item?.Title, 100) is not string name || Clean(item?.Description, 280, multiline: true) is not string text)
                return null;
            advantages.Add(new(name, text));
        }
        return new LandingAbout(eyebrow, title, description, [.. advantages], position);
    }
}

internal sealed record LandingContactsUpdate(int Version, LandingPhotoUpdate? Photo) : LandingUpdateRequest(Version)
{
    public override LandingContent? Validate() => Photo?.Validate() is { } position ? new LandingContacts(position) : null;
}

internal sealed record LandingFooterUpdate(int Version, string? Description) : LandingUpdateRequest(Version)
{
    public override LandingContent? Validate() => Clean(Description, 300, multiline: true) is string description
        ? new LandingFooter(description) : null;
}
