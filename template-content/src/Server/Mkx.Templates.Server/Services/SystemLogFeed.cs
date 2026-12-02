using Microsoft.AspNetCore.SignalR;
using Mkx.Templates.Server.Hubs;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Server.Services;

internal sealed class SystemLogFeed(IHubContext<SystemLogHub> hub)
    : LiveChangeFeed<SystemLogHub>(hub, ApiRoutes.Logs.LogsChanged)
{
    public void NotifyPersisted() => NotifyChanged();
}
