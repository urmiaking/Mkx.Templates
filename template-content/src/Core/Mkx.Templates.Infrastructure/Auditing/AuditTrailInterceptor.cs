using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Mkx.Templates.Domain.Auditing;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Sdk.Shared.Extensions;
using Mkx.Templates.Sdk.Server.Shared.Extensions;

namespace Mkx.Templates.Infrastructure.Auditing;

/// <summary>One instance per context. Audit rows participate in the same SaveChanges transaction.</summary>
internal sealed class AuditTrailInterceptor(IHttpContextAccessor? accessor, AuditTrailOptions options, AuditCommitInterceptor? commit) : SaveChangesInterceptor
{
    private readonly List<AuditLog> pending = [];
    private bool stagedEvents;

    private void Prepare(DbContext? context)
    {
        if (context is null) return;
        Clear(context);
        context.ChangeTracker.DetectChanges();
        var auditEntries = context.ChangeTracker.Entries<AuditLog>().ToArray();
        if (auditEntries.Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Audit logs are append-only.");
        stagedEvents = auditEntries.Any(x => x.State == EntityState.Added);
        if (!options.Enabled) return;
        var entries = context.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        foreach (var entry in entries)
        {
            var allowed = AllowedProperties(entry.Metadata.ClrType);
            if (allowed is null) continue;
            var changes = new List<AuditChange>();
            foreach (var property in entry.Properties)
            {
                if (!allowed.Contains(property.Metadata.Name) || property.Metadata.PropertyInfo?.IsDefined(typeof(AuditIgnoreAttribute)) == true) continue;
                if (entry.State == EntityState.Modified && !property.IsModified) continue;
                var before = entry.State == EntityState.Added ? null : Format(property, property.OriginalValue, false);
                var after = entry.State == EntityState.Deleted ? null : Format(property, property.CurrentValue, true);
                if (entry.State == EntityState.Modified && string.Equals(before, after, StringComparison.Ordinal)) continue;
                changes.Add(new(property.Metadata.Name, before, after));
            }
            if (entry.State == EntityState.Modified && changes.Count == 0) continue;
            var action = entry.State switch { EntityState.Added => "Create", EntityState.Deleted => "Delete", _ => "Update" };
            var log = AuditLogFactory.Create(accessor?.HttpContext, options, entry.Metadata.ClrType.Name, EntityKey(entry), action, changes);
            pending.Add(log);
            context.Set<AuditLog>().Add(log);
        }
    }

    private static IReadOnlyCollection<string>? AllowedProperties(Type type)
    {
        if (type == typeof(AppUser)) return ["Name", "UserName", "EmailConfirmed", "PhoneNumberConfirmed", "LockoutEnd", "LockoutEnabled", "TwoFactorEnabled"];
        if (type == typeof(AppRole)) return ["Name"];
        if (type == typeof(AppUserRole)) return ["UserId", "RoleId"];
        if (type == typeof(AppUserClaim)) return ["UserId", "ClaimType"];
        if (type == typeof(AppRoleClaim)) return ["RoleId", "ClaimType"];
        return type.GetCustomAttribute<AuditableAttribute>(inherit: true)?.Properties;
    }

    private static string? EntityKey(EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey();
        if (key is null) return null;
        var parts = key.Properties.Select(p => entry.Property(p.Name)).ToArray();
        if (parts.Any(p => p.IsTemporary))
        {
            // Store-generated identifiers cannot be known before the atomic save.
            // Identity claims still have their owner and claim type in ChangesJson.
            return null;
        }
        return string.Join(" / ", parts.Select(p => Format(p, entry.State == EntityState.Deleted ? p.OriginalValue : p.CurrentValue, false)));
    }

    private static string? Format(PropertyEntry property, object? value, bool normalize)
    {
        if (value is null) return null;
        var converter = property.Metadata.GetTypeMapping().Converter;
        if (converter is not null) value = converter.ConvertToProvider(value);
        return value switch
        {
            null => null,
            string s => normalize ? s.ToPersianChars().ToEnglishNumericsChars().Trim() : s,
            DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
            Guid g => g.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => JsonSerializer.Serialize(value)
        };
    }

    private void Clear(DbContext? context)
    {
        if (context is not null)
            foreach (var row in pending) context.Entry(row).State = EntityState.Detached;
        pending.Clear();
        stagedEvents = false;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Prepare(eventData.Context);
        return result;
    }
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Prepare(eventData.Context);
        return ValueTask.FromResult(result);
    }
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        var auditCount = pending.Count;
        var hasEvents = stagedEvents || auditCount > 0;
        Clear(eventData.Context);
        if (hasEvents && result > 0 && eventData.Context is { } context) commit?.AuditSaved(context);
        return result - auditCount;
    }
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(SavedChanges(eventData, result));
    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Clear(eventData.Context);
    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    { Clear(eventData.Context); return Task.CompletedTask; }
    public override void SaveChangesCanceled(DbContextEventData eventData) => Clear(eventData.Context);
    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    { Clear(eventData.Context); return Task.CompletedTask; }
}
