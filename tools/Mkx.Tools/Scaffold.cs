using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mkx.Tools;

internal sealed record FeatureInput(int SchemaVersion, string Entity, string Collection, string Route, string Label,
    FieldInput[] Fields, string[]? Operations = null, bool Concurrency = true, bool Audit = false, UiInput? Ui = null, PermissionInput? Permissions = null,
    string Identity = "guid-v7");

internal sealed record FieldInput(string Name, string Type, string Label, bool Required = false, int? MaxLength = null,
    decimal? Min = null, decimal? Max = null, bool Search = false, bool Sort = false, bool Filter = false,
    int? Lines = null, ReferenceInput? Reference = null);
internal sealed record ReferenceInput(string Entity, string? Namespace = null, string? KeyType = null);
internal sealed record UiInput(bool Enabled = true, bool Navigation = false, string[]? Columns = null);
internal sealed record PermissionInput(string Mode = "dedicated", string? View = null, string? Manage = null);
internal sealed record Artifact(string Kind, string Path, string Content, bool Patch = false, string? Before = null);
internal sealed record FileIntent(string Kind, string Path, string Action, string? Detail = null);

internal sealed class FeatureSpec
{
    internal readonly FeatureInput Input;
    internal string Entity => Input.Entity;
    internal string Collection => Input.Collection;
    internal string Route => Input.Route;
    internal string Label => Input.Label;
    internal bool Concurrency => Input.Concurrency;
    internal bool Audit => Input.Audit;
    internal bool HasView => List || Get;
    internal bool List => Actions.Contains("list");
    internal bool Get => Actions.Contains("get");
    internal bool Create => Actions.Contains("create");
    internal bool Update => Actions.Contains("update");
    internal bool Delete => Actions.Contains("delete");
    internal bool Writes => Create || Update || Delete;
    internal bool Edit => Create || Update;
    internal bool Dedicated => Permission.Mode == "dedicated";
    internal string ViewPolicy => Dedicated ? $"AppPolicies.{Collection}.View" : Permission.View!;
    internal string ManagePolicy => Dedicated ? $"AppPolicies.{Collection}.Manage" : Permission.Manage!;
    internal IReadOnlyList<FieldInput> Form => Input.Fields;
    internal IReadOnlyList<FieldInput> Browse => Input.Fields.Where(x => x.Filter).ToArray();
    internal IReadOnlyList<FieldInput> Columns => (Ui.Columns ?? Input.Fields.Take(4).Select(x => x.Name).ToArray()).Select(name => Input.Fields.Single(x => x.Name == name)).ToArray();
    internal readonly UiInput Ui;
    internal readonly PermissionInput Permission;
    internal readonly HashSet<string> Actions;
    private static readonly string[] DefaultActions = ["list", "get", "create", "update", "delete"];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Id", "Timestamp", "Version", "Create", "Update", "SetContent", "DomainEvents", "AddDomainEvent", "RemoveEvent", "Equals", "GetType",
        "GetHashCode", "ToString", "Finalize", "MemberwiseClone", "Value", "Task", "Guid", "DateOnly", "String", "StringComparison",
        "Program", "System", "Microsoft", "Cancel", "CancellationToken", "Validator", "Filter", "Search", "RootNamespace", "_"
    };

    private FeatureSpec(FeatureInput input)
    {
        Input = input;
        Ui = input.Ui ?? new UiInput(Enabled: input.Operations is null || input.Operations.Contains("list", StringComparer.Ordinal));
        Permission = input.Permissions ?? new();
        Actions = (input.Operations ?? DefaultActions).ToHashSet(StringComparer.Ordinal);
    }

    internal static FeatureSpec Read(string path)
    {
        var parsed = JsonSerializer.Deserialize<FeatureInput>(PathSafety.ReadText(Path.GetFullPath(path), 80_000), Program.Json)
            ?? throw new UsageException("Feature spec is empty.");
        return Validate(parsed);
    }

    internal static FeatureSpec Validate(FeatureInput input)
    {
        if (input.SchemaVersion != 1 || input.Identity != "guid-v7") throw new UsageException("Use schemaVersion 1 and guid-v7 identity.");
        if (!Identifier.Pascal(input.Entity) || !Identifier.Pascal(input.Collection) || input.Entity == input.Collection
            || Reserved.Contains(input.Entity) || Reserved.Contains(input.Collection))
            throw new UsageException("Entity and collection must be distinct PascalCase identifiers.");
        if (input.Route is null || !Regex.IsMatch(input.Route, "^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$") || input.Route.Length > 50)
            throw new UsageException("The route must be a single kebab-case segment.");
        SafeLabel(input.Label);
        if (input.Fields is null || input.Fields.Length is < 1 or > 20 || input.Fields.Any(x => x is null))
            throw new UsageException("Supply 1–20 fields.");
        if (input.Fields.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Fields.Length)
            throw new UsageException("Field names must be distinct (case-insensitive).");

        var spec = new FeatureSpec(input);
        if (spec.Actions.Count < 1 || spec.Actions.Count != (input.Operations?.Length ?? DefaultActions.Length) || spec.Actions.Any(x => !DefaultActions.Contains(x)))
            throw new UsageException("Operations must be distinct: list, get, create, update, delete.");
        if (spec.Ui.Enabled && !spec.List) throw new UsageException("The table UI requires the list operation.");
        if (spec.Ui.Navigation && !spec.Ui.Enabled) throw new UsageException("Navigation requires the UI.");
        if (spec.Ui.Columns is { } columns && (columns.Length is < 1 or > 8 || columns.Distinct().Count() != columns.Length || columns.Any(x => !input.Fields.Any(f => f.Name == x))))
            throw new UsageException("UI columns must list 1–8 different existing fields.");
        if (spec.Permission.Mode is not ("dedicated" or "reuse"))
            throw new UsageException("Permissions must be dedicated or reuse. Public write endpoints are not supported.");
        if (spec.Permission.Mode == "reuse" && (!Policy(spec.Permission.View) || (spec.Writes && !Policy(spec.Permission.Manage))))
            throw new UsageException("Reuse requires explicit AppPolicies.* view/manage references.");
        if (spec.Permission.Mode == "dedicated" && (spec.Permission.View is not null || spec.Permission.Manage is not null))
            throw new UsageException("Dedicated policy names are generated; use mode 'reuse' to specify existing ones.");

        foreach (var f in input.Fields)
        {
            if (!Identifier.Pascal(f.Name) || Reserved.Contains(f.Name) || f.Name == input.Entity || f.Name == input.Collection)
                throw new UsageException("Invalid or reserved field name.");
            SafeLabel(f.Label);
            if (f.Type is not ("string" or "integer" or "decimal" or "boolean" or "date" or "guid" or "reference"))
                throw new UsageException($"Unsupported field type for {f.Name}.");
            if (f.Type == "string")
            {
                if (f.MaxLength is < 1 or > 2000 or null) throw new UsageException($"String field {f.Name} requires maxLength 1–2000.");
                if (f.Lines is < 1 or > 6) throw new UsageException($"Invalid lines for {f.Name}.");
            }
            else if (f.MaxLength is not null || f.Lines is not null || f.Search)
                throw new UsageException($"Only strings support length, lines and search: {f.Name}.");
            if (f.Min is not null || f.Max is not null)
            {
                if (f.Type is not ("integer" or "decimal") || f.Min > f.Max || f.Min is < -1_000_000_000m or > 1_000_000_000m || f.Max is < -1_000_000_000m or > 1_000_000_000m)
                    throw new UsageException($"Invalid numeric range for {f.Name}.");
                if (new[] { f.Min, f.Max }.OfType<decimal>().Any(x => f.Type == "integer" ? decimal.Truncate(x) != x : decimal.Round(x, 4) != x))
                    throw new UsageException($"Unsupported bound precision for {f.Name}.");
            }
            if (f.Type == "reference")
            {
                if (f.Reference is not { } reference || !Identifier.Pascal(reference.Entity) || !f.Name.EndsWith("Id", StringComparison.Ordinal)
                    || (reference.Namespace is not null && !Identifier.Qualified(reference.Namespace))
                    || (reference.KeyType is not null && !Identifier.Pascal(reference.KeyType)))
                    throw new UsageException($"Reference field {f.Name} needs an explicit PascalCase entity and an Id suffix.");
            }
            else if (f.Reference is not null) throw new UsageException($"reference metadata is only allowed for reference fields: {f.Name}.");
        }
        return spec;
    }

    private static bool Policy(string? value) => Identifier.Qualified(value) && value!.StartsWith("AppPolicies.", StringComparison.Ordinal) && value.Count(c => c == '.') == 2;
    private static void SafeLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100 || value.Any(c => char.IsControl(c) || c is '<' or '>' or '&' or '"' or '\'' or '@' or '{' or '}'))
            throw new UsageException("Labels must be short plain text without markup.");
    }
}

internal static class Scaffold
{
    internal static readonly string[] Parts = ["domain", "storage", "contracts", "service", "api", "client", "ui", "tests"];
    internal static async Task<int> Run(Workspace ws, Arguments args, IProcessRunner runner, bool json, CancellationToken ct)
    {
        var spec = FeatureSpec.Read(args.Value("--spec") ?? throw new UsageException("--spec is required."));
        var doWrite = args.Has("--apply");
        var expected = args.Value("--expect-plan");
        if (expected is not null && (!doWrite || expected.Length != 64 || expected.Any(c => !Uri.IsHexDigit(c))))
            throw new UsageException("--expect-plan requires --apply and the 64-digit planId from preview.");
        var selected = args.Value("--only")?.Split(',', StringSplitOptions.TrimEntries) ?? Parts;
        if (selected.Length == 0 || selected.Any(x => !Parts.Contains(x)) || selected.Distinct().Count() != selected.Length)
            throw new UsageException("Invalid or repeated scaffold artifact group.");
        var domainOnly = selected is ["domain"];
        IReadOnlyList<Project>? graphTargets = domainOnly ? [ws.RequireRole("domain"), ws.RequireRole("sdk-domain")] : null;
        var graph = await MsBuildGraph.Read(ws, runner, "Debug", ct, selected: graphTargets);
        if (!graph.Complete) throw new UsageException("Cannot scaffold until the evaluated project graph is complete.");
        var sources = await SourceCatalog.List(ws, runner, ct);
        if (sources.Truncated) throw new UsageException("Workspace exceeds scaffold collision-check budget.");
        var generator = new ScaffoldRender(ws, graph, spec, sources.Files);
        var blueprints = args.Value("--blueprint") is { } dir ? Path.GetFullPath(dir) : null;
        var artifacts = generator.Build(selected.ToHashSet(StringComparer.Ordinal), blueprints);
        var intents = Inspect(ws, artifacts);
        var problems = intents.Count(x => x.Action == "conflict");
        var planId = PlanId(spec.Entity, selected, artifacts, intents);
        var changed = expected is not null && !planId.Equals(expected, StringComparison.OrdinalIgnoreCase);
        var actionCount = intents.Count(x => x.Action is "create" or "patch");
        var integration = intents.Any(x => x.Action == "patch") || artifacts.Any(x => x.Kind is "storage" or "api" or "ui");
        var risk = blueprints is not null ? "custom-source" : integration ? "needs-integration-review" : "source-only";
        var notices = new List<string> { "Review the generated source against the actual business rules; don't regenerate customized features." };
        if (artifacts.Any(x => x.Kind == "storage")) notices.Add("No database command ran; create and review the EF migration separately.");
        if (artifacts.Any(x => x.Kind is "contracts" or "api")) notices.Add("Review policy grants, enforcement and any shared contract edits.");
        if (artifacts.Any(x => x.Kind == "ui")) notices.Add("Check the actual UI flow; use --only for boilerplate if the UX is bespoke.");
        if (selected.Length < Parts.Length) notices.Add("Partial output may require other groups before it compiles.");
        if (!spec.Concurrency && spec.Writes) notices.Add("Concurrency is explicitly disabled; concurrent edits are last-write-wins.");
        if (spec.Input.Fields.Any(f => f.Reference is not null)) notices.Add("References do not implement business rules or graph-cycle invariants.");
        if (changed) notices.Add("The apply no longer matches the reviewed preview. Nothing was written; inspect the new plan.");
        if (doWrite && problems == 0 && !changed && actionCount != 0) Apply(ws, artifacts, intents, ct);
        var status = problems > 0 ? "conflict" : changed ? "plan-changed" : !doWrite ? "preview" : actionCount == 0 ? "unchanged" : "applied";
        var human = string.Join('\n', new[] { $"Scaffold {spec.Entity}: {status} · {risk}", $"Plan: {planId}" }
            .Concat(intents.Select(x => $"{x.Action} {x.Path}{(x.Detail is null ? "" : " · " + x.Detail)}")).Concat(notices));
        Program.Emit(new { status, spec.Entity, spec.Collection, planId, risk, selected, files = intents, notices }, human, json);
        return problems == 0 && !changed ? 0 : 1;
    }

    internal static string PlanId(string entity, IReadOnlyList<string> groups, IReadOnlyList<Artifact> artifacts, IReadOnlyList<FileIntent> intents)
    {
        var sorted = artifacts.Zip(intents).OrderBy(x => x.First.Path, StringComparer.Ordinal).Select(x => new
        {
            x.First.Path, x.First.Kind, x.First.Content, x.First.Before, x.Second.Action
        });
        var evidence = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, entity, groups = groups.Order(StringComparer.Ordinal), sorted }, Program.Json);
        return Convert.ToHexString(SHA256.HashData(evidence)).ToLowerInvariant();
    }

    internal static FileIntent[] Inspect(Workspace ws, IReadOnlyList<Artifact> artifacts)
    {
        if (artifacts.Select(a => a.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != artifacts.Count)
            throw new UsageException("Two scaffold artifacts target the same path.");
        return artifacts.Select(a =>
        {
            var path = PathSafety.Inside(ws.Root, a.Path);
            if (Directory.Exists(path)) return new FileIntent(a.Kind, a.Path, "conflict", "Destination is an existing directory.");
            if (!File.Exists(path)) return a.Patch ? new FileIntent(a.Kind, a.Path, "conflict", "Expected registration file is missing.")
                : new FileIntent(a.Kind, a.Path, "create");
            var content = PathSafety.ReadText(path, 450_000);
            if (Normalize(content) == Normalize(a.Content)) return new FileIntent(a.Kind, a.Path, "unchanged");
            return a.Patch && content == a.Before ? new FileIntent(a.Kind, a.Path, "patch")
                : new FileIntent(a.Kind, a.Path, "conflict", "Existing source differs; review manually. Nothing overwritten.");
        }).ToArray();
    }

    internal static void Apply(Workspace ws, IReadOnlyList<Artifact> artifacts, FileIntent[] intents, CancellationToken ct)
    {
        var staged = new List<PendingWrite>();
        var written = new List<PendingWrite>();
        var retained = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var (artifact, intent) in artifacts.Zip(intents))
            {
                ct.ThrowIfCancellationRequested();
                if (intent.Action is not ("create" or "patch")) continue;
                var path = PathSafety.Inside(ws.Root, artifact.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".mkx-" + Guid.NewGuid().ToString("N") + ".tmp";
                var original = intent.Action == "patch" ? File.ReadAllBytes(path) : null;
                if (original is not null && (original.Length > 450_000 || PathSafety.ReadText(path, 450_000) != artifact.Before))
                    throw new IOException("Registration changed since preview: " + artifact.Path);
                var content = artifact.Content;
                if (original is not null && artifact.Before!.Contains("\r\n", StringComparison.Ordinal))
                    content = Normalize(content).Replace("\n", "\r\n", StringComparison.Ordinal);
                var bom = original is not null && original.AsSpan().StartsWith(Encoding.UTF8.GetPreamble());
                var item = new PendingWrite(artifact.Path, path, temp, temp + ".bak", original is null ? null : SHA256.HashData(original));
                staged.Add(item);
                File.WriteAllText(temp, content, new UTF8Encoding(bom));
                item.GeneratedDigest = Digest(temp);
            }
            foreach (var item in staged)
            {
                ct.ThrowIfCancellationRequested();
                _ = PathSafety.Inside(ws.Root, item.Relative);
                if (item.OriginalDigest is null)
                {
                    File.Move(item.Temp, item.Target, overwrite: false);
                    written.Add(item);
                }
                else
                {
                    if (!File.Exists(item.Target) || !Digest(item.Target).SequenceEqual(item.OriginalDigest))
                        throw new IOException("Registration changed during scaffold: " + item.Relative);
                    // Capture what the filesystem actually replaced, including an editor that raced the earlier check.
                    File.Replace(item.Temp, item.Target, item.Backup, ignoreMetadataErrors: true);
                    written.Add(item);
                    if (!Digest(item.Backup).SequenceEqual(item.OriginalDigest))
                        throw new IOException("A concurrent registration edit was detected: " + item.Relative);
                }
            }
        }
        catch
        {
            foreach (var item in written.AsEnumerable().Reverse())
            {
                try
                {
                    // Restore only our exact output; even an editor's newline or encoding change belongs to them.
                    if (!File.Exists(item.Target) || !Digest(item.Target).SequenceEqual(item.GeneratedDigest))
                    {
                        if (File.Exists(item.Backup)) retained.Add(item.Backup);
                        continue;
                    }
                    if (item.OriginalDigest is null) File.Delete(item.Target);
                    else File.Replace(item.Backup, item.Target, null, ignoreMetadataErrors: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (File.Exists(item.Backup)) retained.Add(item.Backup);
                }
            }
            if (retained.Count > 0)
                throw new IOException("Scaffold was interrupted. A concurrent edit or locked file prevented complete rollback; retained local backup(s): " +
                    Program.Clip(string.Join(", ", retained.Select(p => PathSafety.Relative(ws.Root, p))), 340));
            throw;
        }
        finally
        {
            foreach (var item in staged)
            {
                if (File.Exists(item.Temp)) File.Delete(item.Temp);
                if (!retained.Contains(item.Backup) && File.Exists(item.Backup)) File.Delete(item.Backup);
            }
        }
    }

    private sealed class PendingWrite(string relative, string target, string temp, string backup, byte[]? originalDigest)
    {
        internal string Relative { get; } = relative;
        internal string Target { get; } = target;
        internal string Temp { get; } = temp;
        internal string Backup { get; } = backup;
        internal byte[]? OriginalDigest { get; } = originalDigest;
        internal byte[] GeneratedDigest { get; set; } = [];
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
    private static byte[] Digest(string path) { using var f = File.OpenRead(path); return SHA256.HashData(f); }
}
