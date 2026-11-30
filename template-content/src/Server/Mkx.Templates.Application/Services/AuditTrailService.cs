using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mkx.Templates.Domain.Auditing;
using Mkx.Templates.Infrastructure;
using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Sdk.Server.Shared.Exceptions;
using Mkx.Templates.Sdk.Shared.Attributes;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Auditing;

namespace Mkx.Templates.Application.Services;

[ScopedService]
internal sealed class AuditTrailService(AppDbContext database) : IAuditTrailService
{
    public async Task<PagedList<AuditSummary>> GetAllAsync(AuditFilter filter, CancellationToken cancellationToken = default)
    {
        var skip = Math.Max(0, filter.Skip);
        var take = Math.Clamp(filter.Take, 1, 100);
        var query = database.AuditLogs.AsNoTracking();
        if (filter.Action == "Event") query = query.Where(x => x.Action != "Create" && x.Action != "Update" && x.Action != "Delete");
        else if (!string.IsNullOrWhiteSpace(filter.Action)) query = query.Where(x => x.Action == filter.Action);
        if (filter.FromUtc is { } from) query = query.Where(x => x.OccurredUtc >= from);
        if (filter.ToUtc is { } to) query = query.Where(x => x.OccurredUtc < to);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            search = search[..Math.Min(search.Length, 200)];
            query = query.Where(x => x.EntityName.Contains(search) || (x.EntityId != null && x.EntityId.Contains(search)) ||
                (x.ActorName != null && x.ActorName.Contains(search)) || (x.ActorId != null && x.ActorId.Contains(search)) ||
                (x.ActorFullName != null && x.ActorFullName.Contains(search)) || (x.ActorFullName == null && x.ActorId != null &&
                    database.Users.Any(u => u.Id.ToString().ToUpper() == x.ActorId.ToUpper() && u.Name.Contains(search))));
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(x => x.OccurredUtc).ThenByDescending(x => x.Id).Skip(skip).Take(take)
            .Select(x => new AuditSummary(x.Id, x.OccurredUtc, x.ActorId, x.ActorName, x.Source, x.EntityName, x.EntityId, x.Action, x.ChangeCount,
                x.ActorFullName ?? (x.ActorId == null ? null : database.Users.Where(u => u.Id.ToString().ToUpper() == x.ActorId.ToUpper()).Select(u => u.Name).FirstOrDefault())))
            .ToListAsync(cancellationToken);
        return new() { Total = total, Skip = skip, Take = take, Data = rows };
    }

    public async Task<AuditDetail> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await database.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new NotFoundException("Audit event not found.");
        var fullName = row.ActorFullName;
        if (fullName is null && Guid.TryParse(row.ActorId, out var actorId))
            fullName = await database.Users.Where(u => u.Id == actorId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken);
        var summary = new AuditSummary(row.Id, row.OccurredUtc, row.ActorId, row.ActorName, row.Source, row.EntityName, row.EntityId, row.Action, row.ChangeCount, fullName);
        var changes = JsonSerializer.Deserialize<List<AuditChange>>(row.ChangesJson) ?? [];
        return new(summary, row.CorrelationId, row.IpAddress, changes.Select(x => new AuditFieldChange(x.Property, x.OldValue, x.NewValue)).ToArray());
    }
}
