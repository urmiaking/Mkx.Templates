using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Mkx.Templates.Server.Hubs;
using Mkx.Templates.Shared.Routes;
using Serilog.Debugging;

namespace Mkx.Templates.Server.Services;

public sealed class SystemLogFeed(IHubContext<SystemLogHub> hub) : BackgroundService
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    public void NotifyPersisted() => _changes.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _changes.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await hub.Clients.All.SendAsync(ApiRoutes.Logs.LogsChanged, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                SelfLog.WriteLine("Unable to notify log viewers: {0}", ex);
            }
        }
    }
}
