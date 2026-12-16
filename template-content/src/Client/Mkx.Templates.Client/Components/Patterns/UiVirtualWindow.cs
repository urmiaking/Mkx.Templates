using Microsoft.AspNetCore.Components.Web.Virtualization;

namespace Mkx.Templates.Client.Components.Patterns;

public sealed record UiDataWindow<T>(IReadOnlyList<T> Items, int Total);

/// <summary>Optional offset-based adapter for native Virtualize; use pagination or cursor load-more when appropriate.</summary>
public static class UiVirtualWindow
{
    public const int MaximumWindow = 500;

    public static async ValueTask<ItemsProviderResult<T>> ReadAsync<T>(ItemsProviderRequest request,
        Func<int, int, CancellationToken, ValueTask<UiDataWindow<T>>> fetch, int chunkSize = 80)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentOutOfRangeException.ThrowIfNegative(request.StartIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(request.Count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Count, MaximumWindow);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chunkSize, 100);
        var cancellation = request.CancellationToken;
        var rows = new List<T>(request.Count);
        int? total = null;
        var wanted = Math.Max(1, request.Count); // A size probe still needs the total.
        while (rows.Count < wanted)
        {
            cancellation.ThrowIfCancellationRequested();
            var offset = request.StartIndex;
            if (total is { } known)
            {
                if (request.StartIndex >= known || rows.Count >= known - request.StartIndex) break;
                offset += rows.Count;
            }
            var count = Math.Min(chunkSize, wanted - rows.Count);
            var page = await fetch(offset, count, cancellation);
            cancellation.ThrowIfCancellationRequested(); // Some APIs ignore the token.
            if (page.Total < 0 || total is { } previous && previous != page.Total)
                throw new InvalidOperationException("The data set changed while reading a window. Refresh the query.");
            total = page.Total;
            var actual = offset >= page.Total ? 0 : Math.Min(count, page.Total - offset);
            if (page.Items.Count != actual)
                throw new InvalidOperationException("The provider did not return a contiguous, bounded data window.");
            if (request.Count == 0 || actual == 0) break;
            rows.AddRange(page.Items);
        }
        return new ItemsProviderResult<T>(rows, total ?? 0);
    }
}
