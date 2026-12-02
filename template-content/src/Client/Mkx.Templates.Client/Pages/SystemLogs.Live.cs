using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Client.Pages;

public partial class SystemLogs
{
    private HubConnection? _liveConnection;
    private bool _liveConnected, _liveRetrying, _liveDenied;
    private bool _refreshingLive, _pendingLiveRefresh;

    private string LiveLabel => _liveConnected ? "دریافت زنده"
        : _liveDenied ? "دریافت زنده در دسترس نیست"
        : _liveRetrying ? "در حال اتصال مجدد" : "در حال اتصال";

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || IsDisposed) return Task.CompletedTask;

        var token = CancellationToken;
        var connection = new HubConnectionBuilder()
            .WithUrl(Navigation.ToAbsoluteUri(ApiRoutes.Logs.Live))
            .WithAutomaticReconnect()
            .Build();
        _liveConnection = connection;
        connection.On(ApiRoutes.Logs.LogsChanged, () => InvokeAsync(ReloadAsync));
        connection.Reconnecting += _ => InvokeAsync(MarkReconnecting);
        connection.Reconnected += _ => InvokeAsync(MarkConnectedAsync);
        connection.Closed += _ => InvokeAsync(() => ReconnectAsync(connection, token));
        return ConnectAsync(connection, token);
    }

    private Task ReconnectAsync(HubConnection connection, CancellationToken token)
    {
        MarkReconnecting();
        return ConnectAsync(connection, token);
    }

    private async Task ConnectAsync(HubConnection connection, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await connection.StartAsync(token);
                    await MarkConnectedAsync();
                    return;
                }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _liveDenied = true;
                    StateHasChanged();
                    return;
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
                {
                    MarkReconnecting();
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void MarkReconnecting()
    {
        if (IsDisposed) return;
        _liveConnected = false;
        _liveRetrying = true;
        StateHasChanged();
    }

    private Task MarkConnectedAsync()
    {
        if (IsDisposed) return Task.CompletedTask;
        _liveConnected = true;
        _liveRetrying = false;
        StateHasChanged();
        return ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (IsDisposed || _storeEnabled == false || _listError) return;
        _pendingLiveRefresh = true;
        if (_refreshingLive) return;

        _refreshingLive = true;
        try
        {
            while (_pendingLiveRefresh && !IsDisposed && !_listError && _storeEnabled != false)
            {
                // Coalesce bursts and let the current virtualized query finish before refreshing.
                // RefreshDataAsync cancels an outstanding provider request.
                await Task.Delay(350, CancellationToken);
                if (IsDisposed || _listError || _storeEnabled == false) break;
                if (_activeListLoads != 0) continue;

                _pendingLiveRefresh = false;
                if (_virtualList is not null) await _virtualList.RefreshDataAsync();
                if (!IsDisposed) StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested) { }
        finally
        {
            _pendingLiveRefresh = false;
            _refreshingLive = false;
        }
    }
}
