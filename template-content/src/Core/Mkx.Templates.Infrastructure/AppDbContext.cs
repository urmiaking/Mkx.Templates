using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Domain.Notifications;
using Mkx.Templates.Sdk.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mkx.Templates.Domain.Auditing;
using Mkx.Templates.Infrastructure.Auditing;

namespace Mkx.Templates.Infrastructure;
 
public class AppDbContext : AppDbContextBase<AppUser, AppRole, Guid, AppUserClaim, AppUserRole, AppUserLogin, AppRoleClaim, AppUserToken, AppUserPasskey>
{
    private readonly IServiceProvider serviceProvider;
    public AppDbContext(DbContextOptions<AppDbContext> options, IServiceProvider serviceProvider) : base(options, serviceProvider)
    {
        this.serviceProvider = serviceProvider;
    }

    public DbSet<UserPushSubscription> UserPushSubscriptions => Set<UserPushSubscription>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        var notifier = serviceProvider.GetService<IAuditChangeNotifier>();
        var auditCommit = notifier is null ? null : new AuditCommitInterceptor(notifier);
        optionsBuilder.AddInterceptors(new AuditTrailInterceptor(serviceProvider.GetService<IHttpContextAccessor>(),
            serviceProvider.GetService<IOptions<AuditTrailOptions>>()?.Value ?? new AuditTrailOptions(), auditCommit));
        if (auditCommit is not null) optionsBuilder.AddInterceptors(auditCommit);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        base.OnModelCreating(builder);
    }
}
