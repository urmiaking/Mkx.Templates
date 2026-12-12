using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Mkx.Templates.Shared.Routes;
using Mkx.Templates.Client.Services;

namespace Mkx.Templates.Client.Common;

public sealed class PersistentAuthenticationStateProvider : AuthenticationStateProvider, IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Task _refreshLoop;
    private AuthenticationState _current = new(new ClaimsPrincipal(new ClaimsIdentity()));
    private Task<AuthenticationState> _stateTask;
    public bool HasConnectionError { get; private set; }
    public bool IsOfflineIdentity { get; private set; }
    private readonly ConnectivityService? _connectivity;

    public PersistentAuthenticationStateProvider(PersistentComponentState state, HttpClient client, JsonSerializerOptions jsonOptions, ConnectivityService? connectivity = null)
    {
        _client = client;
        _jsonOptions = jsonOptions;
        _connectivity = connectivity;
        if (_connectivity is not null)
        {
            _connectivity.ConnectivityChanged += OnConnectivityChanged;
            _connectivity.IdentityRefreshRequested += OnIdentityRefreshRequested;
        }
        // A hydrated UI principal does not establish the browser cache's verified
        // identity. Always run the auth-state handshake before protected reads.
        if (state.TryTakeFromJson<UserInfo>(nameof(UserInfo), out var userInfo) && userInfo is not null)
            _current = CreateState(userInfo);
        _stateTask = FetchAsync(_lifetime.Token);
        _refreshLoop = RefreshLoopAsync();
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => _stateTask;

    public async Task RefreshAsync()
    {
        await _stateTask;
        await FetchAsync(_lifetime.Token, notify: true);
    }

    private async Task<AuthenticationState> FetchAsync(CancellationToken token, bool notify = false)
    {
        await _gate.WaitAsync(token);
        try
        {
            var previous = _current;
            var hadConnectionError = HasConnectionError;
            var wasOfflineIdentity = IsOfflineIdentity;
            try
            {
                using var response = await _client.GetAsync(ApiUrls.Accounts.AuthState(), token);
                AuthenticationState next;
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
                    response.Headers.Contains("X-Mkx-Offline-Identity"))
                    next = new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
                else
                {
                    response.EnsureSuccessStatusCode();
                    var info = await response.Content.ReadFromJsonAsync<UserInfo>(_jsonOptions, token)
                        ?? throw new JsonException("Missing authentication state.");
                    next = CreateState(info);
                }
                if (!SamePrincipal(_current, next)) _current = next;
                IsOfflineIdentity = response.Headers.Contains("X-Mkx-Offline");
                HasConnectionError = IsOfflineIdentity || response.Headers.Contains("X-Mkx-Offline-Identity");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                HasConnectionError = true; // Retain the last known principal; network failure is not logout.
                IsOfflineIdentity = _current.User.Identity?.IsAuthenticated == true;
            }
            if (notify && (!ReferenceEquals(previous, _current) || hadConnectionError != HasConnectionError || wasOfflineIdentity != IsOfflineIdentity))
            {
                _stateTask = Task.FromResult(_current);
                NotifyAuthenticationStateChanged(_stateTask);
            }
            return _current;
        }
        finally { _gate.Release(); }
    }

    private static bool SamePrincipal(AuthenticationState left, AuthenticationState right) =>
        left.User.Identity?.IsAuthenticated == right.User.Identity?.IsAuthenticated &&
        left.User.Claims.Select(claim => (claim.Type, claim.Value)).OrderBy(claim => claim.Type, StringComparer.Ordinal)
            .ThenBy(claim => claim.Value, StringComparer.Ordinal).SequenceEqual(
                right.User.Claims.Select(claim => (claim.Type, claim.Value)).OrderBy(claim => claim.Type, StringComparer.Ordinal)
                    .ThenBy(claim => claim.Value, StringComparer.Ordinal));

    private static AuthenticationState CreateState(UserInfo info) => new(new ClaimsPrincipal(
        info.UserClaims.Count > 0 ? new ClaimsIdentity(info.Claims, nameof(PersistentAuthenticationStateProvider)) : new ClaimsIdentity()));

    private void OnConnectivityChanged()
    {
        if (_connectivity?.IsOnline == true) _ = RefreshOnReconnectAsync();
    }

    private void OnIdentityRefreshRequested() => _ = RefreshOnReconnectAsync();

    private async Task RefreshOnReconnectAsync()
    {
        try { await RefreshAsync(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private async Task RefreshLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token)) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connectivity is not null)
        {
            _connectivity.ConnectivityChanged -= OnConnectivityChanged;
            _connectivity.IdentityRefreshRequested -= OnIdentityRefreshRequested;
        }
        await _lifetime.CancelAsync();
        try { await _stateTask; } catch (OperationCanceledException) { }
        await _refreshLoop;
        _lifetime.Dispose();
    }
}
