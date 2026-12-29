using System.Text.Json.Serialization;
using System.Security.Claims;
using AutoBodyService.Infrastructure;
using AutoBodyService.Api.Security;
using AutoBodyService.Api.Localization;
using AutoBodyService.Api.Configuration;
using Microsoft.AspNetCore.Mvc;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Api.Realtime;
using AutoBodyService.Application.Notifications;
using Microsoft.AspNetCore.Http.Connections;

var builder = WebApplication.CreateBuilder(args);
SecureHosting.ConfigureServer(builder);
SecureHosting.ConfigureDataProtection(builder);

// Add services to the container.

builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("AutoBodyService"));
builder.Services.AddApiSecurity();
builder.Services.AddSignalR(options =>
{
    options.HandshakeTimeout = TimeSpan.FromSeconds(10);
    options.MaximumReceiveMessageSize = 8 * 1024;
});
builder.Services.AddSingleton<NotificationConnections>();
builder.Services.AddScoped<INotificationRealtimePublisher, NotificationRealtimePublisher>();
builder.Services.Configure<PublicContactsOptions>(builder.Configuration.GetSection("PublicContacts"));
builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
        options.Filters.Add(new LocalizedProblems());
    })
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails =
    context => LocalizedProblems.Translate(context.HttpContext, context.ProblemDetails));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

if (args.Contains("--initialize-superadmin", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var initializer = scope.ServiceProvider.GetRequiredService<SuperAdminInitializer>();
    await initializer.InitializeAsync(
        builder.Configuration["InitialSuperAdmin:Name"],
        builder.Configuration["InitialSuperAdmin:Phone"],
        builder.Configuration["InitialSuperAdmin:Password"]);
    return;
}

// Configure the HTTP request pipeline.
SecureHosting.UseTrustedReverseProxy(app);
SecureHosting.UseResponseSecurity(app);
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = error => error is BadHttpRequestException invalidRequest
        ? invalidRequest.StatusCode : StatusCodes.Status500InternalServerError
});
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

// HttpsRedirection can continue when no HTTPS port is configured. Never run
// endpoints over plaintext in that case.
app.Use(async (context, next) =>
{
    if (!context.Request.IsHttps)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseRouting();
app.UseRateLimiter();
app.UseCors();
app.Use(SecureHosting.EnforceBodyLimit);
// WebSocket requests are not protected by CORS. Require browser Origins to match
// the public HTTPS host, preserved by the trusted reverse proxy.
app.Use(async (HttpContext context, RequestDelegate next) =>
{
    if (!context.Request.Path.StartsWithSegments(ApiSecurity.NotificationsPath))
    {
        await next(context);
        return;
    }
    if (context.Request.Path != ApiSecurity.NotificationsPath || context.Request.QueryString.HasValue)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    if (context.Request.Headers.TryGetValue("Origin", out var origin))
    {
        var host = context.Request.Host;
        if (origin.Count != 1 || !Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.IdnHost, host.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != (host.Port ?? 443) || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next(context);
});
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true &&
        !context.Request.Path.Equals("/api/auth/session", StringComparison.OrdinalIgnoreCase) &&
        !context.Request.Path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase) &&
        !context.Request.Path.Equals("/api/auth/antiforgery", StringComparison.OrdinalIgnoreCase) &&
        !context.Request.Path.Equals("/api/auth/change-password", StringComparison.OrdinalIgnoreCase) &&
        !((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            context.Request.Path.StartsWithSegments("/api/public/landing", StringComparison.OrdinalIgnoreCase)) &&
        !(HttpMethods.IsGet(context.Request.Method) && (context.Request.Path.Equals("/api/public/contacts", StringComparison.OrdinalIgnoreCase) || context.Request.Path.Equals("/api/public/contacts/", StringComparison.OrdinalIgnoreCase) || context.Request.Path.Equals("/api/prices", StringComparison.OrdinalIgnoreCase) || context.Request.Path.Equals("/api/prices/", StringComparison.OrdinalIgnoreCase))))
    {
        var users = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var user = await users.GetUserAsync(context.User);
        if (user is null || user.IsBlocked || user.MustChangePassword)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (context.Request.Path != ApiSecurity.NotificationsPath ||
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { } userId)
    {
        await next();
        return;
    }
    // Hold the seat from before the WebSocket upgrade until the request terminates.
    using var lease = context.RequestServices.GetRequiredService<NotificationConnections>().Reserve(userId);
    if (!lease.IsAcquired)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = "5";
        return;
    }
    await next();
});

app.MapControllers().RequireAuthorization();
app.MapHub<NotificationsHub>(ApiSecurity.NotificationsPath, options =>
{
    options.CloseOnAuthenticationExpiration = true;
    options.Transports = HttpTransportType.WebSockets;
    options.TransportSendTimeout = TimeSpan.FromSeconds(5);
});

app.Run();

public partial class Program { }
