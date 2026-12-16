using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mkx.Tools;

internal sealed partial class ScaffoldRender
{
    private readonly Workspace ws;
    private readonly FeatureSpec s;
    private readonly IReadOnlyList<string> source;
    private readonly Dictionary<string, GraphProject> roles;
    private readonly List<Artifact> artifacts = [];
    private readonly string ent;
    private readonly string collection;
    private string domain => Namespace("domain");
    private string infra => Namespace("infrastructure");
    private string shared => Namespace("shared");
    private string app => Namespace("application");
    private string server => Namespace("server");
    private string client => Namespace("client");
    private string tests => Namespace("tests");
    private string sdkDomain => Namespace("sdk-domain");
    private string sdkInfra => Namespace("sdk-infrastructure");
    private string sdkShared => Namespace("sdk-shared");
    private string sdkServerShared => Namespace("sdk-server-shared");
    private string sdkApi => Namespace("sdk-api");
    private readonly IReadOnlyList<Field> fields;
    private IEnumerable<Field> Browsable => fields.Where(x => x.Raw.Filter);
    private bool Browse => s.Browse.Count > 0;
    private string Dto => $"Get{ent}Response";
    private string Contract => $"I{ent}Service";
    private string Repo => $"I{ent}Repository";
    private string Routes => $"{ent}Routes";
    private string Dtos => $"{shared}.DTOs.{collection}";
    private string Aggregate => $"{domain}.{ent}Aggregate";
    private string Inputs => Join(fields.Select(f => $"{f.Api} {f.Param}"));
    private string Arguments => Join(fields.Select(f => f.Param));
    private string RequestProperties => Join(fields.Select(f => "request." + f.Name));
    private string VersionArgument => s.Concurrency ? ", version" : "";
    private string VersionParameter => s.Concurrency ? ", Guid version" : "";
    private string BrowseParameter => Browse ? $", {ent}Browse? browse" : "";
    private string BrowseArgument => Browse ? ", browse" : "";
    private string FilterCtor => Browse ? ", browse" : "";
    private string TestName => ent + "ScaffoldTests";

    internal ScaffoldRender(Workspace workspace, Graph graph, FeatureSpec spec, IReadOnlyList<string> sourceFiles)
    {
        ws = workspace; s = spec; source = sourceFiles; ent = s.Entity; collection = s.Collection;
        roles = graph.Projects.GroupBy(x => x.Project.Role).Where(x => x.Count() == 1)
            .ToDictionary(x => x.Key, x => x.Single(), StringComparer.Ordinal);
        fields = spec.Form.Select(FieldFor).ToArray();
    }

    private string Namespace(string role)
    {
        _ = ws.RequireRole(role);
        if (!roles.TryGetValue(role, out var p) || !Identifier.Qualified(p.Namespace))
            throw new UsageException($"MSBuild did not provide a valid root namespace for {role}.");
        return p.Namespace;
    }

    private Field FieldFor(FieldInput f)
    {
        string? ns = null, key = null;
        if (f.Reference is { } reference)
        {
            ns = reference.Namespace ?? $"{domain}.{reference.Entity}Aggregate";
            key = reference.KeyType ?? reference.Entity + "Id";
            if (reference.Entity == ent && (ns != Aggregate || key != ent + "Id"))
                throw new UsageException($"Self reference {f.Name} must use the generated domain and Guid key.");
            if (reference.Entity != ent)
            {
                var path = source.FirstOrDefault(p => ws.Owner(p)?.Role == "domain" && p.EndsWith("/" + reference.Entity + ".cs", StringComparison.Ordinal));
                if (path is null) throw new UsageException($"Reference target {reference.Entity} is not an existing domain entity.");
                var text = PathSafety.ReadText(PathSafety.Inside(ws.Root, path), 220_000);
                if (!text.Contains("namespace " + ns + ";", StringComparison.Ordinal)
                    || !Regex.IsMatch(text, $@"\bEntityBase\s*<\s*{key}\s*>")
                    || !Regex.IsMatch(text, $@"\brecord\s+struct\s+{key}\s*\(\s*Guid\s+Value\s*\)"))
                    throw new UsageException($"Reference target {reference.Entity} does not expose a supported Guid strong ID in its source.");
            }
        }
        return new(f, ns, key);
    }

    internal IReadOnlyList<Artifact> Build(HashSet<string> parts, string? blueprint)
    {
        var routesSelected = parts.Contains("contracts") || parts.Contains("api") || (parts.Contains("ui") && s.Ui.Enabled);
        if (routesSelected) CheckRoutes();
        if (parts.Contains("domain") || parts.Contains("storage")) CheckEntity();
        if (parts.Contains("storage")) CheckTables();

        // Contracts owns the shared policy registrations. An API/UI-only preview must not edit other groups.
        if (!s.Dedicated && (routesSelected || parts.Contains("tests")))
        {
            var provider = Read(At("shared", "Authorization/AppPolicyProvider.cs"));
            foreach (var policy in new[] { s.ViewPolicy, s.Writes ? s.ManagePolicy : null }.OfType<string>())
                if (!Regex.IsMatch(provider, @"PolicyDefinition\.Build\s*\(\s*" + Regex.Escape(policy) + @"\b"))
                    throw new UsageException($"Policy '{policy}' is not registered in AppPolicyProvider.");
        }
        if (s.Dedicated && parts.Contains("contracts"))
        {
            var policyPath = At("shared", "Authorization/AppPolicyProvider.cs");
            var classPath = At("shared", "Authorization/AppPolicies.cs");
            var provider = Read(policyPath);
            var policyFile = Read(classPath);
            var marker = $"// mkx:feature {collection}";
            if (!policyFile.Contains(marker, StringComparison.Ordinal) && Regex.IsMatch(policyFile, $@"\bclass\s+{collection}\b"))
                throw new UsageException("The generated approval group already exists without a matching scaffold marker.");
            var classBlock = $$"""
                {{marker}}
                public static class {{collection}}
                {
                    public const string View = "{{shared}}.{{collection}}.View";
                    {{(s.Writes ? $"""public const string Manage = "{shared}.{collection}.Manage";""" : "")}}
                }
                """;
            PatchBeforeLastBrace("contracts", classPath, policyFile, marker, classBlock, "public static class AppPolicies");
            var manage = s.Writes ? $", childPolicies: [PolicyDefinition.Build({s.ManagePolicy}, {Literal("مدیریت " + s.Label)})]" : "";
            var appPolicy = $"        {marker}\n        yield return PolicyDefinition.Build({s.ViewPolicy}, {Literal("مشاهده " + s.Label)}{manage});";
            PatchMatch("contracts", policyPath, provider, marker, appPolicy, @"\bGetPolicies\s*\(\s*\)\s*\{", after: true);
        }

        if (parts.Contains("domain")) Add("domain", "domain", $"{ent}Aggregate/{ent}.cs", RenderDomain());
        if (parts.Contains("storage")) RenderStorage();
        if (parts.Contains("contracts")) RenderContracts();
        if (parts.Contains("service")) RenderService();
        if (parts.Contains("api")) Add("api", "server", $"Controllers/{collection}Controller.cs", RenderApi());
        if (parts.Contains("client")) Add("client", "client", $"Services/{ent}ClientService.cs", RenderClient());
        if (parts.Contains("ui") && s.Ui.Enabled) RenderUi();
        if (parts.Contains("tests")) Add("tests", "tests", $"{TestName}.cs", RenderTests());

        if (blueprint is not null)
        {
            if (!Directory.Exists(blueprint)) throw new UsageException("Blueprint directory does not exist.");
            var files = Directory.EnumerateFiles(blueprint, "*.tmpl").Take(51).ToArray();
            if (files.Length > 50) throw new UsageException("A blueprint may include at most 50 templates.");
            foreach (var file in files)
            {
                var stem = Path.GetFileName(file)[..^5];
                var index = artifacts.FindIndex(x => !x.Patch && Path.GetFileName(x.Path).Equals(stem, StringComparison.Ordinal));
                if (index < 0) throw new UsageException($"Blueprint '{stem}' does not match a selected generated artifact.");
                var old = artifacts[index];
                var template = PathSafety.ReadText(PathSafety.Inside(blueprint, Path.GetFileName(file)), 200_000);
                var values = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["CONTENT"] = old.Content, ["ENTITY"] = ent, ["COLLECTION"] = collection,
                    ["ROOT_NAMESPACE"] = roles[ws.Owner(old.Path)!.Role].Namespace
                };
                var rendered = Regex.Replace(template, @"\[\[([A-Z_]+)\]\]", m =>
                    values.TryGetValue(m.Groups[1].Value, out var value) ? value : throw new UsageException("Unknown blueprint token: " + m.Groups[1].Value));
                if (rendered.Length > 300_000) throw new UsageException("Rendered blueprint exceeds size budget.");
                artifacts[index] = old with { Content = rendered };
            }
        }
        return artifacts;
    }

    private void CheckRoutes()
    {
        var api = "/api/" + s.Route;
        var page = "/" + s.Route;
        var ownPath = At("shared", $"Routes/{Routes}.cs");
        var routeFiles = source.Where(x => x != ownPath && (x.Contains("/Routes/", StringComparison.Ordinal)
            || (x.EndsWith(".razor", StringComparison.Ordinal) && x.Contains("/Pages/", StringComparison.Ordinal)))).Take(151).ToArray();
        if (routeFiles.Length > 150) throw new UsageException("Route collision check exceeded the review budget.");
        foreach (var file in routeFiles)
        {
            var path = PathSafety.Inside(ws.Root, file);
            if (!File.Exists(path)) continue;
            var text = PathSafety.ReadText(path, 240_000);
            if (text.Contains(Literal(api), StringComparison.OrdinalIgnoreCase) || (s.Ui.Enabled &&
                 (text.Contains(Literal(page), StringComparison.OrdinalIgnoreCase) || text.Contains(Literal(s.Route), StringComparison.OrdinalIgnoreCase))))
                throw new UsageException($"Route '/{s.Route}' is already used in {file}.");
        }
    }

    private void CheckEntity()
    {
        // Avoid declaring duplicate types in new paths that would only fail during compilation.
        var own = At("domain", $"{ent}Aggregate/{ent}.cs");
        if (source.Any(x => x != own && x.EndsWith("/" + ent + ".cs", StringComparison.OrdinalIgnoreCase) && ws.Owner(x)?.Role == "domain"))
            throw new UsageException($"A domain type with the name {ent} already exists outside the planned file.");
    }

    private void CheckTables()
    {
        var tablePath = At("infrastructure", $"Configurations/{ent}Configuration.cs");
        var configs = source.Where(x => x != tablePath && x.Contains("/Configurations/", StringComparison.Ordinal) &&
            x.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Take(151).ToArray();
        if (configs.Length > 150) throw new UsageException("Table collision check exceeded the review budget.");
        foreach (var file in configs)
        {
            var path = PathSafety.Inside(ws.Root, file);
            if (File.Exists(path) && Regex.IsMatch(PathSafety.ReadText(path, 230_000), $@"\bToTable\s*\(\s*""{collection}""", RegexOptions.IgnoreCase))
                throw new UsageException($"Table '{collection}' is already used in {file}.");
        }
    }

    private string RenderDomain()
    {
        var properties = JoinLines(fields.Select(f => $"    public {f.Domain} {f.Name} {{ get; private set; }}{(f.Raw.Type == "string" && f.Raw.Required ? " = string.Empty;" : "")}"));
        var checks = JoinLines(fields.SelectMany(f => f.FailConditions(f.Param).Select(r =>
            $"        if ({r.Expression}) throw new ArgumentException({Literal(r.Message)}, nameof({f.Param}));")));
        var assign = JoinLines(fields.Select(f => $"        {f.Name} = {f.ToDomain(f.Param)};"));
        var audited = s.Audit ? $"[{domain}.Auditing.Auditable({Join(fields.Select(f => $"nameof({f.Name})"))})]\n" : "";
        var update = s.Update ? $$"""

                public void Update({{Inputs}})
                {
                    SetContent({{Arguments}});{{(s.Concurrency ? "\n        Version = Guid.CreateVersion7();" : "")}}
                }
            """ : "";
        return $$"""
            using {{sdkDomain}};
            {{ReferenceUsings}}

            namespace {{Aggregate}};

            public readonly record struct {{ent}}Id(Guid Value);

            {{audited}}public sealed class {{ent}} : EntityBase<{{ent}}Id>
            {
                private {{ent}}() { }
                private {{ent}}({{Inputs}}) : base(new {{ent}}Id(Guid.CreateVersion7())) => SetContent({{Arguments}});

                public static {{ent}} Create({{Inputs}}) => new({{Arguments}});
            {{properties}}
            {{(s.Concurrency ? "    public Guid Version { get; private set; } = Guid.CreateVersion7();" : "")}}
            {{update}}
                private void SetContent({{Inputs}})
                {
            {{checks}}
            {{assign}}
                }
            }
            """;
    }

    private void RenderStorage()
    {
        var config = JoinLines(fields.SelectMany(f =>
        {
            var rows = new List<string>();
            var p = $"builder.Property(x => x.{f.Name})";
            if (f.Raw.Type == "string") p += $".HasMaxLength({f.Raw.MaxLength})";
            if (f.Raw.Type == "decimal") p += ".HasPrecision(18, 4)";
            if (f.Key is not null)
                p += f.Raw.Required ? $".HasConversion(v => v.Value, v => new {f.Key}(v))"
                    : $".HasConversion(v => v.HasValue ? v.Value.Value : (Guid?)null, v => v.HasValue ? new {f.Key}(v.Value) : ({f.Key}?)null)";
            p += f.Raw.Required ? ".IsRequired()" : ".IsRequired(false)";
            rows.Add("        " + p + ";");
            if (f.Raw.Reference is { } reference)
                rows.Add($"        builder.HasOne<{reference.Entity}>().WithMany().HasForeignKey(x => x.{f.Name}).OnDelete(DeleteBehavior.Restrict);");
            if ((f.Raw.Sort || f.Raw.Filter) && f.Key is null && f.Raw.MaxLength is not > 200)
                rows.Add($"        builder.HasIndex(x => new {{ x.{f.Name}, x.Id }});");
            return rows;
        }));
        Add("storage", "infrastructure", $"Configurations/{ent}Configuration.cs", $$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using {{Aggregate}};
            {{ReferenceUsings}}

            namespace {{infra}}.Configurations;

            internal sealed class {{ent}}Configuration : IEntityTypeConfiguration<{{ent}}>
            {
                public void Configure(EntityTypeBuilder<{{ent}}> builder)
                {
                    builder.ToTable("{{collection}}");
                    builder.Property(x => x.Id).HasConversion(v => v.Value, v => new {{ent}}Id(v));
            {{(s.Concurrency ? "        builder.Property(x => x.Version).IsConcurrencyToken();" : "")}}
            {{config}}
                }
            }
            """);
        var implement = new List<string> { $"IRepository<{ent}>" };
        if (s.Create) implement.Add($"ICreateRepository<{ent}>");
        if (s.Update) implement.Add($"IUpdateRepository<{ent}>");
        if (s.Delete) implement.Add($"IDeleteRepository<{ent}>");
        var referenceSignatures = JoinLines(fields.Where(x => x.Key is not null).Select(f =>
            $"    Task<bool> {f.Name}ExistsAsync(Guid id, CancellationToken cancellationToken);"));
        Add("storage", "infrastructure", $"Repositories/Abstractions/{Repo}.cs", $$"""
            using {{Aggregate}};
            using {{sdkInfra}}.Repositories;

            namespace {{infra}}.Repositories.Abstractions;

            public interface {{Repo}} : {{Join(implement)}}
            {
            {{referenceSignatures}}
            }
            """);
        var referenceBodies = JoinLines(fields.Where(x => x.Key is not null).Select(f =>
            $"    public Task<bool> {f.Name}ExistsAsync(Guid id, CancellationToken cancellationToken) => db.Set<{f.Raw.Reference!.Entity}>().AnyAsync(x => x.Id == new {f.Key}(id), cancellationToken);"));
        Add("storage", "infrastructure", $"Repositories/{ent}Repository.cs", $$"""
            using Microsoft.EntityFrameworkCore;
            using {{Aggregate}};
            using {{infra}}.Repositories.Abstractions;
            using {{sdkInfra}}.Repositories;
            using {{sdkShared}}.Attributes;
            {{ReferenceUsings}}

            namespace {{infra}}.Repositories;

            [ScopedService]
            internal sealed class {{ent}}Repository(AppDbContext db) : RepositoryBase<{{ent}}>(db), {{Repo}}
            {
            {{referenceBodies}}
            }
            """);
        if (s.Get || s.Update || s.Delete) Add("storage", "infrastructure", $"Specifications/{collection}/{ent}ById.cs", $$"""
            using Ardalis.Specification;
            using {{Aggregate}};

            namespace {{infra}}.Specifications.{{collection}};

            public sealed class {{ent}}ById : SingleResultSpecification<{{ent}}>
            {
                public {{ent}}ById({{ent}}Id id, bool tracking)
                {
                    Query.Where(x => x.Id == id);
                    if (!tracking) Query.AsNoTracking();
                }
            }
            """);
        if (s.List) RenderListSpec();
    }

    private void RenderListSpec()
    {
        var search = fields.Where(f => f.Raw.Search).Select(f =>
            f.Raw.Required ? $"x.{f.Name}.Contains(search)" : $"(x.{f.Name} != null && x.{f.Name}.Contains(search))").ToArray();
        var browse = JoinLines(Browsable.Select(f =>
            $"        if (browse?.{f.Name} is {{ }} {f.Param}) Query.Where(x => x.{f.Name} == {f.Comparison(f.Param)});"));
        var sort = JoinLines(fields.Where(x => x.Raw.Sort).Select(f =>
            $"""            case "{f.Name}": {Sort(f.Name)} break;"""));
        Add("storage", "infrastructure", $"Specifications/{collection}/{collection}FilterSpecification.cs", $$"""
            using Ardalis.Specification;
            using {{Aggregate}};
            using {{sdkServerShared}}.Data;
            {{(Browse ? $"using {Dtos};" : "")}}
            {{ReferenceUsings}}
            using SortDirection = {{sdkServerShared}}.Enums.SortDirection;

            namespace {{infra}}.Specifications.{{collection}};

            public sealed class {{collection}}FilterSpecification : Specification<{{ent}}>
            {
                public {{collection}}FilterSpecification(RequestFilter filter{{BrowseParameter}}, bool paginate = true)
                {
                    filter = filter.Normalize();
                    Query.AsNoTracking();
            {{(search.Length > 0 ? $"        if (filter.Search is {{ }} search) Query.Where(x => {string.Join(" || ", search)});" : "")}}
            {{browse}}
                    var descending = filter.SortDirection == SortDirection.Descending;
                    switch (filter.SortLabel)
                    {
            {{sort}}
                        default:
                            if (descending) Query.OrderByDescending(x => x.Id);
                            else Query.OrderBy(x => x.Id);
                            break;
                    }
                    if (paginate) Query.Skip(filter.Skip!.Value).Take(filter.Take!.Value);
                }
            }
            """);
        static string Sort(string field) => $"if (descending) Query.OrderByDescending(x => x.{field}).ThenByDescending(x => x.Id); else Query.OrderBy(x => x.{field}).ThenBy(x => x.Id);";
    }

    private void RenderContracts()
    {
        var data = fields.Select(f => f.Api + " " + f.Name).ToArray();
        var requestData = fields.Select(f => (f.Raw.Required ? "[property: System.Text.Json.Serialization.JsonRequired] " : "") + f.Api + " " + f.Name).ToArray();
        var viewProps = Join(new[] { "Guid Id" }.Concat(data).Concat(s.Concurrency ? ["Guid Version"] : []));
        var dtos = new List<string> { $"public sealed record {Dto}({viewProps});" };
        if (s.Create) dtos.Add($"public sealed record Create{ent}Request({Join(requestData)});");
        if (s.Update) dtos.Add($"public sealed record Update{ent}Request({Join(requestData)}{(s.Concurrency ? ", Guid Version" : "")});");
        if (Browse && s.List) dtos.Add($"public sealed record {ent}Browse({Join(Browsable.Select(f => $"{f.ApiBase}? {f.Name} = null"))});");
        Add("contracts", "shared", $"DTOs/{collection}/{ent}Contracts.cs", $$"""
            namespace {{Dtos}};

            {{JoinLines(dtos)}}
            """);
        string token = "CancellationToken cancellationToken = default";
        var method = new List<string>();
        if (s.List) method.Add($"    Task<PagedList<{Dto}>> GetAllAsync(RequestFilter filter{(Browse ? $", {ent}Browse? browse = null" : "")}, {token});");
        if (s.Get) method.Add($"    Task<{Dto}> GetAsync(Guid id, {token});");
        if (s.Create) method.Add($"    Task<{Dto}> CreateAsync(Create{ent}Request request, {token});");
        if (s.Update) method.Add($"    Task<{Dto}> UpdateAsync(Guid id, Update{ent}Request request, {token});");
        if (s.Delete) method.Add($"    Task DeleteAsync(Guid id{VersionParameter}, {token});");
        Add("contracts", "shared", $"Abstractions/{Contract}.cs", $$"""
            using {{sdkServerShared}}.Data;
            using {{Dtos}};

            namespace {{shared}}.Abstractions;

            public interface {{Contract}}
            {
            {{JoinLines(method)}}
            }
            """);
        var filter = Browse ? $$"""(browse is null ? Api : Api.AppendQueryString(new { {{Join(Browsable.Select(f => f.QueryParameter()))}} })).AppendQueryString(filter.Normalize())""" :
            "Api.AppendQueryString(filter.Normalize())";
        var url = new List<string> { $"    public const string Api = \"/api/{s.Route}\";", """    public const string ById = "{id:guid}";""" };
        if (s.Ui.Enabled) url.Add($"    public const string Page = \"/{s.Route}\";");
        if (s.List) url.Add($"    public static string List(RequestFilter filter{(Browse ? $", {ent}Browse? browse = null" : "")}) => {filter};");
        url.Add("""    public static string Item(Guid id) => $"{Api}/{id:D}";""");
        if (s.Delete && s.Concurrency) url.Add("    public static string Delete(Guid id, Guid version) => Item(id).AppendQueryString(new { version });");
        Add("contracts", "shared", $"Routes/{Routes}.cs", $$"""
            using {{sdkServerShared}}.Data;
            using {{sdkShared}}.Extensions;
            using {{Dtos}};

            namespace {{shared}}.Routes;

            public static class {{Routes}}
            {
            {{JoinLines(url)}}
            }
            """);
    }

    private string ReferenceUsings => JoinLines(fields.Where(f => f.Namespace is not null && f.Namespace != Aggregate)
        .Select(f => $"using {f.Namespace};").Distinct(StringComparer.Ordinal));
    private string At(string role, string path) => PathSafety.Normalize((Path.GetDirectoryName(ws.RequireRole(role).Path) ?? "") + "/" + path);
    private string Read(string path) => PathSafety.ReadText(PathSafety.Inside(ws.Root, path), 270_000);

    private void Add(string kind, string role, string file, string content)
        => artifacts.Add(new(kind, At(role, file), content.TrimEnd() + "\n"));
    private void PatchBeforeLastBrace(string kind, string path, string text, string marker, string block, string required)
    {
        if (!text.Contains(required, StringComparison.Ordinal) || !text.TrimEnd().EndsWith('}'))
            throw new UsageException($"Registration anchor changed: {path}.");
        if (Marked(path, text, marker, block)) return;
        var end = text.LastIndexOf('}');
        artifacts.Add(new(kind, path, text.Insert(end, "\n" + Indent(block, 4) + "\n"), true, text));
    }

    private void PatchMatch(string kind, string path, string text, string marker, string block, string pattern, bool after)
    {
        if (Marked(path, text, marker, block)) return;
        var matches = Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(400));
        if (matches.Count != 1) throw new UsageException($"Expected one registration anchor: {path}.");
        var m = matches[0];
        var i = after ? m.Index + m.Length : m.Index;
        artifacts.Add(new(kind, path, text.Insert(i, "\n" + block + "\n"), true, text));
    }

    private static bool Marked(string path, string text, string marker, string expected)
    {
        if (!text.Contains(marker, StringComparison.Ordinal)) return false;
        // Compare the generated block ignoring only indentation and line endings.
        if (!TrimLines(text).Contains(TrimLines(expected), StringComparison.Ordinal))
            throw new UsageException($"Registration marker exists with different content in {path}; review it manually.");
        return true;
    }
    private static string TrimLines(string s) => string.Join('\n', s.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(x => x.Trim()));
    private static string Indent(string s, int spaces) => string.Join('\n', s.Split('\n').Select(x => new string(' ', spaces) + x));
    private static string Join(IEnumerable<string> parts) => string.Join(", ", parts);
    private static string JoinLines(IEnumerable<string> parts) => string.Join("\n", parts);
    private static string Literal(string value) => JsonSerializer.Serialize(value, new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    private sealed record Field(FieldInput Raw, string? Namespace, string? Key)
    {
        internal string Name => Raw.Name;
        internal string Param => "value" + Name;
        internal string ApiBase => Raw.Type switch { "string" => "string", "integer" => "int", "decimal" => "decimal", "boolean" => "bool", "date" => "DateOnly", _ => "Guid" };
        internal string Api => ApiBase + (Raw.Required ? "" : "?");
        internal string Domain => (Key ?? ApiBase) + (Raw.Required ? "" : "?");
        internal string ToDomain(string value)
        {
            if (Key is not null) return Raw.Required ? $"new {Key}({value})" : $"{value}.HasValue ? new {Key}({value}.Value) : null";
            if (Raw.Type != "string") return value;
            return Raw.Required ? $"{value}!.Trim()" : $"string.IsNullOrWhiteSpace({value}) ? null : {value}!.Trim()";
        }
        internal string Comparison(string value) => Key is null ? value : $"new {Key}({value})";
        internal string FromDomain(string value) => Key is null ? value : Raw.Required ? value + ".Value" : $"{value}.HasValue ? {value}.Value.Value : (Guid?)null";
        internal string QueryParameter() => Raw.Type switch
        {
            "date" => $"{Name} = browse.{Name}?.ToString(\"yyyy-MM-dd\", System.Globalization.CultureInfo.InvariantCulture)",
            "decimal" => $"{Name} = browse.{Name}?.ToString(System.Globalization.CultureInfo.InvariantCulture)",
            _ => $"browse.{Name}"
        };
        internal IEnumerable<(string Expression, string Message)> FailConditions(string value)
        {
            if (Raw.Type == "string")
            {
                if (Raw.Required) yield return ($"string.IsNullOrWhiteSpace({value})", $"{Raw.Label} الزامی است.");
                yield return ($"{value}?.Trim().Length > {Raw.MaxLength}", $"حداکثر طول {Raw.Label}: {Raw.MaxLength}.");
            }
            if (Raw.Type is "guid" or "reference")
                yield return (Raw.Required ? $"{value} == Guid.Empty" : $"{value}.HasValue && {value}.Value == Guid.Empty", $"شناسهٔ {Raw.Label} معتبر نیست.");
            if (Raw.Type == "date" && Raw.Required) yield return ($"{value} == default", $"{Raw.Label} الزامی است.");
            if (Raw.Min is { } min) yield return ($"{value} < {Bound(min)}", $"{Raw.Label} کمتر از حد مجاز است.");
            if (Raw.Max is { } max) yield return ($"{value} > {Bound(max)}", $"{Raw.Label} بیش از حد مجاز است.");
            if (Raw.Type == "decimal")
                yield return (Raw.Required ? $"decimal.Round({value}, 4) != {value}" : $"{value}.HasValue && decimal.Round({value}.Value, 4) != {value}.Value",
                    $"{Raw.Label} حداکثر چهار رقم اعشار دارد.");
        }
        internal string Bound(decimal bound) => bound.ToString(CultureInfo.InvariantCulture) + (Raw.Type == "decimal" ? "m" : "");
        internal string TestValue(int index = 0) => Raw.Type switch
        {
            "string" => Literal(new string(index == 0 ? 'a' : 'b', Math.Min(5, Raw.MaxLength!.Value))),
            "date" => "new DateOnly(2026, 3, 25)",
            "boolean" => index == 0 ? "true" : "false",
            "guid" => "Guid.CreateVersion7()",
            "reference" => Raw.Required ? "Guid.CreateVersion7()" : "null",
            _ => Bound(Math.Clamp(index + 1m, Raw.Min ?? -1_000_000_000m, Raw.Max ?? 1_000_000_000m))
        };
    }
}
