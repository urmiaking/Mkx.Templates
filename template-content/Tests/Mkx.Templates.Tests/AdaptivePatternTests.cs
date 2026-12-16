using Microsoft.AspNetCore.Components.Web.Virtualization;
using Mkx.Templates.Client.Components.Patterns;
using Xunit;

namespace Mkx.Templates.Tests;

public sealed class AdaptivePatternTests
{
    [Fact]
    public async Task Offset_windows_stay_bounded_even_for_ten_thousand_rows()
    {
        var calls = new List<(int Start, int Count)>();
        var page = await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(9720, 280, TestContext.Current.CancellationToken),
            (offset, count, _) =>
            {
                calls.Add((offset, count));
                return ValueTask.FromResult(new UiDataWindow<int>(Enumerable.Range(offset, Math.Min(count, 10_000 - offset)).ToArray(), 10_000));
            }, chunkSize: 80);
        Assert.Equal(10_000, page.TotalItemCount);
        Assert.Equal(Enumerable.Range(9720, 280), page.Items);
        Assert.Equal([(9720, 80), (9800, 80), (9880, 80), (9960, 40)], calls);
    }

    [Fact]
    public async Task Last_partial_page_and_size_probe_never_request_empty_server_page()
    {
        var calls = new List<int>();
        ValueTask<UiDataWindow<int>> Read(int start, int count, CancellationToken _)
        {
            calls.Add(count);
            var size = Math.Min(count, Math.Max(0, 5 - start));
            return ValueTask.FromResult(new UiDataWindow<int>(Enumerable.Range(start, size).ToArray(), 5));
        }
        var probe = await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(0, 0, TestContext.Current.CancellationToken), Read);
        var end = await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(3, 20, TestContext.Current.CancellationToken), Read);
        var past = await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(7, 10, TestContext.Current.CancellationToken), Read);
        Assert.Equal(5, probe.TotalItemCount);
        Assert.Empty(probe.Items);
        Assert.Equal([3, 4], end.Items);
        Assert.Empty(past.Items);
        Assert.Equal([1, 20, 10], calls);
    }

    [Fact]
    public async Task Inconsistent_or_unbounded_provider_results_do_not_look_successful()
    {
        var count = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(0, 101, TestContext.Current.CancellationToken),
                (_, requested, _) => ValueTask.FromResult(new UiDataWindow<int>(new int[requested], ++count == 1 ? 500 : 499))));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await UiVirtualWindow.ReadAsync(new ItemsProviderRequest(0, 30, TestContext.Current.CancellationToken),
                (_, _, _) => ValueTask.FromResult(new UiDataWindow<int>([1], 9))));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await UiVirtualWindow.ReadAsync<int>(new ItemsProviderRequest(0, UiVirtualWindow.MaximumWindow + 1, TestContext.Current.CancellationToken),
                (_, _, _) => throw new InvalidOperationException("No fetch should start.")));
    }

    [Fact]
    public async Task Provider_which_completes_after_cancel_cannot_supply_old_rows()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = new TaskCompletionSource<UiDataWindow<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = UiVirtualWindow.ReadAsync(new ItemsProviderRequest(0, 1, cts.Token),
            (_, _, _) => new ValueTask<UiDataWindow<int>>(pending.Task)).AsTask();
        cts.Cancel();
        pending.SetResult(new([7], 1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public void New_intent_cancels_previous_ticket_and_invalidates_late_results()
    {
        using var requests = new UiLatestRequest();
        using var slow = requests.Begin(TestContext.Current.CancellationToken);
        using var fast = requests.Begin(TestContext.Current.CancellationToken);
        Assert.True(slow.Token.IsCancellationRequested);
        Assert.False(slow.IsCurrent);
        Assert.True(fast.IsCurrent);
        slow.Dispose(); // A late finally block must not clear the active ticket.
        Assert.True(fast.IsCurrent);
        requests.Invalidate();
        Assert.False(fast.IsCurrent);
        Assert.True(fast.Token.IsCancellationRequested);
    }

    [Fact]
    public void Disposed_component_cancels_work_and_cannot_start_another_query()
    {
        using var requests = new UiLatestRequest();
        using var pending = requests.Begin(TestContext.Current.CancellationToken);
        requests.Dispose();
        Assert.True(pending.Token.IsCancellationRequested);
        Assert.False(pending.IsCurrent);
        Assert.Throws<ObjectDisposedException>(() => requests.Begin(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Persian_city_search_normalizes_letters_and_keeps_duplicate_names_distinct()
    {
        var catalog = new UiIranCityDirectory([
            new("s1", "بهاران", "اصفهان", "الف"),
            new("s2", "بهاران", "فارس", "ب"),
            new("m1", "مهدی‌شهر", "سمنان", "مهدی‌شهر"),
            new("k1", "کاشان", "اصفهان", "کاشان")
        ]);
        Assert.Equal("m1", Assert.Single(catalog.Search("مهدي شهر", 50, TestContext.Current.CancellationToken)).Value);
        Assert.Equal("k1", Assert.Single(catalog.Search("كاشان", 50, TestContext.Current.CancellationToken)).Value);
        var matching = catalog.Search("بهاران", 50, TestContext.Current.CancellationToken);
        Assert.Equal(["s1", "s2"], matching.Select(x => x.Value));
        Assert.NotEqual(matching[0].Detail, matching[1].Detail);
        Assert.Single(catalog.Search("", 1, TestContext.Current.CancellationToken));
        Assert.Null(catalog.Find("missing"));
    }

    [Fact]
    public void Catalog_rejects_duplicate_identity_and_respects_cancellation()
    {
        Assert.Throws<ArgumentException>(() => new UiIranCityDirectory([new("x", "شهر اول", "", ""), new("x", "شهر دوم", "", "")]));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => UiIranCityDirectory.Empty.Search("اصفهان", 3, cts.Token));
    }

    [Fact]
    public void Dates_are_typed_and_keep_leap_day_and_open_end_distinct()
    {
        var leap = new DateOnly(2024, 2, 29);
        var next = leap.AddDays(1);
        Assert.True(new UiDateRange(leap, next).IsWithin(leap, next));
        Assert.True(new UiDateRange(leap, leap).IsComplete);
        Assert.False(new UiDateRange(next, leap).IsOrdered);
        Assert.False(new UiDateRange(leap, null).IsComplete);
        Assert.False(new UiDateRange(leap, null).IsWithin(next, null));
        Assert.True(default(UiDateRange).IsEmpty);
    }
}
