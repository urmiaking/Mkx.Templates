using System.Text.RegularExpressions;

namespace Mkx.Tools;

internal sealed record Diagnostic(string Rule, string Path, int? Line, string Message);
internal static class Guard
{
    // The generated Application deliberately uses Infrastructure; tests are not runtime dependencies.
    internal static readonly IReadOnlyDictionary<string, string[]> Layers = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["domain"] = ["sdk-domain", "sdk-shared"], ["infrastructure"] = ["domain", "shared", "sdk-infrastructure", "sdk-shared", "sdk-server-shared", "sdk-domain"],
        ["application"] = ["domain", "infrastructure", "shared", "sdk-application", "sdk-server-shared", "sdk-shared", "sdk-domain"],
        ["shared"] = ["sdk-server-shared", "sdk-shared"], ["client"] = ["shared", "sdk-shared", "sdk-server-shared"],
        ["server"] = ["client", "application", "shared", "sdk-api", "sdk-server-shared", "sdk-shared"],
        ["sdk-domain"] = [], ["sdk-shared"] = [], ["sdk-server-shared"] = [],
        ["sdk-infrastructure"] = ["sdk-domain", "sdk-server-shared", "sdk-shared"],
        ["sdk-application"] = ["sdk-domain", "sdk-infrastructure", "sdk-server-shared", "sdk-shared"],
        ["sdk-api"] = ["sdk-application", "sdk-server-shared", "sdk-shared"],
    };

    internal static async Task<int> Run(Workspace ws, IProcessRunner runner, bool json, CancellationToken ct)
    {
        var graph = await MsBuildGraph.Read(ws, runner, "Debug", ct);
        var list = await SourceCatalog.List(ws, runner, ct);
        var issues = Examine(ws, graph, list, ct);
        var status = graph.Complete && !list.Truncated ? issues.Length == 0 ? "passed" : "failed" : "incomplete";
        var result = new { status, analyzedProjects = graph.Projects.Count, diagnostics = issues.Take(100), totalDiagnostics = issues.Length,
            incomplete = graph.Incomplete.Take(20), sourceBudgetExceeded = list.Truncated, limitation = "Convention checks, not proof of authorization or exact C# symbol resolution." };
        Program.Emit(result, string.Join('\n', new[] { $"Architecture guard: {status} · {graph.Projects.Count} projects · {issues.Length} diagnostic(s)" }
            .Concat(issues.Take(100).Select(x => $"{x.Path}{(x.Line.HasValue ? ":" + x.Line : "")} {x.Rule}: {x.Message}"))
            .Concat(graph.Incomplete.Take(20))), json);
        return status == "passed" ? 0 : status == "incomplete" ? 2 : 1;
    }

    internal static Diagnostic[] Examine(Workspace ws, Graph graph, SourceCatalog.Inventory files, CancellationToken ct)
    {
        var diagnostics = new List<Diagnostic>();
        var byPath = graph.Projects.ToDictionary(x => x.Project.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var p in graph.Projects)
        {
            if (!Layers.TryGetValue(p.Project.Role, out var allowed)) continue;
            foreach (var reference in p.References)
                if (byPath.TryGetValue(reference, out var other) && !allowed.Contains(other.Project.Role))
                    diagnostics.Add(new("MKX001", p.Project.Path, null, $"'{p.Project.Role}' may not reference '{other.Project.Role}' ({reference})."));
        }

        var definitions = new HashSet<string>(StringComparer.Ordinal);
        var policyUses = new List<(string Path, string Policy, int Line)>();
        var scannedTypes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var explicitDi = new List<(string Path, string Implementation, int Line)>();
        foreach (var file in files.Files.Where(x => x.StartsWith("src/", StringComparison.OrdinalIgnoreCase) && x.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            var project = ws.Owner(file);
            var path = PathSafety.Inside(ws.Root, file);
            if (project is null || !File.Exists(path) || new FileInfo(path).Length > 350_000) continue;
            var content = StripComments(PathSafety.ReadText(path, 350_000));
            if (project.Role == "shared" && file.EndsWith("AppPolicyProvider.cs", StringComparison.Ordinal))
                foreach (Match m in BuildPolicy().Matches(content)) definitions.Add(m.Groups[1].Value);
            if (project.Role is "server" or "client")
                foreach (Match m in AuthorizePolicy().Matches(content))
                    policyUses.Add((file, m.Groups[1].Value, Line(content, m.Index)));

            if (project.Role == "server" && file.Contains("/Controllers/", StringComparison.Ordinal))
            {
                foreach (Match m in LiteralRoute().Matches(content))
                    diagnostics.Add(new("MKX002", file, Line(content, m.Index), "Use a shared route constant for API paths."));
                foreach (Match m in ControllerPersistence().Matches(RemoveStrings(content)))
                    diagnostics.Add(new("MKX004", file, Line(content, m.Index), "Controller mentions a persistence dependency; use a Shared service contract."));
            }
            if (project.Role is "server" or "application" or "domain" or "infrastructure")
                foreach (Match m in AsyncVoid().Matches(RemoveStrings(content)))
                    diagnostics.Add(new("MKX005", file, Line(content, m.Index), "Avoid async void in server and business code. Return Task and propagate cancellation."));
            if (!scannedTypes.TryGetValue(project.Path, out var types)) scannedTypes[project.Path] = types = new(StringComparer.Ordinal);
            foreach (Match m in Scanned().Matches(RemoveStrings(content))) types.Add(m.Groups[1].Value);
            // Compare in the same assembly only; client and server activation are separate.
            foreach (Match m in ExplicitDI().Matches(RemoveStrings(content))) explicitDi.Add((file, m.Groups[1].Value, Line(content, m.Index)));
        }
        // No false assertion that a custom provider absent from source is broken.
        if (definitions.Count > 0)
            foreach (var x in policyUses.Where(x => !definitions.Contains(x.Policy)))
                diagnostics.Add(new("MKX003", x.Path, x.Line, $"'{x.Policy}' was not found in the shared AppPolicyProvider."));
        foreach (var x in explicitDi)
        {
            var owner = ws.Owner(x.Path);
            if (owner is not null && scannedTypes.TryGetValue(owner.Path, out var types) && types.Contains(x.Implementation))
                diagnostics.Add(new("MKX006", x.Path, x.Line, $"'{x.Implementation}' is also attribute-scanned in this project."));
        }
        var ignored = (ws.Contract.GuardExceptions ?? []).Select(x => (x.Rule, PathSafety.Normalize(x.Path))).ToHashSet();
        return diagnostics.Where(x => !ignored.Contains((x.Rule, x.Path))).Distinct().OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Line).ThenBy(x => x.Rule).ToArray();
    }

    private static int Line(string s, int at) => 1 + s.AsSpan(0, at).Count('\n');
    // Remove line/block comments while leaving literals intact for narrowly scoped route checks.
    private static string StripComments(string content) => Comments().Replace(content, m => m.Groups[1].Success ? m.Value : Blank(m.Value));
    private static string RemoveStrings(string content) => Strings().Replace(content, m => Blank(m.Value));
    private static string Blank(string s) => new(s.Select(c => c is '\r' or '\n' ? c : ' ').ToArray());

    private const string Quoted = """'(?:[^'\\]|\\.)*'|@?"(?:""|\\.|[^"\\\r\n])*"|"{3,}[\s\S]*?"{3,}""";
    private static Regex Comments() => new("(" + Quoted + ")|//[^\\r\\n]*|/\\*[\\s\\S]*?\\*/", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex Strings() => new(Quoted, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex BuildPolicy() => new(@"\bPolicyDefinition\.Build\s*\(\s*(AppPolicies\.[\w.]+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex AuthorizePolicy() => new(@"\[\s*Authorize\s*\(\s*Policy\s*=\s*(AppPolicies\.[\w.]+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex LiteralRoute() => new("\\[\\s*Route\\s*\\(\\s*\"/api/[^\"]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex ControllerPersistence() => new(@"\b(?:AppDbContext|I\w*Repository)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex AsyncVoid() => new(@"\basync\s+void\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex Scanned() => new(@"\[\s*ScopedService(?:Attribute)?(?:\([^]]*\))?\s*\]\s*(?:\[[^]]+\]\s*)*(?:\w+\s+)*class\s+(\w+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static Regex ExplicitDI() => new(@"\bAddScoped\s*<\s*[\w.]+\s*,\s*(\w+)\s*>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
