using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Application.Profiles;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Domain.Appointments;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoBodyService.IntegrationTests;

public sealed class ProfileApiTests
{
    private const string OldPassword = "Example-password-123!";
    private const string NewPassword = "Another-password-123!";

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var name = Guid.NewGuid().ToString();
        var postgres = Environment.GetEnvironmentVariable("PROFILE_TEST_POSTGRES");
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>(options =>
            {
                if (postgres is not null) options.UseNpgsql(postgres);
                else options.UseInMemoryDatabase(name);
            });
        }));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) => factory.CreateClient(new()
        { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });

    private static async Task<(string Id, string Phone)> CreateUser(WebApplicationFactory<Program> factory, string name, bool mustChange = false, string role = ApplicationRoles.User)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = name, PhoneNormalized = phone, PhoneNumber = phone, UserName = phone, MustChangePassword = mustChange };
        Assert.True((await users.CreateAsync(user, OldPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return (user.Id, phone);
    }

    private static async Task Token(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
    }

    private static async Task SignIn(HttpClient client, string phone)
    {
        await Token(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { phone, password = OldPassword });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        await Token(client);
    }

    [Theory]
    [InlineData(ApplicationRoles.User)]
    [InlineData(ApplicationRoles.Admin)]
    [InlineData(ApplicationRoles.SuperAdmin)]
    public async Task PhoneChangeUpdatesLoginAndRevokesOtherSessionsForEveryRole(string role)
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "Test", role: role);
        var newPhone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        using var current = Client(factory); using var other = Client(factory); using var login = Client(factory);
        await SignIn(current, user.Phone); await SignIn(other, user.Phone);
        using var changed = await current.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = "0" + newPhone[4..], currentPassword = OldPassword });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(newPhone, (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("phone").GetString());
        using var currentSession = await current.GetAsync("/api/auth/session");
        Assert.Equal(newPhone, (await currentSession.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("phone").GetString());
        using var profile = await current.GetAsync("/api/profile");
        Assert.Equal(newPhone, (await profile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("phone").GetString());
        using var revoked = await other.GetAsync("/api/auth/session"); Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        await Token(login);
        using var oldLogin = await login.PostAsJsonAsync("/api/auth/login", new { phone = user.Phone, password = OldPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        using var newLogin = await login.PostAsJsonAsync("/api/auth/login", new { phone = newPhone, password = OldPassword });
        Assert.Equal(HttpStatusCode.NoContent, newLogin.StatusCode);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var saved = (await users.FindByIdAsync(user.Id))!;
        Assert.Equal(newPhone, saved.UserName); Assert.Equal(newPhone, saved.NormalizedUserName);
        Assert.Equal(newPhone, saved.PhoneNumber); Assert.Equal(newPhone, saved.PhoneNormalized);
        Assert.Contains(role, await users.GetRolesAsync(saved));
    }

    [Fact]
    public async Task PhoneChangeKeepsAppointmentsHistoryAndNotificationsAccessible()
    {
        using var factory = CreateFactory(); var user = await CreateUser(factory, "Test");
        var appointmentId = Guid.NewGuid(); var notificationId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(new Appointment(appointmentId, user.Id, now.AddDays(3), null, "Test", "Car", "Body damage", now));
            db.Notifications.Add(new Notification { Id = notificationId, RecipientId = user.Id, AppointmentId = appointmentId,
                Type = "Test", Audience = NotificationAudience.Personal, Title = "Test", Message = "Test", CreatedAtUtc = now, EventKey = Guid.NewGuid().ToString() });
            await db.SaveChangesAsync();
        }
        using var client = Client(factory); await SignIn(client, user.Phone);
        using var change = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = "+380000000001", currentPassword = OldPassword });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        using var appointment = await client.GetAsync("/api/appointments/my/" + appointmentId);
        Assert.Equal(HttpStatusCode.OK, appointment.StatusCode);
        var detail = await appointment.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(appointmentId, detail.GetProperty("id").GetGuid());
        Assert.NotEmpty(detail.GetProperty("history").EnumerateArray());
        using var notifications = await client.GetAsync("/api/notifications");
        Assert.Equal(HttpStatusCode.OK, notifications.StatusCode);
        var items = await notifications.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(items.EnumerateArray(), item => item.GetProperty("id").GetGuid() == notificationId);
    }

    [Fact]
    public async Task PhoneChangeRejectsInvalidInputsStaleProfileAndMissingCsrf()
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "First"); var taken = await CreateUser(factory, "Second");
        using var client = Client(factory); await SignIn(client, user.Phone);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var noCsrf = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = taken.Phone, currentPassword = OldPassword });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode); await Token(client);
        using var invalid = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = "invalid", currentPassword = OldPassword });
        Assert.Equal("invalid-phone", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        using var wrong = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = taken.Phone, currentPassword = "wrong" });
        Assert.Equal("invalid-password", (await wrong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        using var duplicate = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = user.Phone, newPhone = taken.Phone, currentPassword = OldPassword });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("phone-taken", (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        using var stale = await client.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = taken.Phone, newPhone = "+380000000001", currentPassword = OldPassword });
        Assert.Equal("account-changed", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        using var profile = await client.GetAsync("/api/profile");
        Assert.Equal(user.Phone, (await profile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("phone").GetString());
    }

    [Fact]
    public async Task ConcurrentAccountUpdateDoesNotOverwritePhoneOrPassword()
    {
        using var factory = CreateFactory(); var user = await CreateUser(factory, "Test");
        using var staleScope = factory.Services.CreateScope();
        var staleUsers = staleScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.NotNull(await staleUsers.FindByIdAsync(user.Id));
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var current = (await users.FindByIdAsync(user.Id))!;
            Assert.True((await users.ChangePasswordAsync(current, OldPassword, NewPassword)).Succeeded);
        }
        var profiles = staleScope.ServiceProvider.GetRequiredService<IProfileService>();
        var result = await profiles.ChangePhoneAsync(user.Id, user.Phone, "+380000000001", OldPassword);
        Assert.Contains(result, new[] { PhoneChangeResult.Conflict, PhoneChangeResult.InvalidPassword });
        using var verify = factory.Services.CreateScope();
        var manager = verify.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var persisted = (await manager.FindByIdAsync(user.Id))!;
        Assert.Equal(user.Phone, persisted.PhoneNormalized); Assert.True(await manager.CheckPasswordAsync(persisted, NewPassword));
    }

    [Fact]
    public async Task OwnProfileRejectsOtherIdentityAndPhoneChanges()
    {
        using var factory = CreateFactory();
        var own = await CreateUser(factory, "First");
        var other = await CreateUser(factory, "Second");
        using var client = Client(factory);
        using var anonymous = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await SignIn(client, own.Phone);
        using var get = await client.GetAsync("/api/profile?userId=" + other.Id);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var json = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "language", "name", "phone" }, json.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray());
        Assert.Equal("First", json.GetProperty("name").GetString());
        Assert.Equal(own.Phone, json.GetProperty("phone").GetString());
        using var foreignRoute = await client.GetAsync("/api/profile/" + other.Id);
        Assert.Equal(HttpStatusCode.NotFound, foreignRoute.StatusCode);
        using var forbidden = await client.PatchAsJsonAsync("/api/profile", new { name = "Attack", userId = other.Id, phone = other.Phone });
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        using var invalid = await client.PatchAsJsonAsync("/api/profile", new { name = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var tooLong = await client.PatchAsJsonAsync("/api/profile", new { name = new string('x', 201) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var noCsrf = await client.PatchAsJsonAsync("/api/profile", new { name = "Changed" });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        await Token(client);
        using var update = await client.PatchAsJsonAsync("/api/profile", new { name = "  Updated  " });
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        using var after = await client.GetAsync("/api/profile");
        var updated = await after.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Updated", updated.GetProperty("name").GetString());
        Assert.Equal(own.Phone, updated.GetProperty("phone").GetString());
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var unchanged = (await users.FindByIdAsync(other.Id))!;
        Assert.Equal("Second", unchanged.Name);
        Assert.Equal(other.Phone, unchanged.PhoneNormalized);
    }

    [Fact]
    public async Task PasswordChangeRefreshesCurrentCookieAndRevokesOtherSessions()
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "Test");
        using var current = Client(factory);
        using var other = Client(factory);
        await SignIn(current, user.Phone);
        await SignIn(other, user.Phone);
        using var change = await current.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        var cookie = Assert.Single(change.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Identity.Application="));
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        using var valid = await current.GetAsync("/api/auth/session");
        using var revoked = await other.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var updated = (await users.FindByIdAsync(user.Id))!;
        Assert.False(await users.CheckPasswordAsync(updated, OldPassword));
        Assert.True(await users.CheckPasswordAsync(updated, NewPassword));
    }

    [Fact]
    public async Task TemporaryPasswordRequiresCorrectChangeBeforeProfileAccess()
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "Test", mustChange: true);
        using var client = Client(factory);
        await SignIn(client, user.Phone);
        using var contacts = await client.GetAsync("/api/public/contacts");
        Assert.Equal(HttpStatusCode.OK, contacts.StatusCode);
        using var blockedGet = await client.GetAsync("/api/profile");
        using var blockedPatch = await client.PatchAsJsonAsync("/api/profile", new { name = "Blocked" });
        Assert.Equal(HttpStatusCode.Forbidden, blockedGet.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, blockedPatch.StatusCode);
        using var wrong = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = "Incorrect-password-123!", newPassword = NewPassword });
        using var weak = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = "weak" });
        using var same = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = OldPassword });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        using var before = await client.GetAsync("/api/auth/session");
        Assert.True((await before.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        using var success = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        using var after = await client.GetAsync("/api/auth/session");
        Assert.False((await after.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        using var profile = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    [Fact]
    public async Task PasswordChangeRequiresAuthenticationAndAntiforgery()
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "Test");
        using var client = Client(factory);
        using var anonymous = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await SignIn(client, user.Phone);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var noToken = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        await Token(client);
        using var missing = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var tooLong = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = OldPassword, newPassword = new string('x', 257) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }
    [Fact]
    public async Task ConcurrentAccountUpdateDoesNotClearMandatoryFlagOrChangePassword()
    {
        using var factory = CreateFactory();
        var user = await CreateUser(factory, "Test", mustChange: true);
        using var staleScope = factory.Services.CreateScope();
        var staleUsers = staleScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.NotNull(await staleUsers.FindByIdAsync(user.Id));
        using (var currentScope = factory.Services.CreateScope())
        {
            var users = currentScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id))!;
            account.Name = "Updated concurrently";
            Assert.True((await users.UpdateAsync(account)).Succeeded);
        }
        var profiles = staleScope.ServiceProvider.GetRequiredService<IProfileService>();
        Assert.Equal(PasswordChangeResult.Conflict, await profiles.ChangePasswordAsync(user.Id, OldPassword, NewPassword));
        using var verifyScope = factory.Services.CreateScope();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var persisted = (await verifyUsers.FindByIdAsync(user.Id))!;
        Assert.Equal("Updated concurrently", persisted.Name);
        Assert.True(persisted.MustChangePassword);
        Assert.True(await verifyUsers.CheckPasswordAsync(persisted, OldPassword));
        Assert.False(await verifyUsers.CheckPasswordAsync(persisted, NewPassword));
    }

}
