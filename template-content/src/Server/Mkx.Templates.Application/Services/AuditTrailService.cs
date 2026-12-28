using System.Collections.Concurrent;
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
    private const string SqlServerProviderName = "Microsoft.EntityFrameworkCore.SqlServer";
    internal const int ParameterizedContainsThreshold = 1500;
    private static readonly ConcurrentDictionary<string, bool> CaseInsensitiveActorIdColumns = new(StringComparer.Ordinal);

    public async Task<PagedList<AuditSummary>> GetAllAsync(AuditFilter filter, CancellationToken cancellationToken = default)
    {
        var skip = Math.Max(0, filter.Skip);
        var take = Math.Clamp(filter.Take, 1, 100);
        var query = ByAction(await InRangeAsync(filter, cancellationToken), filter.Action);
        var total = await query.CountAsync(cancellationToken);
        var rows = await ReadRowsAsync(query, skip, take, cancellationToken);
        return new() { Total = total, Skip = skip, Take = take, Data = rows };
    }

    public async Task<AuditWindow> GetWindowAsync(AuditFilter filter, CancellationToken cancellationToken = default)
    {
        var query = await InRangeAsync(filter, cancellationToken);
        var counts = await query.GroupBy(x => x.Action == "Create" || x.Action == "Update" || x.Action == "Delete" ? x.Action : "Event")
            .Select(group => new AuditActionCount(group.Key, group.Count()))
            .ToListAsync(cancellationToken);
        var rows = await ReadRowsAsync(ByAction(query, filter.Action), Math.Max(0, filter.Skip), Math.Clamp(filter.Take, 1, 100), cancellationToken);
        return new(rows, counts);
    }

    private async Task<IQueryable<AuditLog>> InRangeAsync(AuditFilter filter, CancellationToken cancellationToken)
    {
        var query = database.AuditLogs.AsNoTracking();
        if (filter.FromUtc is { } from) query = query.Where(x => x.OccurredUtc >= from);
        if (filter.ToUtc is { } to) query = query.Where(x => x.OccurredUtc < to);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim();
            search = search[..Math.Min(search.Length, 200)];
            var matchingUserIds = await database.Users.AsNoTracking()
                .Where(u => u.Name.Contains(search))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken);

            if (matchingUserIds.Count == 0)
            {
                query = query.Where(x => x.EntityName.Contains(search)
                    || (x.EntityId != null && x.EntityId.Contains(search))
                    || (x.ActorName != null && x.ActorName.Contains(search))
                    || (x.ActorId != null && x.ActorId.Contains(search))
                    || (x.ActorFullName != null && x.ActorFullName.Contains(search)));
            }
            else if (await IsActorIdCaseInsensitiveAsync(cancellationToken))
            {
                var matchingActorIds = matchingUserIds.ConvertAll(static id => id.ToString("D"));
                if (matchingActorIds.Count <= ParameterizedContainsThreshold)
                {
                    query = query.Where(x => x.EntityName.Contains(search)
                        || (x.EntityId != null && x.EntityId.Contains(search))
                        || (x.ActorName != null && x.ActorName.Contains(search))
                        || (x.ActorId != null && x.ActorId.Contains(search))
                        || (x.ActorFullName != null && x.ActorFullName.Contains(search))
                        || (x.ActorFullName == null && x.ActorId != null && matchingActorIds.Contains(x.ActorId)));
                }
                else
                {
                    query = query.Where(x => x.EntityName.Contains(search)
                        || (x.EntityId != null && x.EntityId.Contains(search))
                        || (x.ActorName != null && x.ActorName.Contains(search))
                        || (x.ActorId != null && x.ActorId.Contains(search))
                        || (x.ActorFullName != null && x.ActorFullName.Contains(search))
                        || (x.ActorFullName == null && x.ActorId != null && EF.Parameter(matchingActorIds).Contains(x.ActorId)));
                }
            }
            else
            {
                var matchingActorIds = matchingUserIds.ConvertAll(static id => id.ToString("D").ToUpperInvariant());
                if (matchingActorIds.Count <= ParameterizedContainsThreshold)
                {
                    query = query.Where(x => x.EntityName.Contains(search)
                        || (x.EntityId != null && x.EntityId.Contains(search))
                        || (x.ActorName != null && x.ActorName.Contains(search))
                        || (x.ActorId != null && x.ActorId.Contains(search))
                        || (x.ActorFullName != null && x.ActorFullName.Contains(search))
                        || (x.ActorFullName == null && x.ActorId != null && matchingActorIds.Contains(x.ActorId.ToUpper())));
                }
                else
                {
                    query = query.Where(x => x.EntityName.Contains(search)
                        || (x.EntityId != null && x.EntityId.Contains(search))
                        || (x.ActorName != null && x.ActorName.Contains(search))
                        || (x.ActorId != null && x.ActorId.Contains(search))
                        || (x.ActorFullName != null && x.ActorFullName.Contains(search))
                        || (x.ActorFullName == null && x.ActorId != null && EF.Parameter(matchingActorIds).Contains(x.ActorId.ToUpper())));
                }
            }
        }
        return query;
    }

    private async Task<bool> IsActorIdCaseInsensitiveAsync(CancellationToken cancellationToken)
    {
        if (!string.Equals(database.Database.ProviderName, SqlServerProviderName, StringComparison.Ordinal))
            return false;

        var entityType = database.Model.FindEntityType(typeof(AuditLog));
        var schema = entityType?.GetSchema() ?? "dbo";
        var tableName = entityType?.GetTableName() ?? "AuditLogs";
        var columnName = entityType?.FindProperty(nameof(AuditLog.ActorId))?.GetColumnName() ?? nameof(AuditLog.ActorId);
        var connection = database.Database.GetDbConnection();
        var cacheKey = $"{connection.DataSource}|{connection.Database}|{schema}.{tableName}.{columnName}";

        if (CaseInsensitiveActorIdColumns.TryGetValue(cacheKey, out var cached))
            return cached;

        var collation = await database.Database.SqlQuery<string?>(
            $"SELECT CAST(COLLATION_NAME AS nvarchar(128)) AS [Value] FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = {schema} AND TABLE_NAME = {tableName} AND COLUMN_NAME = {columnName}")
            .FirstOrDefaultAsync(cancellationToken);

        collation ??= await database.Database.SqlQuery<string?>(
            $"SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)) AS [Value]")
            .FirstOrDefaultAsync(cancellationToken);

        var isCaseInsensitive = IsCaseInsensitiveCollation(collation);
        CaseInsensitiveActorIdColumns[cacheKey] = isCaseInsensitive;
        return isCaseInsensitive;
    }

    internal static bool IsCaseInsensitiveCollation(string? collationName)
        => !string.IsNullOrEmpty(collationName)
           && collationName.Contains("_CI_", StringComparison.OrdinalIgnoreCase);

    private static IQueryable<AuditLog> ByAction(IQueryable<AuditLog> query, string? action)
        => action switch
        {
            null or "" => query,
            "Event" => query.Where(x => x.Action != "Create" && x.Action != "Update" && x.Action != "Delete"),
            _ when string.IsNullOrWhiteSpace(action) => query,
            _ => query.Where(x => x.Action == action)
        };

    private async Task<List<AuditSummary>> ReadRowsAsync(IQueryable<AuditLog> query, int skip, int take, CancellationToken cancellationToken)
    {
        var rows = await query.OrderByDescending(x => x.OccurredUtc).ThenByDescending(x => x.Id).Skip(skip).Take(take)
            .Select(x => new AuditSummary(x.Id, x.OccurredUtc, x.ActorId, x.ActorName, x.Source, x.EntityName, x.EntityId, x.Action, x.ChangeCount, x.ActorFullName))
            .ToListAsync(cancellationToken);

        var missingActorIds = new HashSet<Guid>();
        foreach (var row in rows)
        {
            if (row.ActorFullName is null && Guid.TryParse(row.ActorId, out var actorId))
                missingActorIds.Add(actorId);
        }

        if (missingActorIds.Count == 0)
            return rows;

        var actorIdList = missingActorIds.ToList();
        var names = await database.Users.AsNoTracking()
            .Where(u => actorIdList.Contains(u.Id))
            .Select(u => new { u.Id, u.Name })
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        if (names.Count == 0)
            return rows;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.ActorFullName is null && Guid.TryParse(row.ActorId, out var actorId) && names.TryGetValue(actorId, out var fullName))
                rows[i] = row with { ActorFullName = fullName };
        }

        return rows;
    }

    public async Task<AuditDetail> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await database.AuditLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new NotFoundException("Audit event not found.");
        var fullName = row.ActorFullName;
        if (fullName is null && Guid.TryParse(row.ActorId, out var actorId))
            fullName = await database.Users.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken);
        var summary = new AuditSummary(row.Id, row.OccurredUtc, row.ActorId, row.ActorName, row.Source, row.EntityName, row.EntityId, row.Action, row.ChangeCount, fullName);
        var changes = JsonSerializer.Deserialize<List<AuditChange>>(row.ChangesJson) ?? [];
        return new(summary, row.CorrelationId, row.IpAddress, changes.Select(x => new AuditFieldChange(x.Property, x.OldValue, x.NewValue)).ToArray());
    }
}
