using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using AutoBodyService.Infrastructure.Identity;

namespace AutoBodyService.Api.Security;

public static class ApiSecurity
{
    internal const string NotificationsPath = "/hubs/notifications";

    public static IServiceCollection AddApiSecurity(this IServiceCollection services)
    {
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "RequestVerificationToken";
            options.SuppressReadingTokenFromFormBody = true;
            options.Cookie.Name = "__Host-AutoBodyService.Antiforgery";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddAuthorization(options =>
        {
            options.AddPolicy("User", policy => policy.RequireRole(ApplicationRoles.User, ApplicationRoles.Admin, ApplicationRoles.SuperAdmin));
            options.AddPolicy("Admin", policy => policy.RequireRole(ApplicationRoles.Admin, ApplicationRoles.SuperAdmin));
            options.AddPolicy("SuperAdmin", policy => policy.RequireRole(ApplicationRoles.SuperAdmin));
        });
        // The application is deployed same-origin; no cross-origin browser access is granted.
        services.AddCors(options => options.AddDefaultPolicy(policy => { }));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetTokenBucketLimiter(
                    ClientNetwork(context.Connection.RemoteIpAddress), _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = 240, TokensPerPeriod = 60, ReplenishmentPeriod = TimeSpan.FromSeconds(10), QueueLimit = 0
                    })),
                PartitionedRateLimiter.Create<HttpContext, (string Scope, string Network)>(context =>
                {
                    var scope = SensitiveWriteScope(context.Request);
                    return scope is null
                        ? RateLimitPartition.GetNoLimiter(("other", ""))
                        : RateLimitPartition.GetFixedWindowLimiter((scope, ClientNetwork(context.Connection.RemoteIpAddress)), _ =>
                            new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
                }),
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    SensitiveWriteScope(context.Request) is null
                        ? RateLimitPartition.GetNoLimiter("other")
                        : RateLimitPartition.GetConcurrencyLimiter("sensitive", _ => new ConcurrencyLimiterOptions { PermitLimit = 8, QueueLimit = 0 })),
                PartitionedRateLimiter.Create<HttpContext, bool>(context =>
                    RateLimitPartition.GetConcurrencyLimiter(context.Request.Path.StartsWithSegments(NotificationsPath), isHub =>
                        new ConcurrencyLimiterOptions { PermitLimit = isHub ? 128 : 64, QueueLimit = 0 })));
            options.OnRejected = (context, _) =>
            {
                var delay = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds)) : 2;
                context.HttpContext.Response.Headers.RetryAfter = delay.ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
        });
        return services;
    }

    private static string? SensitiveWriteScope(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)) return null;
        if (request.Path.StartsWithSegments("/api/auth")) return "auth";
        return request.Path.StartsWithSegments("/api/admin/users") ? "admin-users" : null;
    }

    private static string ClientNetwork(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        // IPv6 privacy addresses in the same /64 share a budget.
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }
}
