using Microsoft.AspNetCore.SignalR;
using Mkx.Templates.Infrastructure.Auditing;
using Mkx.Templates.Server.Hubs;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Server.Services;

internal sealed class AuditTrailFeed(IHubContext<AuditTrailHub> hub)
    : LiveChangeFeed<AuditTrailHub>(hub, ApiRoutes.AuditTrail.AuditChanged), IAuditChangeNotifier
{
    public void NotifyCommitted() => NotifyChanged();
}
