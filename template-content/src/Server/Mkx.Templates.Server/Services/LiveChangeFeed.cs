using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Serilog.Debugging;

namespace Mkx.Templates.Server.Services;

internal abstract class LiveChangeFeed<THub>(IHubContext<THub> hub, string message) : BackgroundService where THub : Hub
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    protected void NotifyChanged() => _changes.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var _ in _changes.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await hub.Clients.All.SendAsync(message, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                SelfLog.WriteLine("Unable to publish live change {0}: {1}", message, ex);
            }
        }
    }
}
