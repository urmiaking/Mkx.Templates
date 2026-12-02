namespace Mkx.Templates.Shared.DTOs.Auditing;

public sealed record AuditFilter(int Skip = 0, int Take = 25, string? Search = null, string? Action = null,
    DateTime? FromUtc = null, DateTime? ToUtc = null);

public sealed record AuditSummary(Guid Id, DateTime OccurredUtc, string? ActorId, string? ActorName,
    string Source, string EntityName, string? EntityId, string Action, int ChangeCount, string? ActorFullName = null);

public sealed record AuditActionCount(string Action, int Count);

public sealed record AuditWindow(IReadOnlyList<AuditSummary> Entries, IReadOnlyList<AuditActionCount> Actions);

public sealed record AuditFieldChange(string Property, string? OldValue, string? NewValue);

public sealed record AuditDetail(AuditSummary Summary, string? CorrelationId, string? IpAddress, IReadOnlyList<AuditFieldChange> Changes);
