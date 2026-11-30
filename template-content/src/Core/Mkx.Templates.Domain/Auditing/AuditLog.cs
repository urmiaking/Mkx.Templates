namespace Mkx.Templates.Domain.Auditing;

public sealed class AuditLog
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTime OccurredUtc { get; init; } = DateTime.UtcNow;
    public string? ActorId { get; init; }
    public string? ActorName { get; init; }
    public string? ActorFullName { get; init; }
    public string Source { get; init; } = "System";
    public string? CorrelationId { get; init; }
    public string? IpAddress { get; init; }
    public string EntityName { get; init; } = "";
    public string? EntityId { get; init; }
    public string Action { get; init; } = "";
    public string ChangesJson { get; init; } = "[]";
    public int ChangeCount { get; init; }
}

public sealed record AuditChange(string Property, string? OldValue, string? NewValue);
