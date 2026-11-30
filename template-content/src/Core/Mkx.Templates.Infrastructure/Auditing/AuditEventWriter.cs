using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Mkx.Templates.Domain.Auditing;

namespace Mkx.Templates.Infrastructure.Auditing;

/// <summary>Stages explicit business events in the caller's unit of work. Use only non-secret metadata.</summary>
public sealed class AuditEventWriter(AppDbContext database, IHttpContextAccessor accessor, IOptions<AuditTrailOptions> options)
{
    public void Stage(string entityName, string? entityId, string action, params AuditChange[] changes)
    {
        if (!options.Value.Enabled) return;
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (action.Length > 32) throw new ArgumentException("Audit action is too long.", nameof(action));
        database.AuditLogs.Add(AuditLogFactory.Create(accessor.HttpContext, options.Value, entityName, entityId, action, changes));
    }
}
