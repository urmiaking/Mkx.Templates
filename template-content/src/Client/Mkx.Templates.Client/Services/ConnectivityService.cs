using Microsoft.JSInterop;

namespace Mkx.Templates.Client.Services;

public enum ConnectivityState { Unknown, Online, Offline }

public interface IConnectivityService
{
    ConnectivityState State { get; }
    bool IsOnline { get; }
    event Action? ConnectivityChanged;
    Task<ConnectivityState> CheckConnectionAsync();
}

public sealed class ConnectivityService(IJSRuntime js) : IConnectivityService, IAsyncDisposable
{
    private DotNetObjectReference<ConnectivityService>? reference;
    private readonly string subscriptionId = Guid.NewGuid().ToString("N");
    public ConnectivityState State { get; private set; }
    public bool IsOnline => State == ConnectivityState.Online;
    public event Action? ConnectivityChanged;
    internal event Action? IdentityRefreshRequested;
    [JSInvokable] public void RefreshIdentity() => IdentityRefreshRequested?.Invoke();

    public async Task StartAsync()
    {
        if (reference is not null) return;
        reference = DotNetObjectReference.Create(this);
        try { ConnectionChanged(await js.InvokeAsync<string>("MkxConnectivity.subscribe", subscriptionId, reference)); }
        catch (JSException) { reference.Dispose(); reference = null; }
    }

    public async Task<ConnectivityState> CheckConnectionAsync()
    {
        try { ConnectionChanged(await js.InvokeAsync<string>("MkxConnectivity.check")); }
        catch (JSException) { ConnectionChanged("unknown"); }
        return State;
    }

    [JSInvokable]
    public void ConnectionChanged(string value)
    {
        var next = value switch { "online" => ConnectivityState.Online, "offline" => ConnectivityState.Offline, _ => ConnectivityState.Unknown };
        if (next == State) return;
        State = next;
        ConnectivityChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (reference is null) return;
        try { await js.InvokeVoidAsync("MkxConnectivity.unsubscribe", subscriptionId); }
        catch (JSException) { }
        finally { reference.Dispose(); reference = null; }
    }
}
