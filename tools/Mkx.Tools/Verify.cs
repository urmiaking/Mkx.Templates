using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Mkx.Tools;

internal sealed record VerificationStep(string Kind, string Exe, IReadOnlyList<string> Arguments, string Reason);
internal sealed record VerificationPlan(string Mode, string Scope, string Configuration, string Revision, int FileCount,
    IReadOnlyList<ChangedPath> Files, IReadOnlyList<string> BuildTargets, IReadOnlyList<string> TestClasses, IReadOnlyList<string> NodeTests,
    IReadOnlyList<VerificationStep> Steps, IReadOnlyList<string> Reasons, IReadOnlyList<string> ManualChecks,
    string ChangeBasis, bool DetailsOmitted = false);
internal sealed record CheckResult(string Kind, int ExitCode, double Seconds, int? Tests, string Log, string? Detail);

internal static partial class VerifyCommand
{
    internal static async Task<int> Run(Workspace ws, Arguments args, IProcessRunner runner, bool json, CancellationToken ct)
    {
        if (new[] { "--plan", "--smart", "--full" }.Count(args.Has) > 1) throw new UsageException("Choose one verification mode.");
        var mode = args.Has("--full") ? "full" : args.Has("--smart") ? "smart" : "plan";
        var requestedConfig = args.Value("--configuration");
        if (requestedConfig is not (null or "Debug" or "Release")) throw new UsageException("Configuration must be Debug or Release.");
        // Full does not need Git, an index or MSBuild graph discovery unless the caller wants diff-specific advice.
        var bypassDiscovery = mode == "full" && !args.Has("--base") && !args.Has("--file");
        var changes = bypassDiscovery
            ? new ChangeSet("not-inspected", [], false, Basis: "all")
            : await GitChanges.Read(ws, runner, args.Value("--base"), args.Many("--file"), ct);
        var possible = bypassDiscovery ? new Classification("full", true, [], [], []) : Classify(ws, changes);
        Graph? graph = null;
        var graphConfig = requestedConfig ?? "Debug";
        if (mode != "full" && possible.Scope == "focused" && possible.NeedsDotnet && !HasStaleNodeMapping(ws, possible))
            graph = await MsBuildGraph.Read(ws, runner, graphConfig, ct, TimeSpan.FromSeconds(15));
        var plan = Build(ws, changes, possible, graph, mode, requestedConfig, args.Has("--warnings-as-errors"));
        if (mode == "plan" || plan.Steps.Count == 0)
        {
            var otherGate = mode != "plan" && (plan.Scope == "repository-gate" ||
                plan.ManualChecks.Any(x => x.Contains("verify-tools.ps1", StringComparison.Ordinal)));
            var status = plan.Scope == "blocked" ? "blocked" : mode == "plan" ? null :
                otherGate ? "external-check-required" : plan.FileCount == 0 ? "no-changes" : "review-only";
            Emit(plan, json, status);
            return plan.Scope == "blocked" || otherGate ? 2 : 0;
        }

        var results = new List<CheckResult>();
        var clock = Stopwatch.StartNew();
        var artifactRoot = Path.GetFullPath(args.Value("--log-dir") ?? Path.Combine(Path.GetTempPath(), "mkx-verify"));
        var folder = Path.Combine(artifactRoot, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        foreach (var (step, index) in plan.Steps.Select((s, i) => (s, i)))
        {
            ct.ThrowIfCancellationRequested();
            var log = Path.Combine(folder, $"{index + 1:D2}-{step.Kind}.log");
            var reports = Path.Combine(folder, $"{index + 1:D2}-results");
            var values = step.Arguments.Select(x => x == "{results}" ? reports : x).ToArray();
            var run = await runner.Run(step.Exe, values, ws.Root, 96_000, TimeSpan.FromMinutes(15), ct, log);
            int? tests = null;
            string? detail = null;
            var exit = run.ExitCode;
            if (exit == 0 && step.Kind == "dotnet-test")
            {
                try
                {
                    var evidence = ReadTrx(reports);
                    tests = evidence.Executed;
                    var missing = plan.TestClasses.Where(selector => !evidence.Classes.Any(actual =>
                        actual.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                        (!selector.Contains('.') && actual.EndsWith("." + selector, StringComparison.OrdinalIgnoreCase)))).ToArray();
                    if (missing.Length != 0)
                    {
                        detail = "Mapped classes did not execute; fix the mapping or run full once: " + Program.Clip(string.Join(", ", missing), 280);
                        exit = 1;
                    }
                }
                catch (Exception e) when (e is IOException or System.Xml.XmlException or InvalidDataException)
                {
                    detail = "Missing or invalid TRX evidence.";
                    exit = 1;
                }
                if (tests == 0) { detail = "Zero .NET tests executed."; exit = 1; }
            }
            if (exit == 0 && step.Kind == "node-test")
            {
                var summary = NodeCount().Matches(run.Stdout).LastOrDefault();
                if (summary is null && run.Truncated)
                {
                    // Read the end only; node prints the test totals after result lines.
                    using var fs = File.OpenRead(log);
                    fs.Seek(Math.Max(0, fs.Length - 4096), SeekOrigin.Begin);
                    using var rd = new StreamReader(fs);
                    summary = NodeCount().Matches(rd.ReadToEnd()).LastOrDefault();
                }
                tests = summary is null ? 0 : int.Parse(summary.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (tests == 0) { detail = "Zero Node tests executed or no TAP summary."; exit = 1; }
            }
            if (exit != 0 && detail is null) detail = exit == 124 ? "Command timed out." : "Command failed; see separate stdout/stderr logs.";
            results.Add(new(step.Kind, exit, Math.Round(run.Seconds, 2), tests, log, detail));
            if (exit != 0) break;
        }
        var ok = results.Count == plan.Steps.Count && results.All(r => r.ExitCode == 0);
        Emit(plan, json, ok ? "passed" : "failed", results, Math.Round(clock.Elapsed.TotalSeconds, 2), folder);
        return ok ? 0 : 1;
    }

    [GeneratedRegex(@"(?m)^#\s+tests\s+(\d+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NodeCount();

    internal sealed record TrxEvidence(int Executed, IReadOnlySet<string> Classes);
    internal static int CountTrx(string folder) => ReadTrx(folder).Executed;
    internal static TrxEvidence ReadTrx(string folder)
    {
        var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return new(0, classes);
        var count = 0;
        foreach (var path in Directory.EnumerateFiles(folder, "*.trx", SearchOption.AllDirectories).Take(100))
        {
            var doc = XDocument.Load(path);
            var counters = doc.Descendants().Where(x => x.Name.LocalName == "ResultSummary").Elements().SingleOrDefault(x => x.Name.LocalName == "Counters");
            if (int.TryParse(counters?.Attribute("executed")?.Value, out var actual) && actual > 0)
                count = checked(count + actual);
            var executed = doc.Descendants().Where(x => x.Name.LocalName == "UnitTestResult" &&
                x.Attribute("outcome")?.Value is not (null or "NotExecuted" or "Skipped"))
                .Select(x => x.Attribute("testId")?.Value).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in doc.Descendants().Where(x => x.Name.LocalName == "UnitTest" && x.Attribute("id")?.Value is { } id && executed.Contains(id)))
                foreach (var name in item.Elements().Where(x => x.Name.LocalName == "TestMethod").Select(x => x.Attribute("className")?.Value).OfType<string>())
                    classes.Add(name);
        }
        return new(count, classes);
    }

    internal sealed record Classification(string Scope, bool NeedsDotnet, IReadOnlyList<string> Classes, IReadOnlyList<string> Nodes, IReadOnlyList<string> Reasons);

    internal static Classification Classify(Workspace ws, ChangeSet sets)
    {
        if (sets.Files.Any(f => f.Kind.Contains(":conflict", StringComparison.Ordinal)))
            return new("blocked", false, [], [], ["Resolve the unmerged Git paths before verifying this diff."]);
        if (sets.Truncated || sets.Files.Count > 500) return new("full", true, [], [],
            [sets.Notice ?? "Change inventory is incomplete or exceeded the focused planning budget."]);
        if (sets.Files.Count == 0)
            return new("review", false, [], [], [sets.Notice ?? "No changed files. Request --full for a release or a clean checkout smoke."]);

        var classes = new HashSet<string>(StringComparer.Ordinal);
        var nodes = new HashSet<string>(StringComparer.Ordinal);
        var reasons = new HashSet<string>(StringComparer.Ordinal);
        if (sets.Notice is { } notice) reasons.Add(notice);
        var needDotnet = false;
        var packageGate = false;
        var scope = "review";
        foreach (var item in sets.Files)
        {
            var p = item.Path;
            var lower = p.ToLowerInvariant();
            if (item.OutsideWorkspace)
            {
                if (sets.TemplateRepository && IsToolMaintainerPath(p))
                    reasons.Add("Developer tooling changed; run repository verify-tools.ps1, not an unrelated application build.");
                else if (!lower.EndsWith(".md", StringComparison.Ordinal))
                {
                    if (sets.TemplateRepository)
                    {
                        packageGate = true;
                        reasons.Add("Template packaging or repository infrastructure changed; use repository verify-template.ps1.");
                    }
                    else
                    {
                        scope = "full";
                        reasons.Add("Non-documentation changed outside this solution; check other affected workspaces separately.");
                    }
                }
                else reasons.Add("Repository-only documentation needs review, not an application build.");
                continue;
            }
            if (item.Kind == "explicit:D")
            {
                scope = "full";
                reasons.Add("An explicit path is missing; it may have been deleted, renamed or misspelled.");
                continue;
            }
            if (lower.EndsWith(".md") && !lower.StartsWith("src/"))
            {
                reasons.Add("Documentation-only paths need review, not builds.");
                continue;
            }
            if (IsCrossCutting(p))
            {
                scope = "full";
                reasons.Add("Cross-cutting project, security, EF, PWA or verification inputs changed.");
                continue;
            }
            if (item.Kind.Split('+').Any(kind => kind.EndsWith(":D", StringComparison.Ordinal) || kind.EndsWith(":T", StringComparison.Ordinal)
                || kind.Contains(":renamed-", StringComparison.Ordinal) || kind.Contains(":copied-", StringComparison.Ordinal)))
            {
                scope = "full";
                reasons.Add("Deleted, renamed, copied or type-changed input triggers conservative verification.");
                continue;
            }
            var rules = (ws.Contract.Verification ?? []).Where(r => r.Paths.Any(g => Glob.Match(g, p))).ToArray();
            foreach (var r in rules)
            {
                foreach (var x in r.TestClasses ?? []) classes.Add(x);
                foreach (var x in r.NodeTests ?? []) nodes.Add(x);
                reasons.Add("Mapped change: " + r.Id + ".");
            }
            if (p.StartsWith("Tests/browser/", StringComparison.Ordinal) && p.EndsWith(".test.mjs", StringComparison.Ordinal))
            {
                nodes.Add(p);
                if (scope == "review") scope = "focused";
                continue;
            }
            var owner = ws.Owner(p);
            if (owner?.Role == "tests" && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(PathSafety.Inside(ws.Root, p)))
            {
                var declaration = TryClass(PathSafety.ReadText(PathSafety.Inside(ws.Root, p), 220_000));
                if (declaration is not null)
                {
                    classes.Add(declaration);
                    reasons.Add("Changed test source targets its discovered class directly.");
                    needDotnet = true;
                    if (scope == "review") scope = "focused";
                    continue;
                }
            }
            var hasDotnet = rules.Any(r => r.TestClasses is { Length: > 0 });
            var hasNode = rules.Any(r => r.NodeTests is { Length: > 0 });
            var managed = lower.EndsWith(".cs") || lower.EndsWith(".razor") || lower.EndsWith(".cshtml") || lower.EndsWith(".resx");
            if ((owner is not null && hasDotnet) || (!managed && hasNode))
            {
                needDotnet |= hasDotnet || managed;
                if (scope == "review") scope = "focused";
            }
            else
            {
                scope = "full";
                reasons.Add("Some changed paths have no complete verification mapping.");
            }
        }
        if (scope == "focused" && (classes.Count > 40 || nodes.Count > 40))
        {
            scope = "full";
            reasons.Add("Focused selector inventory exceeded its budget; using the full solution.");
        }
        if (packageGate) scope = "repository-gate";
        return new(scope, needDotnet || scope == "full", classes.Order(StringComparer.Ordinal).ToArray(), nodes.Order(StringComparer.Ordinal).ToArray(),
            reasons.Order(StringComparer.Ordinal).Take(30).ToArray());
    }

    internal static VerificationPlan Build(Workspace ws, ChangeSet change, Classification c, Graph? graph, string mode, string? requestedConfig, bool warningsAsErrors = false)
    {
        var reasons = c.Reasons.ToList();
        var manual = new HashSet<string>(StringComparer.Ordinal);
        var scope = mode == "full" && c.Scope != "blocked" ? "full" : c.Scope;
        var configuration = requestedConfig ?? (scope == "full" ? "Release" : "Debug");

        if (mode == "full")
        {
            reasons.Insert(0, change.Basis == "all" ? "Full solution requested; diff and graph discovery were skipped." : "Full mode explicitly requested.");
            if (change.Basis == "all")
                manual.Add("A full solution run is not a template package, real browser, database deployment or business authorization check.");
        }
        if (scope == "focused" && HasStaleNodeMapping(ws, c))
        {
            scope = "full";
            configuration = requestedConfig ?? "Release";
            reasons.Add("Focused Node mapping is stale or broad; using the actual full test inventory.");
        }
        if (scope == "focused" && c.NeedsDotnet && (graph is null || !graph.Complete))
        {
            if (graph?.Incomplete.FirstOrDefault() is { } why && why.StartsWith("Project graph exceeded", StringComparison.Ordinal))
                reasons.Add(why);
            reasons.Add("Evaluated project graph is incomplete; testing the full solution.");
            scope = "full";
            configuration = requestedConfig ?? "Release";
        }
        IReadOnlyList<GraphProject> testProjects = [];
        if (scope == "focused" && c.NeedsDotnet && graph is not null)
        {
            var owners = change.Files.Where(f => !f.OutsideWorkspace).Select(f => ws.Owner(f.Path)).OfType<Project>().Distinct().ToArray();
            testProjects = graph.ReverseClosure(owners).Where(x => x.IsTest || x.Project.Role == "tests").ToArray();
            if (testProjects.Count != 1 || c.Classes.Count is < 1 or > 40)
            {
                scope = "full";
                configuration = requestedConfig ?? "Release";
                reasons.Add("Focused test mapping could not prove a runnable target; using full verification.");
            }
        }
        if (change.Files.Any(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || f.Path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
            manual.Add("Verify the real UI flow, RTL/responsive layout and keyboard/reduced motion as applicable.");
        if (change.Files.Any(f => ContainsAny(f.Path, "migration", "appdbcontext", "/configurations/")))
            manual.Add("Review migration Up/Down and verify pending model/SQL deployment as applicable; mkx never updates a database.");
        if (change.Files.Any(f => ContainsAny(f.Path, "service-worker", "offline", "pwa", "push-notification", "auth")))
            manual.Add("Verify relevant real browser/device/provider flows before release.");
        if (reasons.Any(x => x.Contains("verify-template.ps1", StringComparison.Ordinal)))
            manual.Add("Use scripts/verify-template.ps1 for the repository release gate; it already includes solution verification.");
        if (reasons.Any(x => x.Contains("verify-tools.ps1", StringComparison.Ordinal)))
            manual.Add("Use scripts/verify-tools.ps1 at the tools repository root.");
        if (scope == "full" && configuration == "Debug")
            manual.Add("This full Debug run does not replace required Release verification.");
        var project = scope == "focused" && testProjects.Count == 1 ? testProjects[0] : null;
        var args = new List<VerificationStep>();
        IReadOnlyList<string> buildTargets = [];
        IReadOnlyList<string> selectedClasses = [];
        IReadOnlyList<string> nodeTests = [];
        if (scope is "full" || (scope == "focused" && c.NeedsDotnet))
        {
            buildTargets = [project?.Project.Path ?? ws.Solution];
            args.Add(new("build", "dotnet", ["build", "./" + buildTargets[0], "-c", configuration, "--nologo", "--tl:off", .. (warningsAsErrors ? new[] { "-warnaserror" } : [])], project is null
                ? "Build the solution once." : "Build the test project and its evaluated dependencies once."));
            var dotnet = new List<string> { "test", project is null ? "--solution" : "--project", "./" + buildTargets[0], "-c", configuration,
                "--no-build", "--", "--results-directory", "{results}", "--report-xunit-trx" };
            if (project is not null)
            {
                selectedClasses = c.Classes;
                dotnet.Add("--filter-query");
                dotnet.AddRange(c.Classes.Select(BuildClassFilter));
            }
            args.Add(new("dotnet-test", "dotnet", dotnet, project is null
                ? "Use artifacts from the successful build in this run; require nonzero TRX execution."
                : "Run mapped xUnit classes against artifacts built in this run; require nonzero TRX execution."));
        }
        if (scope == "full")
        {
            var folder = Path.Combine(ws.Root, "Tests", "browser");
            if (Directory.Exists(folder))
                nodeTests = Directory.EnumerateFiles(folder, "*.test.mjs").Select(p => PathSafety.Relative(ws.Root, p)).Order(StringComparer.Ordinal).Take(101).ToArray();
            if (nodeTests.Count > 100) throw new UsageException("Too many Node suites; use repository full verification script.");
        }
        if (scope == "focused") nodeTests = c.Nodes;
        if (nodeTests.Count > 0)
        {
            foreach (var path in nodeTests)
                if (!UsableNodeTest(ws, path)) throw new UsageException($"Browser test is unavailable or not a regular local path: {path}.");
            args.Add(new("node-test", "node", ["--test", "--test-reporter=tap", .. nodeTests.Select(p => "./" + p)], scope == "full" ? "Run all dependency-free browser behavior unit suites." : "Run matching dependency-free browser behavior suites."));
        }
        return new(mode, scope, configuration, change.Revision, change.Files.Count, change.Files.Take(35).ToArray(), buildTargets, selectedClasses,
            nodeTests, args, reasons.Distinct().Take(30).ToArray(), manual.ToArray(), change.Basis);
    }

    private static bool IsToolMaintainerPath(string path) =>
        Glob.Match("tools/**", path) || path.ToLowerInvariant() is "scripts/verify-tools.ps1" or "scripts/benchmark-tools.ps1"
            or "scripts/import-mkx-provider-index.ps1" or ".github/workflows/verify-tools.yml" or ".github/workflows/publish-tools.yml";

    private static bool HasStaleNodeMapping(Workspace ws, Classification c) =>
        c.Nodes.Count > 40 || c.Nodes.Any(path => !UsableNodeTest(ws, path));

    private static bool UsableNodeTest(Workspace ws, string path)
    {
        try { return File.Exists(PathSafety.Inside(ws.Root, path)); }
        catch (UsageException) { return false; }
    }

    private static void Emit(VerificationPlan plan, bool json, string? status = null,
        IReadOnlyList<CheckResult>? results = null, double? seconds = null, string? logDirectory = null)
    {
        const int maxBytes = 8192;
        object Value(VerificationPlan p) => status is null ? p : new { status, plan = p, results = results ?? [], seconds, logDirectory };
        if (json)
        {
            if (JsonSerializer.SerializeToUtf8Bytes(Value(plan), Program.Json).Length > maxBytes)
                plan = Compact(plan);
            Program.Emit(Value(plan), "", true);
            return;
        }
        var human = Format(plan);
        if (Encoding.UTF8.GetByteCount(human) > maxBytes) human = Format(Compact(plan));
        var output = new StringBuilder(human);
        if (status is not null) output.AppendLine().AppendLine(status switch
        {
            "review-only" => "Review only. No automated check ran.",
            "no-changes" => "No changed files. No automated check ran.",
            "external-check-required" => "Use the listed repository gate. No redundant application check ran.",
            _ => char.ToUpperInvariant(status[0]) + status[1..] + "."
        });
        foreach (var r in results ?? [])
            output.AppendLine($"{r.Kind}: exit {r.ExitCode}, {r.Seconds:0.00}s{(r.Tests is { } n ? $", {n} tests" : "")}. {r.Detail}");
        if (logDirectory is not null) output.AppendLine($"Logs: {logDirectory}");
        Program.Emit(Value(plan), output.ToString(), false);
    }

    internal static VerificationPlan Compact(VerificationPlan plan) => plan with
    {
        Files = [], TestClasses = plan.TestClasses.Take(4).Select(x => Program.Clip(x, 120)).ToArray(), NodeTests = [],
        Steps = plan.Steps.Select(x => x with { Arguments = [] }).ToArray(),
        Reasons = plan.Reasons.Take(8).ToArray(), DetailsOmitted = true
    };

    private static string BuildClassFilter(string selector)
    {
        var split = selector.LastIndexOf('.');
        return split < 0 ? $"/*/*/{selector}/*" : $"/*/{selector[..split]}/{selector[(split + 1)..]}/*";
    }
    private static bool ContainsAny(string path, params string[] fragments)
        => fragments.Any(x => path.Contains(x, StringComparison.OrdinalIgnoreCase));
    private static bool IsCrossCutting(string p)
        => ContainsAny(p, "/migrations/", "AppDbContext", "/Configurations/", "/Authorization/", "ApiRoutes.cs", "ClientRoutes.cs",
            "ApiUrls.cs", "Authentication", "service-worker", "/offline-", "/offlineread", "/offline/", "appsettings", "Directory.Build",
            "Directory.Packages", "global.json", ".template.config/", ".github/", "Program.cs", "nuget.config", "/secrets/")
           || p.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase) || p.StartsWith("mkx.project", StringComparison.OrdinalIgnoreCase)
           || Regex.IsMatch(p, @"\.(csproj|fsproj|vbproj|sln|slnx|props|targets|lock\.json)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string? TryClass(string source)
    {
        var ns = Regex.Match(source, @"(?m)^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*[;{]");
        var classes = Regex.Matches(source, @"(?m)^\s*public\s+(?:(?:sealed|partial)\s+)*class\s+([A-Za-z_][A-Za-z0-9_]*)");
        var testMarker = Regex.IsMatch(source, @"(?m)^\s*\[(?:(?:Xunit\.)?(?:Fact|Theory))(?:[A-Za-z]*|[^\]]*)\]");
        if (!ns.Success || classes.Count != 1 || !testMarker) return null;
        var full = ns.Groups[1].Value + "." + classes[0].Groups[1].Value;
        return Identifier.Qualified(full) ? full : null;
    }

    internal static string Format(VerificationPlan plan)
    {
        StringBuilder b = new();
        b.AppendLine($"Verification: {plan.Scope} · {plan.Configuration} · {plan.FileCount} changed path(s) · {plan.ChangeBasis}");
        if (plan.DetailsOmitted) b.AppendLine("Detailed paths and command arguments exceeded the output budget; select a narrower scope if needed.");
        foreach (var reason in plan.Reasons) b.AppendLine("  " + reason);
        foreach (var step in plan.Steps)
            b.AppendLine($"{step.Exe} {string.Join(' ', step.Arguments.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}  # {step.Reason}");
        foreach (var manual in plan.ManualChecks) b.AppendLine("Additional evidence: " + manual);
        return b.ToString();
    }
}
