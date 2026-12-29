using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoBodyService.IntegrationTests;

public sealed class ApiSecurityTests
{
    private static WebApplicationFactory<Program> CreateFactory() => new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
            services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase("test-" + services.GetHashCode()));
        }));

    [Fact]
    public async Task UnencryptedRequestsFailClosedEvenWithSpoofedForwardedProtocol()
    {
        using var factory = CreateFactory();
        using var http = factory.CreateClient(new() { BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/antiforgery");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        using var login = await http.PostAsJsonAsync("/api/auth/login", new { phone = "+380000000000", password = "Example-password-123!" });
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        using var https = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.NoContent, (await https.GetAsync("/api/auth/antiforgery")).StatusCode);
    }

    [Fact]
    public async Task HttpRedirectsWhenHttpsPortIsConfigured()
    {
        using var baseFactory = CreateFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseSetting("https_port", "443"));
        using var http = factory.CreateClient(new() { BaseAddress = new Uri("http://localhost"), AllowAutoRedirect = false });
        using var response = await http.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("https://localhost/api/health", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task AntiforgeryTokenRequiresMatchingCookieAndHeaderForLogin()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        using var missing = await client.PostAsJsonAsync("/api/auth/login", new { phone = "+380000000000", password = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var tokenResponse = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.NoContent, tokenResponse.StatusCode);
        var cookies = tokenResponse.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(cookies, c => c.StartsWith("__Host-AutoBodyService.Antiforgery=") && c.Contains("secure", StringComparison.OrdinalIgnoreCase) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        var tokenCookie = Assert.Single(cookies, c => c.StartsWith("XSRF-TOKEN="));
        Assert.Contains("samesite=strict", tokenCookie, StringComparison.OrdinalIgnoreCase);
        var token = Uri.UnescapeDataString(tokenCookie.Split(';')[0]["XSRF-TOKEN=".Length..]);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", token);
        using var accepted = await client.PostAsJsonAsync("/api/auth/login", new { phone = "0000000000000", password = "invalid" });
        Assert.Equal(HttpStatusCode.Unauthorized, accepted.StatusCode);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", "wrong");
        using var wrong = await client.PostAsJsonAsync("/api/auth/login", new { phone = "+380000000000", password = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task AnonymousSessionReturns401AndCorsDoesNotTrustArbitraryOrigin()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        request.Headers.Add("Origin", "https://attacker.example");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task AuthenticationWritesAreRateLimited()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        for (var i = 0; i < 10; i++)
        {
            using var response = await client.PostAsync("/api/auth/login", null);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var limited = await client.PostAsync("/api/auth/login", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task GeneralRateLimitAppliesToPublicReadsAndUsesTrustedClientNetworks()
    {
        using var baseFactory = CreateFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseSetting("ReverseProxy:KnownProxies:0", "192.0.2.10"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));

        async Task<HttpContext> ReadHealth(string clientIp) => await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("workshop.example");
            context.Request.Path = "/api/health";
            context.Request.Headers["X-Forwarded-For"] = clientIp;
            context.Request.Headers["X-Forwarded-Proto"] = "https";
        }, timeout.Token);

        for (var i = 0; i < 240; i++)
            Assert.Equal(StatusCodes.Status200OK, (await ReadHealth("2001:db8:1:2::1")).Response.StatusCode);

        var rejected = await ReadHealth("2001:db8:1:2::2");
        Assert.Equal(StatusCodes.Status429TooManyRequests, rejected.Response.StatusCode);
        Assert.True(int.TryParse(rejected.Response.Headers.RetryAfter, out var retryAfter) && retryAfter > 0);
        Assert.Equal(StatusCodes.Status200OK, (await ReadHealth("2001:db8:1:3::1")).Response.StatusCode);
    }

    [Fact]
    public async Task ProductionRequiresHostAllowlistAndRejectsUntrustedProxyHeaders()
    {
        using var baseFactory = CreateFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseEnvironment("Production")
            .UseSetting("AllowedHosts", "workshop.example").UseSetting("ReverseProxy:KnownProxies:0", "192.0.2.10"));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://workshop.example") });
        using var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains("max-age=", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("https://different.example/api/health")).StatusCode);

        var untrusted = await factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.11");
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("workshop.example");
            context.Request.Path = "/api/health";
            context.Request.Headers["X-Forwarded-For"] = "192.0.2.12";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
        });
        Assert.Equal(StatusCodes.Status403Forbidden, untrusted.Response.StatusCode);
    }

    [Fact]
    public async Task LargeRequestIsRejectedBeforeAntiforgeryOrModelBinding()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var body = new ByteArrayContent(new byte[128 * 1024 + 1]);
        using var response = await client.PostAsync("/api/auth/login", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("block")]
    [InlineData("role")]
    [InlineData("password")]
    public async Task PersistentLoginIsRevokedAfterSecurityChange(string change)
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var authCookie = await SignIn(factory, client);
        Assert.Contains("expires=", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        using var before = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.True(before.Headers.CacheControl?.NoStore);
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByNameAsync("+380000000000"))!;
            if (change == "block")
            {
                user.IsBlocked = true;
                Assert.True((await users.UpdateAsync(user)).Succeeded);
                user.IsBlocked = false;
                Assert.True((await users.UpdateAsync(user)).Succeeded);
            }
            else if (change == "role")
            {
                Assert.True((await users.AddToRoleAsync(user, ApplicationRoles.Admin)).Succeeded);
                Assert.True((await users.RemoveFromRoleAsync(user, ApplicationRoles.Admin)).Succeeded);
            }
            else
            {
                var token = await users.GeneratePasswordResetTokenAsync(user);
                Assert.True((await users.ResetPasswordAsync(user, token, "Another-password-123!")).Succeeded);
            }
        }
        using var after = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task WebSocketBudgetIsReservedBeforeTheSignalRHandshake()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var cookie = await SignIn(factory, client);
        var webSockets = factory.Server.CreateWebSocketClient();
        webSockets.ConfigureRequest = request => request.Headers.Cookie = cookie.Split(';')[0];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var sockets = new List<WebSocket>();

        try
        {
            for (var i = 0; i < 12; i++)
                sockets.Add(await webSockets.ConnectAsync(new Uri("wss://localhost/hubs/notifications"), timeout.Token));

            using var rejected = await client.GetAsync("/hubs/notifications", timeout.Token);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.NotNull(rejected.Headers.RetryAfter?.Delta);
        }
        finally
        {
            foreach (var socket in sockets) socket.Dispose();
        }
    }

    private static async Task<string> SignIn(WebApplicationFactory<Program> factory, HttpClient client)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { Name = "Test", UserName = "+380000000000", PhoneNumber = "+380000000000", PhoneNormalized = "+380000000000" };
            Assert.True((await users.CreateAsync(user, "Example-password-123!")).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, ApplicationRoles.User)).Succeeded);
        }
        using var csrf = await client.GetAsync("/api/auth/antiforgery");
        var tokenCookie = Assert.Single(csrf.Headers.GetValues("Set-Cookie"), c => c.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Add("RequestVerificationToken", Uri.UnescapeDataString(tokenCookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { phone = "+380000000000", password = "Example-password-123!" });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        return Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith(".AspNetCore.Identity.Application="));
    }


    [Theory]
    [InlineData("User", true, false, false)]
    [InlineData("Admin", true, true, false)]
    [InlineData("SuperAdmin", true, true, true)]
    public async Task RolePoliciesEnforceHierarchy(string role, bool userAllowed, bool adminAllowed, bool superAdminAllowed)
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
        Assert.Equal(userAllowed, (await authorization.AuthorizeAsync(principal, null, "User")).Succeeded);
        Assert.Equal(adminAllowed, (await authorization.AuthorizeAsync(principal, null, "Admin")).Succeeded);
        Assert.Equal(superAdminAllowed, (await authorization.AuthorizeAsync(principal, null, "SuperAdmin")).Succeeded);
    }

}
