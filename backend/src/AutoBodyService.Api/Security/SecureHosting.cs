using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.HttpOverrides;

namespace AutoBodyService.Api.Security;

internal static class SecureHosting
{
    private const long DefaultBodyLimit = 128 * 1024;

    internal static void ConfigureServer(WebApplicationBuilder builder) => builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxRequestBodySize = DefaultBodyLimit;
        options.Limits.MaxConcurrentConnections = 256;
        options.Limits.MaxConcurrentUpgradedConnections = 128;
        options.Limits.Http2.MaxStreamsPerConnection = 32;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
    });

    internal static void ConfigureDataProtection(WebApplicationBuilder builder)
    {
        var path = builder.Configuration["DataProtection:KeysPath"];
        var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
        if (path is null && certificatePath is null) return;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path) ||
            string.IsNullOrWhiteSpace(certificatePath) || !Path.IsPathFullyQualified(certificatePath))
            throw new InvalidOperationException("Set DataProtection:KeysPath to an existing directory and DataProtection:CertificatePath to a PKCS#12 certificate, using absolute paths.");

        var storage = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
            builder.Configuration["DataProtection:CertificatePassword"], storage);
        if (!certificate.HasPrivateKey || certificate.GetRSAPublicKey() is not { } publicKey)
        {
            certificate.Dispose();
            throw new InvalidOperationException("The Data Protection certificate must have an RSA private key.");
        }
        publicKey.Dispose();
        builder.Services.AddDataProtection()
            .SetApplicationName("AutoBodyService")
            .PersistKeysToFileSystem(new DirectoryInfo(path))
            .ProtectKeysWithCertificate(certificate);
    }

    internal static void UseTrustedReverseProxy(WebApplication app)
    {
        if (app.Configuration.GetValue<bool>("ForwardedHeaders_Enabled"))
            throw new InvalidOperationException("Configure ReverseProxy:KnownProxies instead of ASPNETCORE_FORWARDEDHEADERS_ENABLED.");

        var proxies = app.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
        if (proxies.Length == 0) return;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
            RequireHeaderSymmetry = true
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in proxies)
        {
            if (!IPAddress.TryParse(proxy, out var address))
                throw new InvalidOperationException("ReverseProxy:KnownProxies must contain IP addresses of the immediate proxies.");
            options.KnownProxies.Add(address);
        }
        app.UseForwardedHeaders(options);
    }

    internal static void UseResponseSecurity(WebApplication app)
    {
        if (app.Environment.IsProduction())
        {
            var hosts = app.Configuration["AllowedHosts"]?.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (hosts is not { Length: > 0 } || hosts.Any(host => host.Contains('*')))
                throw new InvalidOperationException("Set AllowedHosts to the public hostnames for production.");
            app.UseHsts();
        }

        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                if (headers.ContainsKey("Set-Cookie") || !headers.ContainsKey("Cache-Control"))
                    headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            await next(context);
        });
    }

    internal static async Task EnforceBodyLimit(HttpContext context, RequestDelegate next)
    {
        var limit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize ?? DefaultBodyLimit;
        if (context.Request.ContentLength > limit)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        await next(context);
    }
}
