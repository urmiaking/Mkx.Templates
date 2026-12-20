namespace Mkx.Templates.Client.Components.UI;

public sealed record CardListRequest(int Skip, int Take);
public sealed record CardListBatch<T>(IEnumerable<T> Items, int Total, string? Error = null);

/// <summary>Tracks the server offset independently from displayed records and failed requests.</summary>
public sealed class CardListBuffer<T>
{
    private readonly List<T> _items = [];
    private readonly HashSet<object> _keys = [];
    public IReadOnlyList<T> Items => _items;
    public int Offset { get; private set; }
    public int Total { get; private set; }
    public bool HasLoaded { get; private set; }
    public string? Error { get; private set; }
    public bool HasMore => !HasLoaded || Offset < Total;

    public void Reset()
    {
        _items.Clear();
        _keys.Clear();
        Offset = Total = 0;
        HasLoaded = false;
        Error = null;
    }

    public void Apply(CardListBatch<T> batch, Func<T, object>? key = null, bool replace = false)
    {
        Error = batch.Error;
        if (Error is not null) return;
        var records = batch.Items.ToArray();
        if (replace) Reset();
        Total = Math.Max(0, batch.Total);
        HasLoaded = true;
        Offset += records.Length;
        foreach (var item in records)
        {
            if (key is null || _keys.Add(key(item))) _items.Add(item);
        }
        if (records.Length == 0) Total = Math.Min(Total, Offset);
    }
}
