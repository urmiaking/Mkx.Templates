using System.Security.Cryptography;
using System.Text.Json;

namespace Mkx.Templates.Server.Offline;

/// <summary>Explicit permission to retain a successful read for offline display. Never authorizes the request.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OfflineCacheAttribute(string group, int maxAgeMinutes = 1440) : Attribute
{
    public string Group { get; } = group;
    public int MaxAgeMinutes { get; } = maxAgeMinutes;
    public string? ExcludeWhenQueryTrue { get; set; }
}

public static class OfflineCacheHeaders
{
    public const string Policy = "X-Mkx-Offline-Policy";
    public const string Scope = "X-Mkx-Offline-Scope";

    public static async Task ApplyAsync(HttpContext context, RequestDelegate next)
    {
        var config = context.RequestServices.GetRequiredService<IConfiguration>();
        if ((config["Features:Offline:Mode"] ?? "ReadOnly") == "ReadOnly" && config.GetValue<bool>("Features:Pwa") &&
            HttpMethods.IsGet(context.Request.Method) && context.User.Identity?.IsAuthenticated == true)
        {
            var policy = context.GetEndpoint()?.Metadata.GetMetadata<OfflineCacheAttribute>();
            if (policy?.ExcludeWhenQueryTrue is { } query &&
                context.Request.Query.TryGetValue(query, out var values) &&
                values.Any(value => !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))) policy = null;
            var auth = context.Request.Path.Equals("/api/Account/auth-state", StringComparison.OrdinalIgnoreCase);
            if (policy is not null || auth)
            {
                // The digest binds a cached response to the exact authenticated request.
                // It is neither a credential nor a replacement for authorization.
                var claims = context.User.Claims.Select(c => new[] { c.Type, c.Value })
                    .OrderBy(c => c[0], StringComparer.Ordinal).ThenBy(c => c[1], StringComparer.Ordinal);
                var scope = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(claims)));
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode == StatusCodes.Status200OK &&
                        context.Response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        context.Response.Headers[Scope] = scope;
                        if (policy is not null)
                            context.Response.Headers[Policy] = $"{policy.Group};{policy.MaxAgeMinutes}";
                    }
                    return Task.CompletedTask;
                });
            }
        }
        await next(context);
    }
}
