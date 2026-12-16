using Mkx.Templates.Shared.DTOs.Development;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Server.Extensions;

internal static class OperationsDemoEndpoints
{
    private const int MaximumPage = 40;
    private const int MaximumSkip = 6000;
    private sealed record Entry(OperationsCityOption City, string Name, string Search);
    private static readonly Lazy<Entry[]> Catalog = new(Build);

    public static void MapOperationsDemo(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return;

        // Template instantiation consumes C# preprocessor directives. Gate on the actual
        // preview component instead: Release client builds explicitly omit Pages/Dev.
        var client = typeof(Mkx.Templates.Client.Routes);
        if (client.Assembly.GetType(client.Namespace + ".Pages.Dev.AdaptivePatternsPlayground") is null) return;
        app.MapGet(ClientRoutes.Dev.PatternCities, (HttpContext context, string? q, int offset, int limit, CancellationToken cancellation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (offset is < 0 or > MaximumSkip || limit is < 1 or > MaximumPage || q?.Length > 100)
                return Results.BadRequest("The lookup expects a bounded window.");
            return Results.Ok(Read(q, offset, limit, cancellation));
        });
    }

    private static OperationsCityPage Read(string? query, int offset, int limit, CancellationToken cancellation)
    {
        var term = Normalize(query ?? "");
        var page = new List<OperationsCityOption>(limit);
        var total = 0;
        var entries = Catalog.Value;
        // Keep exact/prefix matches first, then other matches, with the same order for every offset.
        for (var rank = 0; rank < (term.Length == 0 ? 1 : 2); rank++)
        {
            foreach (var item in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                var starts = item.Name.StartsWith(term, StringComparison.Ordinal);
                if (rank == 0 ? !starts : starts || !item.Search.Contains(term, StringComparison.Ordinal)) continue;
                if (total >= offset && page.Count < limit) page.Add(item.City);
                total++;
            }
        }
        return new(page.ToArray(), total);
    }

    private static Entry[] Build()
    {
        // Sample places are fictional and purposely repeated across provinces to exercise disambiguation.
        var provinces = new[] { "آذربایجان غربی", "اصفهان", "تهران", "فارس", "گیلان", "مرکزی", "خراسان رضوی", "همدان" };
        var counties = new[] { "ناحیه مرکزی", "ناحیه شمالی", "ناحیه جنوبی" };
        var names = new[] { "بهاران", "بهارستان", "نوید", "امیدشهر", "سپیدار", "آفتاب", "زرین‌دشت", "شادمان",
            "پارس‌آباد", "مهتاب", "چشمه‌سرا", "سرودشت", "شادآباد", "نوران", "گلستان", "شهرک سلامت", "آبان‌شهر",
            "لاله‌زار", "نیلوفر", "بهارنو", "بهارک", "بهارود", "بهارآباد", "بهارسرا" };
        return provinces.SelectMany((province, p) => counties.SelectMany((county, c) => names.Select((name, n) =>
            {
                var city = new OperationsCityOption($"demo-{p:D2}-{c:D2}-{n:D2}", name, province, county);
                return new Entry(city, Normalize(name), Normalize($"{name} {province} {county}"));
            })))
            .OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.City.Province, StringComparer.Ordinal)
            .ThenBy(x => x.City.County, StringComparer.Ordinal).ThenBy(x => x.City.Key, StringComparer.Ordinal).ToArray();
    }

    private static string Normalize(string value) => new(value.Normalize().Replace('ي', 'ی').Replace('ى', 'ی').Replace('ك', 'ک')
        .Where(c => !char.IsWhiteSpace(c) && c is not '\u200c' and not '\u200d' and not '،' and not '·').ToArray());
}
