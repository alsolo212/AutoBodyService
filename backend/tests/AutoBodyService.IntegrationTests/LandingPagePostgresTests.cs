using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class LandingPagePostgresTests(PostgresIdentityFixture fixture) : IDisposable
{
    private readonly WebApplicationFactory<Program> factory = fixture.Factory.WithWebHostBuilder(_ => { });
    private const string PublicPath = "/api/public/landing";
    private const string AdminPath = "/api/admin/landing";
    private const string Password = "Example-password-123!";
    private const string CsrfHeader = "RequestVerificationToken";

    public void Dispose() => factory.Dispose();

    [PostgresFact]
    public async Task ValidMediaPublishesWithTheSectionOnlyAndInvalidUploadsKeepThePublishedSnapshot()
    {
        var admin = await CreateUser("Admin");
        using var staff = await Login(admin);
        using var visitor = Client();
        var hero = (await Read(staff, AdminPath)).GetProperty("hero");
        var version = hero.GetProperty("version").GetInt32();
        var image = Encode(SKEncodedImageFormat.Png);
        var footerBefore = (await Read(visitor, PublicPath)).GetProperty("footer");

        using var saved = await Save(staff, "hero", Hero(version, "Власний заголовок", 22, 74), image);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var published = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(version + 1, published.GetProperty("version").GetInt32());
        var photo = published.GetProperty("photo");
        var url = photo.GetProperty("url").GetString()!;
        Assert.Equal(22, photo.GetProperty("positionX").GetInt32());
        Assert.Equal(74, photo.GetProperty("positionY").GetInt32());

        using var media = await visitor.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);
        Assert.Equal("image/webp", media.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(media.Headers.GetValues("X-Content-Type-Options")));
        Assert.Contains("immutable", media.Headers.CacheControl!.ToString());
        var mediaBytes = await media.Content.ReadAsByteArrayAsync();
        using var decoded = SKBitmap.Decode(mediaBytes);
        Assert.Equal(20, decoded!.Width);

        using var notModified = new HttpRequestMessage(HttpMethod.Get, url);
        notModified.Headers.IfNoneMatch.Add(media.Headers.ETag!);
        using var cached = await visitor.SendAsync(notModified);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);

        byte[][] invalid =
        [
            "<svg xmlns='http://www.w3.org/2000/svg'></svg>"u8.ToArray(),
            image[..(image.Length / 2)],
            Encode(SKEncodedImageFormat.Png, width: 4097, height: 1),
            new byte[(5 * 1024 * 1024) + 1]
        ];
        foreach (var invalidBytes in invalid)
        {
            using var failed = await Save(staff, "hero", Hero(version + 1, "Невалідна чернетка"), invalidBytes);
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        }
        using var badPosition = await Save(staff, "hero", Hero(version + 1, "Невалідна чернетка", 101), image);
        Assert.Equal(HttpStatusCode.BadRequest, badPosition.StatusCode);

        var stillPublished = await Read(visitor, PublicPath);
        var publicHero = stillPublished.GetProperty("hero");
        Assert.Equal("Власний заголовок", publicHero.GetProperty("title").GetString());
        Assert.Equal(url, publicHero.GetProperty("photo").GetProperty("url").GetString());
        Assert.False(publicHero.TryGetProperty("version", out _));
        Assert.Equal(footerBefore.GetRawText(), stillPublished.GetProperty("footer").GetRawText());
        Assert.Equal(mediaBytes, await visitor.GetByteArrayAsync(url));

        using var stale = await Save(staff, "hero", Hero(version, "Застаріла чернетка"), remove: true);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var replaced = await Save(staff, "hero", Hero(version + 1, "Оновлене фото"), Encode(SKEncodedImageFormat.Jpeg));
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var replacement = await replaced.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(url, replacement.GetProperty("photo").GetProperty("url").GetString());
        using var removedUrl = await visitor.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, removedUrl.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var events = await db.AdminAuditEvents.Where(item => item.ActorId == admin.Id && item.Action == "LandingSectionChanged").ToArrayAsync();
        Assert.Equal(2, events.Length);
        Assert.All(events, item =>
        {
            Assert.Equal("LandingSection", item.ObjectType);
            Assert.Equal("Hero", item.ObjectId);
            Assert.Equal("{}", item.Details);
        });
    }

    [PostgresFact]
    public async Task StaffCsrfAndOptimisticVersionsProtectBrandAndIndependentSections()
    {
        using var visitor = Client();
        using var customer = await Login(await CreateUser("User"));
        using var admin = await Login(await CreateUser("Admin"));
        using var supervisor = await Login(await CreateUser("SuperAdmin"));
        var original = await Read(admin, AdminPath);
        var brandVersion = original.GetProperty("brand").GetProperty("version").GetInt32();
        var footerVersion = original.GetProperty("footer").GetProperty("version").GetInt32();
        var custom = Brand(brandVersion, "custom");

        using var anonymous = await visitor.GetAsync(AdminPath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var forbidden = await Save(customer, "brand", custom, Encode(SKEncodedImageFormat.Png));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        admin.DefaultRequestHeaders.Remove(CsrfHeader);
        using var withoutCsrf = await Save(admin, "brand", custom, Encode(SKEncodedImageFormat.Png));
        Assert.Equal(HttpStatusCode.BadRequest, withoutCsrf.StatusCode);
        await SetCsrf(admin);

        using var missingIcon = await Save(admin, "brand", custom);
        Assert.Equal(HttpStatusCode.BadRequest, missingIcon.StatusCode);
        using var wrongIconFormat = await Save(admin, "brand", custom, Encode(SKEncodedImageFormat.Jpeg));
        Assert.Equal(HttpStatusCode.BadRequest, wrongIconFormat.StatusCode);

        var writes = await Task.WhenAll(Save(admin, "brand", custom, Encode(SKEncodedImageFormat.Png)),
            Save(supervisor, "brand", custom, Encode(SKEncodedImageFormat.Png)));
        using var winner = Assert.Single(writes, result => result.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(writes, result => result.StatusCode == HttpStatusCode.Conflict);
        var publicBrand = await Read(visitor, $"{PublicPath}/brand");
        Assert.Equal(new[] { "mAya", "Car" }, publicBrand.GetProperty("nameWords").EnumerateArray().Select(word => word.GetString()));
        Assert.Equal("greenDark", publicBrand.GetProperty("style").GetString());
        Assert.Equal("custom", publicBrand.GetProperty("favicon").GetString());
        Assert.False(publicBrand.TryGetProperty("version", out _));
        var iconUrl = publicBrand.GetProperty("faviconUrl").GetString()!;
        using var icon = await visitor.GetAsync(iconUrl);
        Assert.Equal("image/png", icon.Content.Headers.ContentType?.MediaType);

        using var footer = await Save(supervisor, "footer", new { version = footerVersion, description = "Змінений підпис" });
        Assert.Equal(HttpStatusCode.OK, footer.StatusCode);
        using var builtIn = await Save(admin, "brand", Brand(brandVersion + 1, "wheel"));
        Assert.Equal(HttpStatusCode.OK, builtIn.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Read(visitor, $"{PublicPath}/brand")).GetProperty("faviconUrl").ValueKind);
        using var deleted = await visitor.GetAsync(iconUrl);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        using var newIcon = await Save(admin, "brand", Brand(brandVersion + 2, "custom"), Encode(SKEncodedImageFormat.Png));
        Assert.Equal(HttpStatusCode.OK, newIcon.StatusCode);
        var newBrand = await newIcon.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(iconUrl, newBrand.GetProperty("faviconUrl").GetString());
    }

    [PostgresFact]
    public async Task WeeklyHoursExposeEveryIntervalAndBrandLoadsWithATemporaryPassword()
    {
        using var visitor = Client();
        using var temporary = await Login(await CreateUser("User", mustChangePassword: true));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var schedule = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
        var initial = await schedule.GetAsync(default);
        WeeklyInterval[] intervals =
        [
            new(DayOfWeek.Monday, new(9, 0), new(12, 0)),
            new(DayOfWeek.Monday, new(13, 30), new(17, 0)),
            new(DayOfWeek.Sunday, new(10, 30), new(16, 0))
        ];
        Assert.Equal(ScheduleUpdateResult.Success, await schedule.UpdateAsync(initial.Version, intervals, default));
        try
        {
            var published = await Read(visitor, PublicPath);
            var hours = published.GetProperty("weeklyHours").EnumerateArray().ToArray();
            Assert.Equal(3, hours.Length);
            Assert.Equal(new[] { 0, 1, 1 }, hours.Select(item => item.GetProperty("dayOfWeek").GetInt32()));
            Assert.Equal(new[] { "10:30", "09:00", "13:30" }, hours.Select(item => item.GetProperty("start").GetString()));
            Assert.All(hours, item => Assert.Equal(3, item.EnumerateObject().Count()));
            Assert.Equal(published.GetProperty("brand").GetRawText(), (await Read(temporary, $"{PublicPath}/brand")).GetRawText());
        }
        finally
        {
            await using var resetScope = fixture.Factory.Services.CreateAsyncScope();
            var reset = resetScope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
            var current = await reset.GetAsync(default);
            Assert.Equal(ScheduleUpdateResult.Success, await reset.UpdateAsync(current.Version, initial.Intervals, default));
        }
    }

    private HttpClient Client() => factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private async Task<ApplicationUser> CreateUser(string role, bool mustChangePassword = false)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = "Test", UserName = phone, PhoneNumber = phone, PhoneNormalized = phone, MustChangePassword = mustChangePassword };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return user;
    }

    private async Task<HttpClient> Login(ApplicationUser user)
    {
        var client = Client();
        await SetCsrf(client);
        using var signedIn = await client.PostAsJsonAsync("/api/auth/login", new { phone = user.PhoneNumber, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        await SetCsrf(client);
        return client;
    }

    private static async Task SetCsrf(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Remove(CsrfHeader);
        client.DefaultRequestHeaders.Add(CsrfHeader, Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
    }

    private static async Task<HttpResponseMessage> Save(HttpClient client, string section, object settings, byte[]? file = null, bool remove = false)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(settings)), "settings");
        if (file is not null)
        {
            var payload = new ByteArrayContent(file);
            payload.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(payload, "file", "untrusted-name.bin");
        }
        if (remove) form.Add(new StringContent("true"), "removeMedia");
        return await client.PutAsync($"{AdminPath}/{section}", form);
    }

    private static object Hero(int version, string title, int x = 50, int y = 50) => new
    {
        version, title, eyebrow = "Ремонт", highlight = "", description = "Дізнайтеся про майстерню.", photo = new { positionX = x, positionY = y }
    };

    private static object Brand(int version, string favicon) => new { version, favicon, nameWords = new[] { "mAya", "Car" }, tagline = "", style = "greenDark" };

    private static Task<JsonElement> Read(HttpClient client, string path) => client.GetFromJsonAsync<JsonElement>(path);

    private static byte[] Encode(SKEncodedImageFormat format, int width = 20, int height = 16)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(format, 90);
        return encoded.ToArray();
    }
}
