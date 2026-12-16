using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components.Authorization;
using Mkx.Templates.Client.Services;

namespace Mkx.Templates.Client.Layout;

public partial class MainLayout : IAsyncDisposable
{
#if (IncludeSample)
    private static bool IncludesSample => true;
#else
    private static bool IncludesSample => false;
#endif
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private ILogger<MainLayout> Logger { get; set; } = default!;
    [Inject] private BrowserPushService BrowserPush { get; set; } = default!;
    [CascadingParameter] private Task<AuthenticationState>? AuthenticationStateTask { get; set; }
    private bool _mobileMenuOpen, _notificationsOpen, _disposed;
    private ElementReference _sidebar;
    private IJSObjectReference? _module, _menu;

    protected override void OnInitialized()
    {
        Navigation.LocationChanged += LocationChanged;
    }
    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (_disposed) return;
        _mobileMenuOpen = false;
        _notificationsOpen = false;
        InvokeAsync(StateHasChanged);
    }
    private void OpenMenu() { _notificationsOpen = false; _mobileMenuOpen = true; }
    private void CloseMenu() => _mobileMenuOpen = false;
    private void OpenNotifications() { _mobileMenuOpen = false; _notificationsOpen = true; }
    private void MenuKeyDown(KeyboardEventArgs args) { if (args.Key == "Escape") CloseMenu(); }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed) return;
        if (firstRender)
        {
            if (Services.GetService(typeof(ConnectivityService)) is ConnectivityService connectivity) await connectivity.StartAsync();
            if (_disposed) return;
            try
            {
                var module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/navigation.js");
                if (_disposed) { await DisposeReferenceAsync(module); return; }
                _module = module;
                var menu = await module.InvokeAsync<IJSObjectReference>("bind", _sidebar);
                if (_disposed) { await DisposeReferenceAsync(menu, binding: true); return; }
                _menu = menu;
            }
            catch (JSException ex)
            {
                Logger.LogWarning(ex, "Navigation enhancements are unavailable; the native navigation remains usable.");
            }
            catch (JSDisconnectedException) { return; }
            catch (ObjectDisposedException) when (_disposed) { return; }
            try
            {
                if (AuthenticationStateTask is not null &&
                    (await AuthenticationStateTask).User.Identity?.IsAuthenticated == true && !_disposed)
                    await BrowserPush.RestoreGrantedAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or JSException or JSDisconnectedException)
            {
                // Push is optional: registration must never interrupt layout rendering.
            }
        }
        if (!_disposed && _menu is { } current)
        {
            try { await current.InvokeVoidAsync("update", _mobileMenuOpen); }
            catch (JSException ex) { Logger.LogWarning(ex, "Unable to synchronize mobile navigation focus."); }
            catch (JSDisconnectedException) { }
            catch (ObjectDisposedException) when (_disposed) { }
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Navigation.LocationChanged -= LocationChanged;
        var menu = _menu;
        var module = _module;
        _menu = null;
        _module = null;
        if (menu is not null) await DisposeReferenceAsync(menu, binding: true);
        if (module is not null) await DisposeReferenceAsync(module);
    }

    private static async ValueTask DisposeReferenceAsync(IJSObjectReference value, bool binding = false)
    {
        if (binding)
        {
            try { await value.InvokeVoidAsync("dispose"); }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException) { }
        }
        try { await value.DisposeAsync(); }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException) { }
    }
}
