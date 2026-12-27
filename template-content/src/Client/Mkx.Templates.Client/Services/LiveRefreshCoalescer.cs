namespace Mkx.Templates.Client.Services;

/// <summary>
/// Reusable client-side SignalR refresh coalescer.
/// Guarantees single-flight execution (no overlapping refreshes), throttles bursts
/// to at most one refresh per <see cref="Interval"/> (default 1 second), and never drops
/// a trailing notification that arrives while a refresh is in flight or within the cooldown window.
/// </summary>
public sealed class LiveRefreshCoalescer : IAsyncDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBusyPollDelay = TimeSpan.FromMilliseconds(250);

    private readonly Func<CancellationToken, Task> _refreshAction;
    private readonly Func<bool>? _isBusy;
    private readonly Func<bool>? _isEnabled;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();

    private Task? _pumpTask;
    private DateTimeOffset? _lastRunUtc;
    private bool _running;
    private bool _pending;
    private bool _disposed;

    public TimeSpan Interval { get; }

    public LiveRefreshCoalescer(
        Func<CancellationToken, Task> refreshAction,
        TimeSpan? interval = null,
        Func<bool>? isBusy = null,
        Func<bool>? isEnabled = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(refreshAction);
        var resolvedInterval = interval ?? DefaultInterval;
        if (resolvedInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "Coalescing interval must be non-negative.");

        _refreshAction = refreshAction;
        Interval = resolvedInterval;
        _isBusy = isBusy;
        _isEnabled = isEnabled;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Records a live change notification. Multiple calls during an in-flight refresh
    /// or cooldown window are coalesced into a single trailing refresh.
    /// </summary>
    public void Notify()
    {
        lock (_gate)
        {
            if (_disposed || _isEnabled?.Invoke() == false)
                return;

            _pending = true;
            if (_running)
                return;

            _running = true;
            _pumpTask = RunLoopAsync(_lifetime.Token);
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        var busyPollDelay = Interval > TimeSpan.Zero && Interval < MaxBusyPollDelay
            ? Interval
            : MaxBusyPollDelay;

        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_disposed || !_pending || _isEnabled?.Invoke() == false)
                    {
                        _pending = false;
                        _running = false;
                        return;
                    }
                }

                if (_lastRunUtc is { } lastRun && Interval > TimeSpan.Zero)
                {
                    var remaining = Interval - (_timeProvider.GetUtcNow() - lastRun);
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay(remaining, _timeProvider, token);
                }

                while (!token.IsCancellationRequested && _isBusy?.Invoke() == true)
                {
                    if (_isEnabled?.Invoke() == false)
                        break;

                    await Task.Delay(busyPollDelay, _timeProvider, token);
                }

                lock (_gate)
                {
                    if (_disposed || _isEnabled?.Invoke() == false)
                    {
                        _pending = false;
                        _running = false;
                        return;
                    }

                    // Clear pending right before starting the refresh so any notification
                    // arriving during cooldown is absorbed into this run, while any notification
                    // arriving during the refresh triggers exactly one trailing run.
                    _pending = false;
                }

                _lastRunUtc = _timeProvider.GetUtcNow();
                await _refreshAction(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_gate)
            {
                _pending = false;
                _running = false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pendingTask;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _pending = false;
            pendingTask = _pumpTask;
        }

        await _lifetime.CancelAsync();
        if (pendingTask is not null)
        {
            try { await pendingTask; }
            catch (OperationCanceledException) { }
        }

        _lifetime.Dispose();
    }
}
