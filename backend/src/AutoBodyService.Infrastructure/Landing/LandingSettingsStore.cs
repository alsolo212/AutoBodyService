using System.Text.Json;
using AutoBodyService.Application.Audit;
using AutoBodyService.Application.Landing;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Landing;

public sealed class LandingSectionRecord
{
    public LandingSection Section { get; set; }
    public int Version { get; set; }
    public required string Settings { get; set; }
    public Guid? MediaId { get; set; }
    public string? MediaContentType { get; set; }
    public byte[]? MediaBytes { get; set; }
}

public sealed class LandingSettingsStore(ApplicationDbContext db, IAdminAuditWriter audit) : ILandingSettings
{
    private static readonly JsonSerializerOptions StorageJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    internal static LandingSectionRecord[] Defaults()
    {
        var center = new LandingPhotoPosition(50, 50);
        return
        [
            Seed(LandingSection.Brand, new LandingBrand(["AutoBody", "Service"], "СЕРВІС КУЗОВНОГО РЕМОНТУ", "darkGreen", "car")),
            Seed(LandingSection.Hero, new LandingHero("КУЗОВНИЙ РЕМОНТ", "Увага до деталей.", "Турбота про авто.",
                "Від першого огляду до повернення автомобіля — зрозумілий процес і вся інформація про ремонт в одному місці.", center)),
            Seed(LandingSection.About, new LandingAbout("НАШ ПІДХІД", "Ремонт починається з розмови.",
                "Кожен автомобіль і кожне пошкодження — різні. Тому спершу уважно розглядаємо деталі та узгоджуємо подальші дії.",
                [
                    new("Первинний огляд", "Знайомимося з автомобілем та описом проблеми."),
                    new("Узгодження", "Обговорюємо вартість і терміни після огляду."),
                    new("Прозорий процес", "Інформація про етапи ремонту — у вашому кабінеті.")
                ], center)),
            Seed(LandingSection.Contacts, new LandingContacts(center)),
            Seed(LandingSection.Footer, new LandingFooter("Кузовний ремонт. Увага до кожної деталі."))
        ];
    }

    public async Task<PublishedLandingSection[]> GetAsync(CancellationToken cancellationToken)
    {
        var sections = await ReadSections().ToArrayAsync(cancellationToken);
        return sections.Select(Publish).ToArray();
    }

    public async Task<PublishedLandingSection> GetBrandAsync(CancellationToken cancellationToken) =>
        Publish(await ReadSections().SingleAsync(section => section.Section == LandingSection.Brand, cancellationToken));

    public Task<LandingMedia?> GetMediaAsync(Guid id, CancellationToken cancellationToken) => db.LandingSections.AsNoTracking()
        .Where(section => section.MediaId == id)
        .Select(section => new LandingMedia(section.MediaContentType!, section.MediaBytes!))
        .SingleOrDefaultAsync(cancellationToken);

    public async Task<LandingSaveResult> UpdateAsync(LandingSection section, int version, LandingContent content,
        LandingMedia? upload, bool removeMedia, string actorId, CancellationToken cancellationToken)
    {
        var row = await ReadSections().SingleAsync(item => item.Section == section, cancellationToken);
        if (row.Version != version) return new(LandingSaveStatus.Conflict);

        if (content is LandingBrand brand)
        {
            if (brand.Favicon == LandingBrand.CustomFavicon && upload is null && row.MediaId is null)
                return new(LandingSaveStatus.MissingCustomFavicon);
            removeMedia = brand.Favicon != LandingBrand.CustomFavicon;
        }

        var changesMedia = upload is not null || (removeMedia && row.MediaId is not null);
        Guid? mediaId = removeMedia ? null : row.MediaId;
        if (upload is not null) mediaId = Guid.NewGuid();
        var nextVersion = checked(version + 1);
        content = (content, Publish(row).Content) switch
        {
            (LandingBrand { Russian: null } next, LandingBrand old) => next with { Russian = old.Russian },
            (LandingHero { Russian: null } next, LandingHero old) => next with { Russian = old.Russian },
            (LandingAbout { Russian: null } next, LandingAbout old) => next with { Russian = old.Russian },
            (LandingFooter { Russian: null } next, LandingFooter old) => next with { Russian = old.Russian },
            _ => content
        };
        var settings = Serialize(content);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var written = await db.LandingSections.Where(item => item.Section == section && item.Version == version)
            .ExecuteUpdateAsync(setters =>
            {
                setters.SetProperty(item => item.Settings, settings);
                setters.SetProperty(item => item.Version, nextVersion);
                // Only writes changing media touch the potentially large bytea column.
                if (changesMedia)
                {
                    setters.SetProperty(item => item.MediaId, mediaId);
                    setters.SetProperty(item => item.MediaContentType, upload?.ContentType);
                    setters.SetProperty(item => item.MediaBytes, upload?.Bytes);
                }
            }, cancellationToken);

        if (written == 0) return new(LandingSaveStatus.Conflict);
        audit.RecordLandingSectionChange(actorId, section);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(LandingSaveStatus.Saved, new(section, nextVersion, content, mediaId));
    }

    private IQueryable<LandingSectionRecord> ReadSections() => db.LandingSections.AsNoTracking()
        .Select(item => new LandingSectionRecord
        {
            Section = item.Section, Version = item.Version, Settings = item.Settings, MediaId = item.MediaId
        });

    private static LandingSectionRecord Seed(LandingSection section, LandingContent content) =>
        new() { Section = section, Version = 1, Settings = Serialize(content) };

    private static string Serialize(LandingContent content) => JsonSerializer.Serialize(content, content.GetType(), StorageJson);

    private static PublishedLandingSection Publish(LandingSectionRecord item)
    {
        var type = item.Section switch
        {
            LandingSection.Brand => typeof(LandingBrand),
            LandingSection.Hero => typeof(LandingHero),
            LandingSection.About => typeof(LandingAbout),
            LandingSection.Contacts => typeof(LandingContacts),
            LandingSection.Footer => typeof(LandingFooter),
            _ => throw new InvalidOperationException("Unknown landing section.")
        };
        var content = (LandingContent?)JsonSerializer.Deserialize(item.Settings, type, StorageJson)
            ?? throw new InvalidOperationException("Landing section settings are missing.");
        return new(item.Section, item.Version, content, item.MediaId);
    }
}
