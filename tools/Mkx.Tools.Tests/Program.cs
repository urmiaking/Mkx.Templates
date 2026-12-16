using System.Security.Cryptography;
using System.Text;
using System.Collections.Concurrent;
using System.Text.Json;
using Mkx.Tools;

using var fixture = new Fixture();
var ws = fixture.Workspace;
var tests = new List<(string Name, Func<Task> Run)>();
void Test(string name, Action body) => tests.Add((name, () => { body(); return Task.CompletedTask; }));
void AsyncTest(string name, Func<Task> body) => tests.Add((name, body));
static void Assert(bool ok, string reason = "Assertion failed.") { if (!ok) throw new InvalidOperationException(reason); }
static void Reject(Action body)
{
    try { body(); }
    catch (UsageException) { return; }
    throw new InvalidOperationException("Expected usage rejection.");
}

Test("glob recursion, basename and nonmatches", () =>
{
    Assert(Glob.Match("src/**/Feature*.cs", "src/Feature.cs"));
    Assert(Glob.Match("src/**/Feature*.cs", "src/client/a/FeatureB.cs"));
    Assert(!Glob.Match("src/*/Feature.cs", "src/a/b/Feature.cs"));
    Assert(!Glob.Match("src/**/Feature*.cs", "obj/Feature.cs"));
});
Test("path traversal/control/encoding", () =>
{
    foreach (var path in new[] { "../x", "/root", @"C:\root", @"foo\..\bar", "a//x", "a\nx" })
        Reject(() => PathSafety.Inside(ws.Root, path));
    Assert(PathSafety.Normalize(@"src\Feature.cs") == "src/Feature.cs");
    Assert(PathSafety.IsWithin(ws.Root, PathSafety.Inside(ws.Root, "src/الف.cs")));
});
Test("Git NUL statuses include rename and deleted", () =>
{
    var result = GitChanges.Parse("M\0a.cs\0R100\0old.cs\0new.cs\0D\0gone.cs\0", "staged").ToArray();
    Assert(result.Length == 4 && result[1] == ("old.cs", "staged:renamed-from") && result[3] == ("gone.cs", "staged:D"));
    Reject(() => GitChanges.Parse("M\0a.cs", "bad").ToArray());
});
AsyncTest("actual Git staged, modified, untracked, renamed and base", async () =>
{
    using var local = new Fixture();
    var x = local.Workspace;
    var cmd = new ProcessRunner();
    async Task Git(params string[] args)
    {
        var r = await cmd.Run("git", args, x.Root, 4000, TimeSpan.FromSeconds(15), CancellationToken.None);
        Assert(r.ExitCode == 0, r.Stderr);
    }
    await Git("init", "-q");
    local.Write("old-file.txt", "old"); local.Write("staged.txt", "initial"); local.Write("unstaged.txt", "initial");
    await Git("add", ".");
    await Git("-c", "user.email=fixture@example.invalid", "-c", "user.name=Mkx Fixture", "-c", "commit.gpgsign=false", "commit", "-qm", "baseline");
    await Git("tag", "fixture-base");
    await Git("mv", "old-file.txt", "moved-file.txt");
    local.Write("staged.txt", "changed staged"); await Git("add", "staged.txt");
    local.Write("unstaged.txt", "changed unstaged");
    local.Write("untracked.txt", "untracked");
    var actual = await GitChanges.Read(x, cmd, "fixture-base", [], CancellationToken.None);
    Assert(actual.Files.Single(f => f.Path == "old-file.txt").Kind.Contains("renamed-from"));
    Assert(actual.Files.Single(f => f.Path == "moved-file.txt").Kind.Contains("renamed-to"));
    Assert(actual.Files.Single(f => f.Path == "staged.txt").Kind.Contains("staged:M"));
    Assert(actual.Files.Single(f => f.Path == "unstaged.txt").Kind.Contains("unstaged:M"));
    Assert(actual.Files.Single(f => f.Path == "untracked.txt").Kind == "untracked");
});
ChangeSet Changes(params string[] paths) => new("fixture", paths.Select(x => new ChangedPath(x, "unstaged:M")).ToArray(), false);
VerificationPlan Plan(ChangeSet set, Graph? graph = null, string mode = "plan") =>
    VerifyCommand.Build(ws, set, VerifyCommand.Classify(ws, set), graph, mode, null);
Test("docs skip builds, explicit full does not", () =>
{
    var docs = Changes("docs/ai/NOTES.md");
    Assert(Plan(docs).Steps.Count == 0);
    Assert(Plan(docs, mode: "full").Steps.Count == 3 && Plan(docs, mode: "full").Configuration == "Release");
});
Test("Node-only change executes matching test and never dotnet", () =>
{
    var p = Plan(Changes("src/Demo.Server/wwwroot/widget.js"));
    Assert(p.Scope == "focused" && p.Steps.Single().Kind == "node-test" && p.NodeTests.Single() == "Tests/browser/widget.test.mjs");
});
Test("targeted C# change builds once and only runs mapped test class", () =>
{
    var p = Plan(Changes("src/Demo.Domain/Feature.cs"), fixture.Graph);
    Assert(p.Scope == "focused" && p.Steps.Select(x => x.Kind).SequenceEqual(["build", "dotnet-test"]));
    Assert(p.BuildTargets.Single() == "Tests/Demo.Tests/Demo.Tests.csproj");
    Assert(p.Steps[1].Arguments.Contains("--no-build") && p.Steps[1].Arguments.Contains("/*/*/FeatureTests/*"));
});
Test("multiple mapped classes produce separate MTP OR selectors", () =>
{
    var set = Changes("src/Demo.Domain/Feature.cs");
    var c = VerifyCommand.Classify(ws, set) with { Classes = ["Demo.Domain.A", "FeatureTests"] };
    var plan = VerifyCommand.Build(ws, set, c, fixture.Graph, "plan", null);
    Assert(plan.Steps[1].Arguments.TakeLast(3).SequenceEqual(["--filter-query", "/*/Demo.Domain/A/*", "/*/*/FeatureTests/*"]));
});
Test("test-only class target honors actual namespace", () =>
{
    var p = Plan(Changes("Tests/Demo.Tests/OwnTests.cs"), fixture.Graph);
    Assert(p.TestClasses.Single() == "Demo.Tests.OwnTests");
    Assert(p.Steps[1].Arguments.Contains("/*/Demo.Tests/OwnTests/*"));
});
Test("unknown risk, deletion, rename and uncertain graph escalate", () =>
{
    foreach (var p in new[] { "src/Demo.Domain/Unknown.cs", "src/Demo.Server/wwwroot/service-worker.js", "src/Shared/Authorization/AppPolicies.cs", "Directory.Packages.props" })
        Assert(Plan(Changes(p), fixture.Graph).Scope == "full", p);
    var delete = new ChangeSet("rev", [new("src/Demo.Domain/Feature.cs", "base:D")], false);
    Assert(Plan(delete, fixture.Graph).Scope == "full");
    Assert(Plan(Changes("src/Demo.Domain/Feature.cs"), new Graph([], ["unknown"])).Scope == "full");
    Assert(Plan(new ChangeSet("rev", [], true)).Scope == "full");
    Assert(Plan(new ChangeSet("rev", [new("scripts/verify-template.ps1", "staged:M", true)], false, TemplateRepository: true)).ManualChecks.Count == 1);
});
Test("TRX requires nonzero executed count", () =>
{
    var dir = Path.Combine(ws.Root, "trx");
    Directory.CreateDirectory(dir);
    Assert(VerifyCommand.CountTrx(dir) == 0);
    File.WriteAllText(Path.Combine(dir, "tests.trx"), """<TestRun xmlns="http://example.invalid"><ResultSummary><Counters executed="7" total="8"/></ResultSummary></TestRun>""");
    Assert(VerifyCommand.CountTrx(dir) == 7);
});
Test("project graph reverse dependency reaches downstream test", () =>
{
    var domain = ws.Projects.Single(p => p.Role == "domain");
    Assert(fixture.Graph.ReverseClosure([domain]).Count == 2);
    Assert(fixture.Graph.Reaches("Tests/Demo.Tests/Demo.Tests.csproj", domain.Path));
});
Test("guard flags real dependency, API literals and missing policy; ignores comment", () =>
{
    var list = new SourceCatalog.Inventory(["src/Demo.Server/Controllers/Bad.cs","src/Demo.Server/Controllers/Good.cs","src/Demo.Shared/Authorization/AppPolicyProvider.cs"], false);
    fixture.Write(list.Files[0], """[Route("/api/sample")] [Authorize(Policy = AppPolicies.Example.Missing)] class Bad(AppDbContext db) { async void X() { } }""");
    fixture.Write(list.Files[1], """[Route(SharedRoutes.Api)] class Good { /* async void NotCode(){} */ string x = "IWidgetRepository"; }""");
    fixture.Write(list.Files[2], "yield return PolicyDefinition.Build(AppPolicies.Example.View, \"test\");");
    var domain = fixture.Graph.Projects.Single(x => x.Project.Role == "domain");
    var wrong = new Graph(fixture.Graph.Projects.Select(x => x == domain ? x with { References = ["src/Demo.Server/Demo.Server.csproj"] } : x).ToArray(), []);
    var diagnostics = Guard.Examine(ws, wrong, list, CancellationToken.None);
    Assert(diagnostics.Select(x => x.Rule).ToHashSet().SetEquals(["MKX001","MKX002","MKX003","MKX004","MKX005"]));
    Assert(diagnostics.All(x => !x.Path.EndsWith("Good.cs")));
});
Test("context deduplicates guide paths and rejects sensitive scope", () =>
{
    Assert(!SourceCatalog.Allowed("src/secrets/leak.cs"));
    Assert(!SourceCatalog.Allowed("src/Server/bin/X.razor"));
    var result = ContextCommand.Select(ws, ["src/Demo.Domain/Feature.cs", "src/Demo.Server/Controllers/FeatureController.cs", "src/Demo.Server/Other.cs"], Changes(), "Feature");
    Assert(result.Count == 2 && result[0].Path == "src/Demo.Domain/Feature.cs");
});
Test("context prioritizes entry points across layers for a broad feature", () =>
{
    var files = new[] { "Tests/Demo.Tests/OrdersApprovalTests.cs", "src/Demo.Server/Controllers/SalesOrdersController.cs",
        "src/Demo.Server/Controllers/OrderAccessController.cs", "src/Demo.Domain/SalesOrder.cs", "src/Demo.Shared/Orders/Rules.cs" };
    var selected = ContextCommand.Select(ws, files, Changes(), "Orders").Take(4).Select(x => x.Path).ToArray();
    Assert(selected.Contains(files[1]) && selected.Contains(files[3]) && !selected[0].StartsWith("Tests/"));
});
Test("provider revision and hash control staleness", () =>
{
    var rel = "src/Demo.Domain/Feature.cs";
    var txt = "class Feature {}";
    fixture.Write(rel, txt);
    string Index(string rev) => JsonSerializer.Serialize(new ExternalIndex(1, "graphify", rev,
        [new(rel, 1, "Feature", Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(txt))))]), Mkx.Tools.Program.Json);
    var file = fixture.Write("provider.json", Index("fixture"));
    var target = new HashSet<string>([rel], StringComparer.OrdinalIgnoreCase);
    Assert(ContextCommand.ReadProvider(ws, file, Changes(), target).Locations.Count == 1);
    Assert(ContextCommand.ReadProvider(ws, file, Changes() with { Revision = "elsewhere" }, target).Locations.Count == 0);
    fixture.Write(rel, txt + "\n// changed");
    Assert(ContextCommand.ReadProvider(ws, file, Changes(), target).Notice!.Contains("stale"));
});
Test("scaffold handles rich inputs and rejects invalid and unsafe schema", () =>
{
    var input = new FeatureInput(1, "DeliveryNote", "DeliveryNotes", "delivery-notes", "بارنامه",
        [new("Name", "string", "نام", Required: true, MaxLength: 80, Search: true, Sort: true),
         new("ParentId", "reference", "والد", Reference: new("DeliveryNote")),
         new("Priority", "decimal", "اولویت", Min: -.125m, Max: 10)], Ui: new());
    var spec = FeatureSpec.Validate(input);
    Assert(spec.List && spec.Create && spec.Delete && spec.ViewPolicy == "AppPolicies.DeliveryNotes.View");
    Reject(() => FeatureSpec.Validate(input with { Route = "../outside" }));
    Reject(() => FeatureSpec.Validate(input with { Label = "@unsafe" }));
    Reject(() => FeatureSpec.Validate(input with { Fields = [input.Fields[0], input.Fields[0]] }));
    Reject(() => FeatureSpec.Validate(input with { Fields = [new("Qty", "integer", "تعداد", Min: 1.2m)] }));
    Reject(() => FeatureSpec.Validate(input with { Permissions = new("anonymous") }));
    Reject(() => FeatureSpec.Validate(input with { Operations = ["create"], Ui = new() }));
    Assert(FeatureSpec.Validate(input with { Operations = ["get"], Ui = null }).Ui.Enabled == false);
});
Test("scaffold preview, apply, idempotence, and preservation of custom changes", () =>
{
    var first = new Artifact("domain", "src/Demo.Domain/NewRecord.cs", "class NewRecord {}\n");
    var central = "src/Demo.Shared/Registry.cs";
    fixture.Write(central, "before");
    var patch = new Artifact("contracts", central, "after", true, "before");
    Artifact[] all = [first, patch];
    var plan = Scaffold.Inspect(ws, all);
    Assert(plan.Select(x => x.Action).SequenceEqual(["create", "patch"]));
    Assert(!File.Exists(PathSafety.Inside(ws.Root, first.Path)));
    Scaffold.Apply(ws, all, plan, CancellationToken.None);
    Assert(Scaffold.Inspect(ws, all).All(x => x.Action == "unchanged"));
    fixture.Write(first.Path, "user text");
    Assert(Scaffold.Inspect(ws, all)[0].Action == "conflict");
    Assert(File.ReadAllText(PathSafety.Inside(ws.Root, first.Path)) == "user text");
});
Test("late write conflict rolls back only files created by the current attempt", () =>
{
    var missing = new Artifact("domain", "src/Demo.Domain/Temporary.cs", "temporary");
    var second = new Artifact("domain", "src/Demo.Domain/Existing.cs", "new");
    Artifact[] both = [missing, second];
    var plan = Scaffold.Inspect(ws, both);
    fixture.Write(second.Path, "user appeared later");
    try { Scaffold.Apply(ws, both, plan, CancellationToken.None); throw new InvalidOperationException("Expected conflict"); }
    catch (IOException) { }
    Assert(!File.Exists(PathSafety.Inside(ws.Root, missing.Path)));
    Assert(File.ReadAllText(PathSafety.Inside(ws.Root, second.Path)) == "user appeared later");
});

static async Task<(int Code, JsonDocument Json)> Capture(Func<Task<int>> body)
{
    using var output = new StringWriter();
    var prior = Console.Out;
    try
    {
        Console.SetOut(output);
        var code = await body();
        return (code, JsonDocument.Parse(output.ToString()));
    }
    finally { Console.SetOut(prior); }
}
AsyncTest("explicit review stays local and unavailable Git cannot claim a clean checkout", async () =>
{
    using var local = new Fixture();
    local.Write("docs/ai/Review.md", "doc");
    var runner = new RecordingRunner((_, _, _) => Task.FromResult(new ProcessResult(128, "", "Not a repository", 0, false)));
    var explicitArgs = new Arguments(["--smart", "--file", "docs/ai/Review.md"], "--file", "--smart");
    var (code, json) = await Capture(() => VerifyCommand.Run(local.Workspace, explicitArgs, runner, true, CancellationToken.None));
    using (json)
    {
        Assert(code == 0 && json.RootElement.GetProperty("status").GetString() == "review-only");
        Assert(json.RootElement.GetProperty("plan").GetProperty("changeBasis").GetString() == "explicit-paths");
    }
    Assert(runner.Seen.IsEmpty, "Known explicit docs unexpectedly call Git or .NET.");
    var missing = await GitChanges.Read(local.Workspace, runner, null, ["docs/ai/Missing.md"], CancellationToken.None);
    Assert(VerifyCommand.Classify(local.Workspace, missing).Scope == "full");
    var unknown = await GitChanges.Read(local.Workspace, runner, null, [], CancellationToken.None);
    Assert(unknown.Truncated && VerifyCommand.Classify(local.Workspace, unknown).Scope == "full");
});
Test("Git v2 conflict, rename and filenames with spaces preserve evidence", () =>
{
    var sha = new string('a', 40);
    var row = "# branch.oid " + sha + "\0" +
              $"2 RM N... 100644 100644 100644 {sha} {sha} R100 there now.cs\0came from.cs\0" +
              $"u UU N... 100644 100644 100644 100644 {sha} {sha} {sha} conflict.cs\0";
    var git = GitChanges.ParseStatus(row);
    Assert(git.Revision == sha && git.Changes.Contains(("came from.cs", "staged:renamed-from")) &&
        git.Changes.Contains(("there now.cs", "unstaged:M")) && git.Changes.Last().Kind == "worktree:conflict");
    Assert(Plan(new ChangeSet(sha, [new("conflict.cs", "worktree:conflict")], false)).Scope == "blocked");
    Reject(() => GitChanges.ParseStatus(row.TrimEnd('\0')));
});
Test("packaging and tool gates do not imply redundant application checks", () =>
{
    var template = new ChangeSet("rev", [new("scripts/verify-template.ps1", "staged:M", true), new("src/Demo.Domain/Feature.cs", "staged:M")], false, TemplateRepository: true);
    var tool = new ChangeSet("rev", [new("tools/Mkx.Tools/Program.cs", "unstaged:M", true)], false, TemplateRepository: true);
    var p = Plan(template, fixture.Graph);
    Assert(p.Scope == "repository-gate" && p.Steps.Count == 0 && p.ManualChecks.Single().Contains("verify-template.ps1"));
    Assert(Plan(template, fixture.Graph, mode: "full").Steps.Count == 3);
    Assert(Plan(template with { TemplateRepository = false }, fixture.Graph).Scope == "full");
    var t = Plan(tool, fixture.Graph);
    Assert(t.Scope == "review" && t.Steps.Count == 0 && t.ManualChecks.Single().Contains("verify-tools.ps1"));
});
Test("stale node mapping and multiple test projects conservatively use all available gates", () =>
{
    var set = Changes("src/Demo.Domain/Feature.cs");
    var p = VerifyCommand.Build(ws, set, VerifyCommand.Classify(ws, set) with { Nodes = ["Tests/browser/removed.test.mjs"] },
        fixture.Graph, "plan", null);
    Assert(p.Scope == "full" && p.NodeTests.SequenceEqual(["Tests/browser/widget.test.mjs"]));
    var second = new GraphProject(new("Tests/Other.Tests/Other.Tests.csproj", "Other.Tests", "tests"), "Other.Tests", "Other.Tests",
        true, ["src/Demo.Domain/Demo.Domain.csproj"]);
    var graph = fixture.Graph with { Projects = [.. fixture.Graph.Projects, second] };
    p = Plan(set, graph);
    Assert(p.Scope == "full" && p.TestClasses.Count == 0 && p.NodeTests.Count == 1);
});
AsyncTest("full verification skips discovery, builds once, and retains .NET and Node evidence", async () =>
{
    using var local = new Fixture();
    var runner = new RecordingRunner((exe, args, _) =>
    {
        if (exe == "dotnet" && args[0] == "test")
        {
            var reports = args.SkipWhile(x => x != "--results-directory").Skip(1).First();
            Directory.CreateDirectory(reports);
            File.WriteAllText(Path.Combine(reports, "test.trx"),
                """<TestRun><ResultSummary><Counters executed="7"/></ResultSummary></TestRun>""");
        }
        return Task.FromResult(new ProcessResult(0, exe == "node" ? "# tests 2\n" : "", "", 0, false));
    });
    var args = new Arguments(["--full", "--log-dir", Path.Combine(local.Workspace.Root, "logs")], "--log-dir", "--full");
    var (code, json) = await Capture(() => VerifyCommand.Run(local.Workspace, args, runner, true, CancellationToken.None));
    using (json)
    {
        Assert(code == 0 && json.RootElement.GetProperty("status").GetString() == "passed");
        Assert(json.RootElement.GetProperty("plan").GetProperty("changeBasis").GetString() == "all");
        var rows = json.RootElement.GetProperty("results").EnumerateArray().ToArray();
        Assert(rows.Length == 3 && rows[1].GetProperty("tests").GetInt32() == 7 && rows[2].GetProperty("tests").GetInt32() == 2);
    }
    Assert(runner.Seen.Select(x => x[0] + ":" + x[1]).SequenceEqual(["dotnet:build", "dotnet:test", "node:--test"]));
});
AsyncTest("a local test failure stops once; it is not masked by a full rerun", async () =>
{
    using var local = new Fixture();
    local.Write("src/Demo.Server/wwwroot/widget.js", "// local");
    var runner = new RecordingRunner((_, _, _) => Task.FromResult(new ProcessResult(1, "", "fixture failure", 0, false)));
    var args = new Arguments(["--smart", "--file", "src/Demo.Server/wwwroot/widget.js", "--log-dir",
        Path.Combine(local.Workspace.Root, "logs")], "--file --log-dir", "--smart");
    var (code, json) = await Capture(() => VerifyCommand.Run(local.Workspace, args, runner, true, CancellationToken.None));
    using (json) Assert(code == 1 && json.RootElement.GetProperty("status").GetString() == "failed" &&
        json.RootElement.GetProperty("results").GetArrayLength() == 1);
    Assert(runner.Seen.Single()[0] == "node");
});
AsyncTest("graph deadline and malformed MSBuild metadata remain incomplete, not falsely focused", async () =>
{
    var slow = new RecordingRunner(async (_, _, token) =>
    {
        await Task.Delay(TimeSpan.FromSeconds(5), token);
        return new ProcessResult(0, "{}", "", 0, false);
    });
    var expired = await MsBuildGraph.Read(ws, slow, "Debug", CancellationToken.None, TimeSpan.FromMilliseconds(30));
    Assert(!expired.Complete && expired.Incomplete.Single().Contains("budget"));
    var malformed = new RecordingRunner((_, _, _) => Task.FromResult(new ProcessResult(0, """{"Properties":{}}""", "", 0, false)));
    Assert(!(await MsBuildGraph.Read(ws, malformed, "Debug", CancellationToken.None)).Complete);
});
AsyncTest("native feature and changed context do not run each other's discovery", async () =>
{
    using var local = new Fixture();
    const string name = "src/Demo.Domain/Feature.cs";
    local.Write(name, "public sealed class Feature { }");
    var sha = new string('a', 40);
    var runner = new RecordingRunner((_, args, _) => Task.FromResult(new ProcessResult(0,
        args.Contains("status") ? "# branch.oid " + sha + "\0? " + name + "\0" :
        args.Contains("ls-files") ? name + "\0" : local.Workspace.Root + "\n", "", 0, false)));
    var feature = new Arguments(["--feature", "Feature"], "--feature", "");
    var (code, packet) = await Capture(() => ContextCommand.Run(local.Workspace, feature, runner, true, CancellationToken.None));
    using (packet)
    {
        Assert(code == 0 && packet.RootElement.GetProperty("hasWorkingChanges").ValueKind == JsonValueKind.Null);
        Assert(packet.RootElement.GetProperty("locations")[0].GetProperty("evidence").GetString() == "declaration-text");
    }
    Assert(runner.Seen.Single().Contains("ls-files"));
    runner.Seen.Clear();
    var changed = new Arguments(["--changed"], "", "--changed");
    (code, packet) = await Capture(() => ContextCommand.Run(local.Workspace, changed, runner, true, CancellationToken.None));
    using (packet) Assert(code == 0 && packet.RootElement.GetProperty("hasWorkingChanges").GetBoolean() &&
        packet.RootElement.GetProperty("locations")[0].GetProperty("path").GetString() == name);
    Assert(runner.Seen.Count == 2 && !runner.Seen.Any(a => a.Contains("ls-files")));
});
Test("oversized Unicode context has a real byte limit and never claims omitted locations", () =>
{
    var paths = Enumerable.Range(0, 15).Select(n => new Location(
        "src/" + new string('ژ', 320) + n + ".cs", 1, "Foo", "declaration-text")).ToArray();
    var packet = new ContextPacket("ok", null, null, "آزمون", "Demo.slnx", "source-paths", "some-source-anchors",
        "Inspect source.", [], [], [], paths, paths.Length, false, null, [], 0);
    var fitted = ContextCommand.Fit(packet, 1024);
    Assert(fitted.Partial && fitted.Status == "incomplete" && fitted.Confidence == "no-location" && fitted.Locations.Count == 0);
    Assert(JsonSerializer.SerializeToUtf8Bytes(fitted, Mkx.Tools.Program.Json).Length <= 1024);
});
Test("malformed graph packets and comment masquerading as a declaration fall back locally", () =>
{
    using var local = new Fixture();
    const string rel = "src/Demo.Domain/Feature.cs";
    const string text = "/*\npublic class Feature { }\n*/\npublic class Feature { }";
    local.Write(rel, text);
    var target = new HashSet<string>([rel], StringComparer.Ordinal);
    var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    var packet = local.Write("provider.json", "{invalid");
    var invalid = ContextCommand.ReadProvider(local.Workspace, packet, Changes(), target);
    Assert(invalid.Locations.Count == 0 && invalid.Notice!.Contains("direct local"));
    string Packet(params ProviderLocation[] locations) => JsonSerializer.Serialize(new ExternalIndex(1, "graphify", "fixture", locations), Mkx.Tools.Program.Json);
    local.Write("provider.json", Packet(new(rel, 2, "Feature", sha), new("src/../../Outside.cs", 1, "Feature", sha), new(rel, 4, "Feature", sha)));
    var verified = ContextCommand.ReadProvider(local.Workspace, packet, Changes(), target);
    Assert(verified.Locations.Single().Value.Line == 4 && verified.Notice!.Contains("2 stale/invalid"));
});
Test("scaffold plan is deterministic but changes with a shared patch or output", () =>
{
    var output = new Artifact("domain", "src/Demo.Domain/New.cs", "class New {}\n");
    var patch = new Artifact("contracts", "src/Demo.Shared/Registry.cs", "after", true, "before");
    var a = new FileIntent(output.Kind, output.Path, "create");
    var b = new FileIntent(patch.Kind, patch.Path, "patch");
    var plan = Scaffold.PlanId("New", ["domain", "contracts"], [output, patch], [a, b]);
    Assert(plan.Length == 64 && plan == Scaffold.PlanId("New", ["contracts", "domain"], [patch, output], [b, a]));
    Assert(plan != Scaffold.PlanId("New", ["domain", "contracts"], [output, patch with { Before = "concurrent" }], [a, b]));
    Assert(plan != Scaffold.PlanId("New", ["domain", "contracts"], [output with { Content = "modified" }, patch], [a, b]));
});

AsyncTest("domain-only scaffold needs no other layers, policies or writes", ScaffoldScopeTests.DomainOnly);

var pass = 0;
foreach (var test in tests)
{
    try { await test.Run(); pass++; Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception e) { Console.Error.WriteLine($"FAIL {test.Name}: {e}"); }
}
Console.WriteLine($"Mkx.Tools: {pass}/{tests.Count} tests passed.");
return pass == tests.Count && pass != 0 ? 0 : 1;

sealed class Fixture : IDisposable
{
    internal Workspace Workspace { get; }
    internal Graph Graph { get; }
    private readonly string root = Path.Combine(Path.GetTempPath(), "mkx-tool-tests-" + Guid.NewGuid().ToString("N"));
    internal Fixture()
    {
        var names = new[] { "src/Demo.Domain/Demo.Domain.csproj", "src/Demo.Server/Demo.Server.csproj", "src/Demo.Shared/Demo.Shared.csproj", "Tests/Demo.Tests/Demo.Tests.csproj" };
        foreach (var p in names) Write(p, """<Project Sdk="Microsoft.NET.Sdk"/>""");
        var sln = Write("Demo.slnx", "<Solution>" + string.Concat(names.Select(p => $"<Project Path=\"{p}\" />")) + "</Solution>");
        Write("Tests/browser/widget.test.mjs", "// fixture");
        Write("Tests/Demo.Tests/OwnTests.cs", "namespace Demo.Tests;\npublic class OwnTests\n{\n    [Fact]\n    public void Check() { }\n}\n");
        Write("mkx.project.json", """
            {"schemaVersion":1,"verification":[
              {"id":"Fixture","paths":["src/**/Feature.cs"],"testClasses":["FeatureTests"]},
              {"id":"Widget","paths":["src/**/widget.js"],"nodeTests":["Tests/browser/widget.test.mjs"]}],
              "features":[{"name":"Feature","paths":["src/**/Feature*"]}]}
            """);
        Workspace = Workspace.Load(root, sln);
        Graph = new Graph(Workspace.Projects.Select(p => new GraphProject(p, p.Name, p.Name, p.Role == "tests",
            p.Role == "tests" ? [names[0]] : [])).ToArray(), []);
    }
    internal string Write(string path, string text)
    {
        var fullPath = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, text);
        return fullPath;
    }
    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

sealed class RecordingRunner(Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcessResult>> execute) : IProcessRunner
{
    internal readonly ConcurrentQueue<string[]> Seen = new();
    public Task<ProcessResult> Run(string file, IReadOnlyList<string> args, string cwd, int maxChars, TimeSpan timeout,
        CancellationToken cancellation, string? log = null)
    {
        Seen.Enqueue([file, .. args]);
        return execute(file, args, cancellation);
    }
}
