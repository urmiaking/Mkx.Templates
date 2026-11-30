using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mkx.Templates.Domain.Auditing;

namespace Mkx.Templates.Infrastructure.Configurations;

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ActorId).HasMaxLength(256);
        builder.Property(x => x.ActorName).HasMaxLength(256);
        builder.Property(x => x.ActorFullName).HasMaxLength(256);
        builder.Property(x => x.Source).HasMaxLength(32).IsRequired();
        builder.Property(x => x.CorrelationId).HasMaxLength(128);
        builder.Property(x => x.IpAddress).HasMaxLength(64);
        builder.Property(x => x.EntityName).HasMaxLength(256).IsRequired();
        builder.Property(x => x.EntityId).HasMaxLength(512);
        builder.Property(x => x.Action).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ChangesJson).IsRequired();
        builder.HasIndex(x => new { x.OccurredUtc, x.Id });
        builder.HasIndex(x => new { x.EntityName, x.OccurredUtc });
        builder.HasIndex(x => new { x.ActorId, x.OccurredUtc });
        builder.HasIndex(x => new { x.Action, x.OccurredUtc });
    }
}
