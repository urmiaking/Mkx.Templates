using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mkx.Tools;

internal sealed record Location(string Path, int? Line, string? Symbol, string Evidence, string? Role = null);
internal sealed record ExternalIndex(int SchemaVersion, string Provider, string Revision, ProviderLocation[] Locations);
internal sealed record ProviderLocation(string Path, int Line, string Symbol, string Sha256);
internal sealed record ContextPacket(string Status, string? Revision, bool? HasWorkingChanges, string Query, string Solution,
    string Basis, string Confidence, string Next, IReadOnlyList<Project> Layout, IReadOnlyList<string> Guides,
    IReadOnlyList<string> VerificationMappings, IReadOnlyList<Location> Locations, int CandidateCount, bool Partial,
    string? Provider, IReadOnlyList<string> Notices, long ElapsedMs);

internal static partial class ContextCommand
{
    internal static async Task<int> Doctor(Workspace ws, IProcessRunner runner, bool json, CancellationToken ct)
    {
        static async Task<string?> Version(IProcessRunner r, string exe, string root, CancellationToken token)
        {
            try
            {
                var v = await r.Run(exe, ["--version"], root, 2048, TimeSpan.FromSeconds(12), token);
                return v.ExitCode == 0 && !v.Truncated ? Program.Clip(v.Stdout.Trim(), 100) : null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }
        var versions = await Task.WhenAll(new[] { "dotnet", "git", "node" }.Select(x => Version(runner, x, ws.Root, ct)));
        var counts = ws.Projects.GroupBy(p => p.Role).ToDictionary(x => x.Key, x => x.Count());
        var result = new { status = versions[0] is not null ? "ready" : "blocked", version = Program.Version, ws.Solution, ws.Contract.Template,
            ws.Contract.TemplateVersion, schemaVersion = ws.Contract.SchemaVersion, ws.Contract.ToolCompatibility, roleCounts = counts,
            dotnet = versions[0], git = versions[1], node = versions[2],
            contract = File.Exists(Path.Combine(ws.Root, "mkx.project.json")) ? "configured" : "inferred",
            providerMode = "local, explicit index only" };
        Program.Emit(result, $"mkx {Program.Version} · {ws.Solution} · {ws.Projects.Count} projects\n.NET: {versions[0] ?? "missing"}; Git: {versions[1] ?? "missing"}; Node: {versions[2] ?? "missing"}\nProject contract: {result.contract}", json);
        return versions[0] is not null ? 0 : 2;
    }

    internal static async Task<int> Run(Workspace ws, Arguments args, IProcessRunner runner, bool json, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        var hint = args.Value("--feature");
        var changed = args.Has("--changed");
        if ((hint is not null) == changed) throw new UsageException("Choose --feature NAME or --changed.");
        if (args.Has("--base") && !changed) throw new UsageException("--base requires --changed.");
        if (hint is not null && (hint.Length > 100 || Normalize(hint).Length < 2 || hint.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'))))
            throw new UsageException("Feature query must be a short feature or symbol name.");
        var limit = args.Integer("--limit", 12, 1, 30);
        var budget = args.Integer("--max-bytes", 3584, 1024, 16_384);
        var details = args.Has("--details");
        var providerPath = args.Value("--provider-index");

        // A diff query does not need a source inventory. A native feature lookup needs neither status nor a Git revision.
        var git = changed
            ? await GitChanges.Read(ws, runner, args.Value("--base"), [], ct)
            : new ChangeSet(providerPath is null ? "not-inspected" : await GitChanges.ReadRevision(ws, runner, ct) ?? "unversioned",
                [], false, Basis: "source-paths");
        var files = changed ? new SourceCatalog.Inventory([], false) : await SourceCatalog.List(ws, runner, ct);
        var candidates = Select(ws, files.Files, git, hint);
        var directPaths = candidates.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
        var index = ReadProvider(ws, providerPath, git,
            changed ? directPaths : files.Files.ToHashSet(StringComparer.Ordinal), hint, Math.Min(6, limit));
        var direct = new List<Location>(limit);
        var verified = 0;
        foreach (var entry in candidates.Take(Math.Min(limit * 4, 120)))
        {
            if (direct.Count >= limit) break;
            if (index.Locations.TryGetValue(entry.Path, out var external))
            {
                direct.Add(external with { Role = entry.Role });
                verified++;
                continue;
            }
            // Deleted Git paths are still meaningful in --changed. For lookups, ignore vanished or unsafe files.
            if (changed) { direct.Add(entry); continue; }
            var actual = LocalSource(ws, entry.Path);
            if (actual is null) continue;
            (int Line, string Symbol)? declaration;
            try { declaration = FindLine(actual, hint); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { declaration = null; }
            direct.Add(declaration is { } anchor
                ? entry with { Line = anchor.Line, Symbol = anchor.Symbol, Evidence = "declaration-text" }
                : entry);
            if (declaration is not null) verified++;
        }
        // Give optional provider-only matches a bounded share, without hiding the best direct result.
        var extra = index.Locations.Values.Where(x => !directPaths.Contains(x.Path))
            .Take(direct.Count == 0 ? limit : Math.Max(1, limit / 3)).Select(x => x with { Role = ws.Owner(x.Path)?.Role }).ToArray();
        var locations = direct.Take(1).Concat(extra).Concat(direct.Skip(1)).Take(limit).ToArray();
        var combinedCount = candidates.Count + index.Locations.Keys.Count(path => !directPaths.Contains(path));
        var guides = GetGuides(ws, candidates, hint, details);
        var mappings = details
            ? (ws.Contract.Verification ?? []).Where(r => candidates.Take(100).Any(x => r.Paths.Any(g => Glob.Match(g, x.Path))))
                .Select(r => r.Id).Take(12).ToArray()
            : [];
        var notices = new[]
        {
            files.Truncated ? "File inventory hit its bound; refine the query or inspect source directly." : null,
            git.Truncated ? "Change inventory is incomplete." : null,
            git.Notice,
            index.Notice,
            locations.Length == 0 ? "No location was established; inspect source or try a more specific symbol." : null,
        }.OfType<string>().ToArray();
        var partial = files.Truncated || git.Truncated || combinedCount > locations.Length;
        var confidence = locations.Length == 0 ? "no-location" : changed ? "git-paths" :
            verified > 0 || extra.Length > 0 ? "some-source-anchors" : "path-hints";
        var packet = new ContextPacket(locations.Length == 0 ? (git.Truncated ? "incomplete" : "no-match") : "ok",
            git.Revision is "not-inspected" or "unversioned" or "unknown" ? null : git.Revision,
            !changed || git.Truncated ? null : git.Files.Count != 0,
            hint ?? "changed", ws.Solution, git.Basis, confidence,
            changed ? "Review the diff; these paths do not prove impact." : "Open only the relevant source; locations do not prove behavior.",
            details ? ws.Projects.Where(x => !x.Role.StartsWith("sdk-", StringComparison.Ordinal)).Take(15).ToArray() : [],
            guides, mappings, locations, combinedCount, partial, index.Provider, notices, (long)timer.Elapsed.TotalMilliseconds);
        packet = Fit(packet, budget);

        var header = $"Context for {packet.Query} · {packet.Locations.Count}/{combinedCount} candidate locations · {packet.Confidence}";
        var lines = packet.Locations.Select(x => $"{x.Path}{(x.Line is { } n ? ":" + n : "")} [{x.Evidence}]");
        Program.Emit(packet, string.Join('\n', new[] { header, packet.Next }.Concat(lines)
            .Concat(packet.Guides.Select(x => "Guide: " + x)).Concat(packet.Notices)), json);
        return 0;
    }

    internal static ContextPacket Fit(ContextPacket packet, int budget)
    {
        bool Fits(ContextPacket candidate) => JsonSerializer.SerializeToUtf8Bytes(candidate, Program.Json).Length <= budget;
        if (Fits(packet)) return packet;
        packet = packet with { Layout = [], Guides = [], VerificationMappings = [], Partial = true };
        if (Fits(packet)) return packet;
        while (packet.Locations.Count > 1)
        {
            packet = packet with { Locations = packet.Locations.Take(packet.Locations.Count - 1).ToArray() };
            if (Fits(packet))
                return packet with
                {
                    Confidence = packet.Confidence == "some-source-anchors" &&
                                 !packet.Locations.Any(x => x.Evidence == "declaration-text" || x.Evidence.StartsWith("verified-", StringComparison.Ordinal))
                        ? "path-hints" : packet.Confidence
                };
        }
        return packet with
        {
            Status = "incomplete", Confidence = "no-location", Locations = [], Query = Program.Clip(packet.Query, 20),
            Solution = "", Notices = ["Context exceeded the byte budget; refine the query or inspect source."]
        };
    }

    private static string? LocalSource(Workspace ws, string path)
    {
        try
        {
            var file = PathSafety.Inside(ws.Root, path);
            return File.Exists(file) ? file : null;
        }
        catch (Exception e) when (e is UsageException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static IReadOnlyList<Location> Select(Workspace ws, IReadOnlyList<string> files, ChangeSet git, string? hint)
    {
        var feature = ws.Contract.Features?.FirstOrDefault(x => Normalize(x.Name) == Normalize(hint ?? ""));
        var query = Normalize(hint ?? "");
        var parts = (hint ?? "").Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Select(Normalize).ToArray();
        if (hint is null)
            return git.Files.Where(x => !x.OutsideWorkspace && SourceCatalog.Allowed(x.Path)).OrderBy(x => x.Path, StringComparer.Ordinal)
                .Select(x => new Location(x.Path, null, null, x.Kind, ws.Owner(x.Path)?.Role)).ToArray();

        var singular = Singular(query);
        var ranked = files.Select(path =>
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            if (stem.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) stem = stem[..^6];
            var name = Normalize(stem);
            var normalizedPath = Normalize(path);
            var role = ws.Owner(path)?.Role;
            var match = name == query || name == singular ? 70 :
                name.EndsWith(query, StringComparison.Ordinal) || name.EndsWith(singular, StringComparison.Ordinal) ? 38 :
                new[] { "service", "controller", "workspace", "repository", "configuration", "component" }.Any(suffix =>
                    name.EndsWith(query + suffix, StringComparison.Ordinal) || name.EndsWith(singular + suffix, StringComparison.Ordinal)) ? 35 :
                name.Contains(query, StringComparison.Ordinal) ? 20 : singular.Length >= 4 && name.Contains(singular, StringComparison.Ordinal) ? 9 : 0;
            var configured = feature?.Paths.Any(g => Glob.Match(g, path)) is true;
            var score = (configured ? 28 : 0) + match
                + (parts.Length > 0 && parts.All(x => normalizedPath.Contains(x, StringComparison.Ordinal)) ? 4 : 0);
            return (path, role, configured,
                score: score > 0 && role != "tests" && role is not null ? score + 2 : score);
        }).Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => x.path, StringComparer.Ordinal).ToArray();
        // Broad feature names should show the best anchors across layers before filling with same-layer siblings.
        var representatives = ranked.Where(x => x.role is not null && x.score >= 20).GroupBy(x => x.role).Select(g => g.First());
        return ranked.Take(3).Concat(representatives).Concat(ranked).DistinctBy(x => x.path)
            .Select(x => new Location(x.path, null, null, x.configured ? "configured-path" : "path-hint", x.role)).ToArray();
    }

    private static string[] GetGuides(Workspace ws, IReadOnlyList<Location> selected, string? hint, bool details)
    {
        var paths = details ? new[] { "docs/ai/ARCHITECTURE.md", "docs/ai/FEATURE_CHECKLIST.md", "docs/ai/VERIFICATION.md" }
            : hint is null ? ["docs/ai/VERIFICATION.md"] : [];
        var mapped = (ws.Contract.Features ?? []).Where(x => Normalize(x.Name) == Normalize(hint ?? "") ||
            (details && selected.Take(100).Any(p => x.Paths.Any(g => Glob.Match(g, p.Path))))).SelectMany(x => x.Guides ?? []);
        return mapped.Concat(paths).Distinct(StringComparer.Ordinal).Where(x => LocalSource(ws, x) is not null).Take(details ? 10 : 2).ToArray();
    }

    private static (int Line, string Symbol)? FindLine(string file, string? name)
    {
        if (name is null || new FileInfo(file).Length > 250_000) return null;
        var needle = Normalize(name);
        var singular = Singular(needle);
        if (singular.Length < 2) return null;
        var number = 0;
        var inComment = false;
        foreach (var line in File.ReadLines(file).Take(1600))
        {
            number++;
            var code = CodeLine(line, ref inComment);
            var declaration = Declaration().Match(code);
            if (!declaration.Success) continue;
            var symbol = declaration.Groups[1].Value;
            var normalized = Normalize(symbol);
            if (normalized == needle || normalized == singular) return (number, symbol);
        }
        return null;
    }

    // This is text evidence at a source line, not a compiler binding or language-service graph.
    [GeneratedRegex(@"^(?:(?:public|internal|private|protected|file|static|abstract|sealed|readonly|partial|export|default|async)\s+)*(?:class|struct|record(?:\s+(?:class|struct))?|interface|enum|function)\s+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"^(?:(?:public|private|protected|internal|static|async|virtual|override|sealed|abstract|partial|extern|unsafe|required|new|readonly)\s+)+(?:[A-Za-z_][A-Za-z0-9_.<>,?\[\] ]*\s+)([A-Za-z_][A-Za-z0-9_]*)\s*(?:[<(={;]|=>)", RegexOptions.CultureInvariant)]
    private static partial Regex Member();

    private static string CodeLine(string line, ref bool inComment)
    {
        var text = line.TrimStart();
        if (inComment)
        {
            var end = text.IndexOf("*/", StringComparison.Ordinal);
            if (end < 0) return "";
            inComment = false;
            text = text[(end + 2)..].TrimStart();
        }
        if (text.StartsWith("/*", StringComparison.Ordinal))
        {
            var end = text.IndexOf("*/", 2, StringComparison.Ordinal);
            if (end < 0) { inComment = true; return ""; }
            text = text[(end + 2)..].TrimStart();
        }
        return text.StartsWith("//", StringComparison.Ordinal) ? "" : text;
    }

    private static bool MatchesAnchor(string text, int line, string symbol)
    {
        using var reader = new StringReader(text);
        var inComment = false;
        for (var i = 1; i <= line; i++)
        {
            if (reader.ReadLine() is not { } row) return false;
            var code = CodeLine(row, ref inComment);
            if (i != line) continue;
            return Declaration().Match(code).Groups[1].Value == symbol || Member().Match(code).Groups[1].Value == symbol;
        }
        return false;
    }

    internal static (string? Provider, IReadOnlyDictionary<string, Location> Locations, string? Notice) ReadProvider(
        Workspace ws, string? source, ChangeSet git, HashSet<string> wanted, string? query = null, int maxLocations = 12)
    {
        var matches = new Dictionary<string, Location>(StringComparer.Ordinal);
        if (source is null) return (null, matches, null);
        ExternalIndex? index;
        try { index = JsonSerializer.Deserialize<ExternalIndex>(PathSafety.ReadText(Path.GetFullPath(source), 128_000), Program.Json); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or UsageException or ArgumentException)
        {
            return (null, matches, "Provider packet could not be read or validated; using direct local paths.");
        }
        if (index is null || index.SchemaVersion != 1 || index.Provider is not ("codebase-memory-mcp" or "graphify" or "local")
            || index.Locations is null || index.Locations.Length > 200)
            return (null, matches, "Provider packet format is unsupported; using direct local paths.");
        if (git.Truncated || git.Revision is "unborn" or "unversioned" or "explicit" or "not-inspected" or "unknown" || index.Revision != git.Revision)
            return (index.Provider, matches, "Provider revision cannot be matched to this checkout; using direct local paths.");
        var needle = Singular(Normalize(query ?? ""));
        var skip = 0;
        var checkedFiles = 0;
        var scanBudget = Math.Min(24, maxLocations * 3);
        foreach (var item in index.Locations)
        {
            if (matches.Count >= maxLocations || checkedFiles >= scanBudget) break;
            if (item is null || item.Line is < 1 or > 100_000 || !Identifier.Qualified(item.Symbol)
                || item.Sha256 is null || item.Sha256.Length != 64 || item.Sha256.Any(c => !Uri.IsHexDigit(c)))
            {
                skip++;
                continue;
            }
            if (needle.Length > 0 && !Normalize(item.Symbol).Contains(needle, StringComparison.Ordinal)) continue;
            string rel;
            try { rel = PathSafety.Normalize(item.Path); }
            catch (UsageException) { skip++; continue; }
            if (!SourceCatalog.Allowed(rel) || !wanted.Contains(rel) || matches.ContainsKey(rel)) continue;
            var path = LocalSource(ws, rel);
            if (path is null) { skip++; continue; }
            checkedFiles++;
            try
            {
                // Hash and inspect the same bounded byte snapshot so an intervening edit cannot bless another line.
                using var stream = File.OpenRead(path);
                if (stream.Length > 250_000) { skip++; continue; }
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                var symbol = item.Symbol.Split('.').Last();
                if (stream.ReadByte() != -1 || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase) ||
                    !MatchesAnchor(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), item.Line, symbol))
                { skip++; continue; }
                matches.TryAdd(rel, new Location(rel, item.Line, item.Symbol, "verified-" + index.Provider));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skip++; }
        }
        return (index.Provider, matches, skip > 0 ? $"{skip} stale/invalid provider locations fell back to direct source." : null);
    }

    private static string Singular(string value) =>
        value.Length > 2 && value.EndsWith('s') && !value.EndsWith("ss", StringComparison.Ordinal) ? value[..^1] : value;
    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}

internal static class SourceCatalog
{
    internal sealed record Inventory(IReadOnlyList<string> Files, bool Truncated);
    private static readonly HashSet<string> Omit = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "TestResults", "node_modules", "artifacts", "packages", "graphify-out", ".git-worktrees", ".mkx-cache",
        "secrets", ".secrets", "vendor", ".mcp", ".matemcp", "Migrations", "fonts", "images"
    };
    internal static bool Allowed(string path)
    {
        var bits = path.Split('/');
        if (bits.Any(Omit.Contains) || bits.Any(p => p.Contains(".secret", StringComparison.OrdinalIgnoreCase))) return false;
        return path.StartsWith("src/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Tests/", StringComparison.OrdinalIgnoreCase)
            ? Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".razor" or ".cshtml" or ".js" or ".mjs" or ".css" or ".csproj"
            : path.StartsWith("docs/ai/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<Inventory> List(Workspace ws, IProcessRunner runner, CancellationToken ct)
    {
        try
        {
            var g = await runner.Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "."], ws.Root, 2_000_000, GitChanges.Timeout, ct);
            if (g.ExitCode == 0 && !g.Truncated)
            {
                var files = g.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(Allowed).Distinct(StringComparer.Ordinal).Take(10_001).ToArray();
                return new(files.Take(10_000).ToArray(), files.Length > 10_000);
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        var found = new List<string>();
        var pending = new Stack<string>();
        foreach (var child in new[] { "src", "Tests", "docs/ai" })
        {
            var path = PathSafety.Inside(ws.Root, child);
            if (Directory.Exists(path)) pending.Push(path);
        }
        var count = 0;
        while (pending.TryPop(out var path))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                var attr = File.GetAttributes(entry);
                if ((attr & FileAttributes.ReparsePoint) != 0 || Omit.Contains(Path.GetFileName(entry))) continue;
                if (++count > 20_000 || found.Count >= 10_000) return new(found, true);
                if ((attr & FileAttributes.Directory) != 0) pending.Push(entry);
                else
                {
                    var relative = PathSafety.Relative(ws.Root, entry);
                    if (Allowed(relative)) found.Add(relative);
                }
            }
        }
        return new(found, false);
    }
}
