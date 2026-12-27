using Mkx.Templates.Client.Services;

namespace Mkx.Templates.Tests;

public sealed class LiveRefreshCoalescerTests
{
    [Fact]
    public void DefaultIntervalIsOneSecond()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), LiveRefreshCoalescer.DefaultInterval);
    }

    [Fact]
    public async Task CoalescesBurstIntoLeadingAndSingleTrailingRefreshWithOneSecondInterval()
    {
        var time = new ManualTimeProvider();
        var runs = 0;
        var firstRun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coalescer = new LiveRefreshCoalescer(_ =>
        {
            var count = Interlocked.Increment(ref runs);
            if (count == 1) firstRun.TrySetResult();
            else if (count == 2) secondRun.TrySetResult();
            return Task.CompletedTask;
        }, timeProvider: time);

        // Leading notification executes immediately.
        coalescer.Notify();
        await firstRun.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Burst of 20 notifications within the 1-second cooldown window.
        for (var i = 0; i < 20; i++)
            coalescer.Notify();

        // Advance 900ms: still within cooldown, must NOT have fired a second time yet.
        time.Advance(TimeSpan.FromMilliseconds(900));
        await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Advance past the 1-second interval: exactly one trailing refresh executes.
        time.Advance(TimeSpan.FromMilliseconds(150));
        await secondRun.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact]
    public async Task PreventsConcurrentRefreshesAndNeverDropsTrailingNotification()
    {
        var time = new ManualTimeProvider();
        var inFlight = 0;
        var maxConcurrent = 0;
        var runs = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coalescer = new LiveRefreshCoalescer(async _ =>
        {
            var current = Interlocked.Increment(ref inFlight);
            UpdateMax(ref maxConcurrent, current);
            try
            {
                var runNumber = Interlocked.Increment(ref runs);
                if (runNumber == 1)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task;
                }
                else if (runNumber == 2)
                {
                    secondCompleted.TrySetResult();
                }
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }, timeProvider: time);

        coalescer.Notify();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Notifications arrive while refresh #1 is in flight (taking longer than the 1s interval).
        time.Advance(TimeSpan.FromSeconds(1.5));
        coalescer.Notify();
        coalescer.Notify();
        await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref runs));

        // Release refresh #1 -> trailing refresh #2 executes immediately without overlap.
        releaseFirst.TrySetResult();
        await secondCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.Equal(1, maxConcurrent);
        Assert.Equal(2, Volatile.Read(ref runs));
    }

    [Fact]
    public async Task WaitsWhileBusyAndSuppressesWhenDisabled()
    {
        var time = new ManualTimeProvider();
        var busy = true;
        var enabled = false;
        var runs = 0;
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coalescer = new LiveRefreshCoalescer(
            _ =>
            {
                Interlocked.Increment(ref runs);
                ran.TrySetResult();
                return Task.CompletedTask;
            },
            isBusy: () => busy,
            isEnabled: () => enabled,
            timeProvider: time);

        // Disabled -> notification ignored.
        coalescer.Notify();
        await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref runs));

        // Enabled while busy -> waits until busy becomes false.
        enabled = true;
        coalescer.Notify();
        await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref runs));

        busy = false;
        time.Advance(TimeSpan.FromMilliseconds(300));
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref runs));
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        while (candidate > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                break;
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _utcNow = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate) return _utcNow;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> due;
            lock (_gate)
            {
                _utcNow += delta;
                due = [];
                foreach (var timer in _timers)
                {
                    if (timer.IsDue(_utcNow))
                        due.Add(timer);
                }
            }

            foreach (var timer in due)
                timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime);
            lock (_gate)
            {
                if (dueTime == TimeSpan.Zero)
                {
                    timer.MarkFired();
                    ThreadPool.QueueUserWorkItem(_ => callback(state));
                }
                else if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    timer.SetDue(_utcNow + dueTime);
                    _timers.Add(timer);
                }
            }

            return timer;
        }

        private void Remove(ManualTimer timer)
        {
            lock (_gate) _timers.Remove(timer);
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan initialDue) : ITimer
        {
            private DateTimeOffset? _dueUtc;
            private bool _disposed;

            public void SetDue(DateTimeOffset dueUtc) => _dueUtc = dueUtc;
            public void MarkFired() => _dueUtc = null;

            public bool IsDue(DateTimeOffset now) => !_disposed && _dueUtc is { } due && now >= due;

            public void Fire()
            {
                lock (owner._gate)
                {
                    if (_disposed || _dueUtc is null) return;
                    _dueUtc = null;
                    owner._timers.Remove(this);
                }

                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._gate)
                {
                    if (_disposed) return false;
                    if (dueTime == Timeout.InfiniteTimeSpan)
                    {
                        _dueUtc = null;
                        return true;
                    }

                    _dueUtc = owner._utcNow + dueTime;
                    if (!owner._timers.Contains(this))
                        owner._timers.Add(this);
                    return true;
                }
            }

            public void Dispose()
            {
                _disposed = true;
                owner.Remove(this);
                _ = initialDue;
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
