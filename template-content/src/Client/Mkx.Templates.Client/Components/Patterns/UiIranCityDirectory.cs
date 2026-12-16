namespace Mkx.Templates.Client.Components.Patterns;

public sealed record UiIranCity(string Key, string Name, string Province, string County);

/// <summary>Indexes a caller-owned catalog once. This component neither ships a gazetteer nor stores display names as keys.</summary>
public sealed class UiIranCityDirectory
{
    public static UiIranCityDirectory Empty { get; } = new([]);
    private sealed record Entry(UiSearchOption<string> Option, string City, string Area, string Combined);
    private readonly Entry[] _ordered;
    private readonly Dictionary<string, UiSearchOption<string>> _byKey;

    public UiIranCityDirectory(IEnumerable<UiIranCity> cities)
    {
        ArgumentNullException.ThrowIfNull(cities);
        var source = cities.Take(10_001).ToArray();
        if (source.Length > 10_000) throw new ArgumentException("Use remote search for a larger catalog.", nameof(cities));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (source.Any(c => c is null || string.IsNullOrWhiteSpace(c.Key) || !keys.Add(c.Key)
            || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 160 || c.Province?.Length > 160 || c.County?.Length > 160))
            throw new ArgumentException("Each city needs a unique key and a valid name.", nameof(cities));

        _ordered = source.Select(c => new Entry(
                new UiSearchOption<string>(c.Key, c.Name, string.Join(" · ", new[] { c.Province, c.County }.Where(x => !string.IsNullOrWhiteSpace(x)))),
                Normalize(c.Name), Normalize(string.Join(" ", c.Province, c.County)), Normalize(string.Join(" ", c.Name, c.Province, c.County))))
            .OrderBy(x => x.City, StringComparer.Ordinal).ThenBy(x => x.Area, StringComparer.Ordinal).ThenBy(x => x.Option.Value, StringComparer.Ordinal).ToArray();
        _byKey = _ordered.ToDictionary(x => x.Option.Value, x => x.Option, StringComparer.Ordinal);
    }

    public UiSearchOption<string>? Find(string key) => _byKey.GetValueOrDefault(key);

    public IReadOnlyList<UiSearchOption<string>> Search(string query, int limit, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var q = Normalize((query ?? "")[..Math.Min(query?.Length ?? 0, 160)]);
        var count = Math.Clamp(limit, 1, 50);
        var first = new List<UiSearchOption<string>>(count);
        var other = new List<UiSearchOption<string>>(count);
        foreach (var x in _ordered)
        {
            cancellation.ThrowIfCancellationRequested();
            if (x.City.StartsWith(q, StringComparison.Ordinal))
            {
                first.Add(x.Option);
                if (first.Count == count) break;
            }
            else if (other.Count < count &&
                     (x.City.Contains(q, StringComparison.Ordinal) || x.Area.Contains(q, StringComparison.Ordinal)
                      || x.Combined.Contains(q, StringComparison.Ordinal)))
                other.Add(x.Option);
        }
        return first.Concat(other.Take(count - first.Count)).ToArray();
    }

    private static string Normalize(string? value) => new((value ?? "").Normalize()
        .Replace('ي', 'ی').Replace('ى', 'ی').Replace('ك', 'ک')
        .Where(c => !char.IsWhiteSpace(c) && c is not '\u200c' and not '\u200d' and not '،' and not '·').ToArray());
}
