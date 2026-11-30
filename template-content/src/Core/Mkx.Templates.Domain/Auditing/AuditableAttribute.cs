namespace Mkx.Templates.Domain.Auditing;

/// <summary>Explicitly allowlists scalar properties for audit capture. Never include secrets.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class AuditableAttribute(params string[] properties) : Attribute
{
    public IReadOnlyList<string> Properties { get; } = properties;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditIgnoreAttribute : Attribute;
