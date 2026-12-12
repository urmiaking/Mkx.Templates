using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mkx.Templates.Server.Offline;
using Mkx.Templates.Shared.Authorization;

namespace Mkx.Templates.Tests;

public sealed class OfflinePolicyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task IdentityScopeIsBoundToClaimsAndSensitiveReadsNeverOptIn()
    {
        using var host = new TestHost();
        using var authorized = host.Client(AppPolicies.Users.View);
        using var differentScope = host.Client(AppPolicies.Users.Manage);
        using var anonymous = host.Client();
        using var auth = await authorized.GetAsync("/api/Account/auth-state", Token);
        Assert.Equal(HttpStatusCode.OK, auth.StatusCode);
        var scope = Assert.Single(auth.Headers.GetValues(OfflineCacheHeaders.Scope));
        Assert.Matches("^[A-F0-9]{64}$", scope);
        Assert.False(auth.Headers.Contains(OfflineCacheHeaders.Policy));
        using var changed = await differentScope.GetAsync("/api/Account/auth-state", Token);
        Assert.NotEqual(scope, Assert.Single(changed.Headers.GetValues(OfflineCacheHeaders.Scope)));
        using var guest = await anonymous.GetAsync("/api/Account/auth-state", Token);
        Assert.False(guest.Headers.Contains(OfflineCacheHeaders.Scope));
        using var token = await authorized.GetAsync("/api/Account/antiforgery", Token);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.False(token.Headers.Contains(OfflineCacheHeaders.Policy));
        Assert.False(token.Headers.Contains(OfflineCacheHeaders.Scope));
        host.Services.GetRequiredService<IConfiguration>()["Features:Offline:Mode"] = "ShellOnly";
        using var shellOnly = await authorized.GetAsync("/api/Account/auth-state", Token);
        Assert.False(shellOnly.Headers.Contains(OfflineCacheHeaders.Scope));
    }

#if (IncludeSample)
    [Fact]
    public async Task OnlyAuthorizedSampleReadsAdvertiseCachePolicy()
    {
        using var host = new TestHost();
        using var allowed = host.Client(AppPolicies.SampleItems.View);
        using var denied = host.Client("Authenticated");
        using var anonymous = host.Client();
        using var auth = await allowed.GetAsync("/api/Account/auth-state", Token);
        var scope = Assert.Single(auth.Headers.GetValues(OfflineCacheHeaders.Scope));
        const string path = "/api/sample-items?Skip=0&Take=25";
        using var list = await allowed.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("SampleItems;1440", Assert.Single(list.Headers.GetValues(OfflineCacheHeaders.Policy)));
        Assert.Equal(scope, Assert.Single(list.Headers.GetValues(OfflineCacheHeaders.Scope)));
        Assert.True(list.Headers.CacheControl?.NoStore);
        using var forbidden = await denied.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.False(forbidden.Headers.Contains(OfflineCacheHeaders.Policy));
        using var unauthenticated = await anonymous.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.False(unauthenticated.Headers.Contains(OfflineCacheHeaders.Policy));
        host.Services.GetRequiredService<IConfiguration>()["Features:Offline:Mode"] = "ShellOnly";
        using var shellOnly = await allowed.GetAsync(path, Token);
        Assert.Equal(HttpStatusCode.OK, shellOnly.StatusCode);
        Assert.False(shellOnly.Headers.Contains(OfflineCacheHeaders.Policy));
    }
#endif

    [Fact]
    public async Task AnonymousShellUsesGeneratedClaimPrefixAndOptionalPrefetch()
    {
        using var host = new TestHost();
        using var client = host.Client();
        var shell = await client.GetStringAsync("/offline-app-shell", Token);
        Assert.Contains("<!--Blazor:", shell);
        Assert.Contains("data-mkx-offline-claim-prefix=\"" + nameof(Mkx.Templates) + "-\"", shell);
        Assert.Contains("offline-config", shell);
        Assert.Contains("offline-store", shell);
        Assert.Contains("offline-client", shell);
#if (IncludeSample)
        Assert.Contains("data-mkx-offline-sample-prefetch=\"/api/sample-items?", shell);
#else
        Assert.DoesNotContain("/api/sample-items?", shell);
#endif
    }

    [Fact]
    public async Task WorkerIncludesEveryUncompressedFrameworkEndpoint()
    {
        using var host = new TestHost();
        using var client = host.Client();
        var worker = await client.GetStringAsync("/service-worker.js", Token);
        var match = Regex.Match(worker, @"(?m)^const RAW_ASSETS = (.*);\r?$");
        Assert.True(match.Success);
        var assets = JsonSerializer.Deserialize<Dictionary<string, string>>(match.Groups[1].Value)!;
        var manifestPath = Path.ChangeExtension(typeof(Program).Assembly.Location, ".staticwebassets.endpoints.json");
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, Token));
        var framework = manifest.RootElement.GetProperty("Endpoints").EnumerateArray()
            .Where(e => e.GetProperty("Selectors").GetArrayLength() == 0)
            .Select(e => e.GetProperty("Route").GetString()!)
            .Where(r => r.StartsWith("_framework/") && !r.EndsWith(".gz") && !r.EndsWith(".br"))
            .ToArray();
        Assert.NotEmpty(framework);
        Assert.All(framework, route => Assert.Contains("/" + route, assets.Keys));
        var symbols = framework.Where(r => r.EndsWith(".pdb")).ToArray();
#if DEBUG
        Assert.NotEmpty(symbols);
#endif
        foreach (var route in symbols)
        {
            var canonical = assets["/" + route];
            Assert.EndsWith(".pdb", canonical);
            Assert.Equal(canonical, assets[canonical]);
        }
        Assert.DoesNotContain(assets.Keys, key => key.StartsWith("/api/", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("const CACHE_PREFIX = 'Mkx.Templates-static-';", worker);
    }
}
