using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Mkx.Templates.Domain.Auditing;

namespace Mkx.Templates.Infrastructure.Auditing;

internal static class AuditLogFactory
{
    internal static AuditLog Create(HttpContext? context, AuditTrailOptions options, string entity, string? id, string action, IReadOnlyList<AuditChange> changes)
    {
        var user = context?.User;
        var authenticated = user?.Identity?.IsAuthenticated == true;
        return new AuditLog
        {
            ActorId = authenticated ? Limit(user!.FindFirstValue(ClaimTypes.NameIdentifier), 256) : null,
            ActorName = authenticated ? Limit(user!.Identity!.Name, 256) : null,
            ActorFullName = authenticated ? Limit(user!.FindFirstValue(ClaimTypes.GivenName), 256) : null,
            Source = context is null ? "System" : context.Request.Path.StartsWithSegments("/api") ? "API" : "Web",
            CorrelationId = Limit(context?.TraceIdentifier, 128),
            IpAddress = options.CaptureIpAddress ? Limit(context?.Connection.RemoteIpAddress?.ToString(), 64) : null,
            EntityName = Limit(entity, 256)!,
            EntityId = Limit(id, 512),
            Action = action,
            ChangeCount = changes.Count,
            ChangesJson = JsonSerializer.Serialize(changes)
        };
    }

    private static string? Limit(string? value, int length) => value is null || value.Length <= length ? value : value[..length];
}
