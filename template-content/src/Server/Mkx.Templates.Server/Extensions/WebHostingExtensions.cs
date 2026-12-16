using Mkx.Templates.Application.Extensions;
using Mkx.Templates.Client.Extensions;
using Mkx.Templates.Infrastructure.Extensions;
using Mkx.Templates.Sdk.Server.Api.Middlewares;
using Mkx.Templates.Sdk.Server.Shared.Authorization;
using Mkx.Templates.Server.Components;
using Mkx.Templates.Server.Hubs;
using Mkx.Templates.Shared.Routes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Mkx.Templates.Server.Extensions;

public static class WebHostingExtensions
{
    extension(WebApplicationBuilder builder)
    {
        public WebApplication ConfigureServices()
        {
            var configuration = builder.Configuration;

            builder.Services
                .AddClientServerServices()
                .AddServer(configuration)
                .AddApplication(configuration)
                .AddInfrastructure(configuration);

            return builder.Build();
        }
    }

    extension(WebApplication app)
    {
        public WebApplication ConfigurePipeline()
        {
            app.UseForwardedHeaders();
            if (!app.Environment.IsDevelopment()) app.UseHsts();
            app.Use(async (context, next) =>
            {
                if (!app.Environment.IsDevelopment() && context.Request.Path.StartsWithSegments(ClientRoutes.Dev.Components))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                context.Response.Headers.XContentTypeOptions = "nosniff";
                context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                if (context.Request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
                await next(context);
            });
            Assembly[] additionalAssemblies = [typeof(Mkx.Templates.Client.Routes).Assembly];

            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            app.UseMiddleware<ExceptionHandlerMiddleware>();
            app.UseHttpsRedirection();
            app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api"),
                branch => branch.UseStatusCodePagesWithReExecute(ClientRoutes.General.NotFound));
            app.UseRouting();

            app.UseAuthentication();
            app.UseRateLimiter();
            app.UseAuthorization();
            app.Use(Mkx.Templates.Server.Offline.OfflineCacheHeaders.ApplyAsync);

            app.UseAntiforgery();

            app.MapStaticAssets();

            app.MapServiceWorker();
            app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
            app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

            app.MapGet("/serilog-ui", () => Results.Redirect(ClientRoutes.Logs.Index))
                .RequireAuthorization(policy => policy.RequireRole(BuiltinRoles.Administrators));

            app.MapOperationsDemo();
            app.MapControllers();
            app.MapHub<SystemLogHub>(ApiRoutes.Logs.Live, options => options.CloseOnAuthenticationExpiration = true);
            app.MapHub<AuditTrailHub>(ApiRoutes.AuditTrail.Live, options => options.CloseOnAuthenticationExpiration = true);
            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode()
                .AddInteractiveWebAssemblyRenderMode()
                .AddAdditionalAssemblies(additionalAssemblies);

            return app;
        }

        public WebApplication MapServiceWorker()
        {
            app.MapGet("/service-worker.js", async (HttpContext context, IWebHostEnvironment env) =>
            {
                var filePath = Path.Combine(env.WebRootPath, "service-worker.template.js");
                if (!File.Exists(filePath))
                {
                    return Results.NotFound();
                }

                var content = await File.ReadAllTextAsync(filePath);
                var assemblyPath = typeof(Program).Assembly.Location;

                var manifestPath = Path.ChangeExtension(assemblyPath, ".staticwebassets.endpoints.json");
                if (!File.Exists(manifestPath))
                    return Results.Problem("Static web asset manifest is unavailable.");
                using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, context.RequestAborted));
                var assets = OfflineAssetRoutes(manifest.RootElement);
                var mode = app.Configuration["Features:Offline:Mode"] ?? "ReadOnly";
                var assetJson = JsonSerializer.Serialize(assets);
                var buildId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    typeof(Program).Assembly.ManifestModule.ModuleVersionId + content + assetJson + mode +
                    app.Configuration["Features:Offline:MaxAgeHours"] + app.Configuration["Features:Offline:MaxCacheSizeMB"] +
                    app.Configuration["Features:Offline:HealthCheckIntervalSeconds"])))[..24];
                content = content.Replace("__BUILD_ID__", buildId)
                    .Replace("__PRECACHE_ASSETS__", assetJson)
                    .Replace("__OFFLINE_MODE__", JsonSerializer.Serialize(mode));

                context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
                return Results.Text(content, "application/javascript");
            });

            return app;
        }
    }

    private static Dictionary<string, string> OfflineAssetRoutes(JsonElement manifest)
    {
        // Use build metadata, not an incomplete browser performance log. Keep both
        // logical and fingerprinted URLs, but download each physical asset once.
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".wasm", ".js", ".mjs", ".dat", ".json", ".css", ".woff2", ".woff", ".ttf", ".otf", ".png", ".svg", ".ico", ".webp", ".jpg", ".jpeg", ".gif", ".avif" };
        var routes = manifest.GetProperty("Endpoints").EnumerateArray()
            .Where(e => e.GetProperty("Selectors").GetArrayLength() == 0)
            .Select(e => new
            {
                Route = e.GetProperty("Route").GetString()!,
                File = e.GetProperty("AssetFile").GetString()!,
                Fingerprinted = e.GetProperty("EndpointProperties").EnumerateArray()
                    .Any(p => p.GetProperty("Name").GetString() == "fingerprint")
            })
            .Where(e => (extensions.Contains(Path.GetExtension(e.Route)) || IsFrameworkAsset(e.Route)) &&
                !e.Route.StartsWith("service-worker", StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.File, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in routes)
        {
            var canonical = group.OrderByDescending(e => e.Fingerprinted)
                .ThenByDescending(e => e.Route.Length).First().Route;
            foreach (var item in group)
                result["/" + item.Route] = "/" + canonical;
        }
        return result;
    }

    // The SDK controls the WASM boot resource set, not our public-file extension
    // allowlist. In Debug it includes PDBs; future SDKs may add more formats.
    // Negotiated compressed variants are already served by the original URL.
    private static bool IsFrameworkAsset(string route) =>
        route.StartsWith("_framework/", StringComparison.OrdinalIgnoreCase) &&
        !route.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) &&
        !route.EndsWith(".br", StringComparison.OrdinalIgnoreCase);
}
