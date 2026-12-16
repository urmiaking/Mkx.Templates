using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Mkx.Tools;

internal sealed record Project(string Path, string Name, string Role);
internal sealed record Workspace(string Root, string Solution, IReadOnlyList<Project> Projects, ProjectContract Contract)
{
    internal static Workspace Find(string? rootArg, string? solutionArg)
    {
        var start = Path.GetFullPath(rootArg ?? ".");
        if (!Directory.Exists(start)) throw new UsageException("Workspace directory does not exist.");
        if (solutionArg is not null)
        {
            var supplied = Path.GetFullPath(solutionArg, start);
            if (!PathSafety.IsWithin(start, supplied) || !File.Exists(supplied))
                throw new UsageException("The supplied solution must be an existing file in --root.");
            return Load(Path.GetDirectoryName(supplied)!, supplied);
        }
        for (var dir = new DirectoryInfo(start); dir is not null; dir = rootArg is null ? dir.Parent : null)
        {
            foreach (var candidate in new[] { dir.FullName, Path.Combine(dir.FullName, "template-content") })
            {
                if (!Directory.Exists(candidate)) continue;
                var solutions = Directory.EnumerateFiles(candidate, "*.slnx").Concat(Directory.EnumerateFiles(candidate, "*.sln"))
                    .Order(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
                if (solutions.Length == 1) return Load(candidate, solutions[0]);
                if (solutions.Length > 1) throw new UsageException("Multiple solutions found; give --root and --solution.");
            }
        }
        throw new UsageException("No .slnx or .sln workspace found; give --root.");
    }

    internal static Workspace Load(string root, string solution)
    {
        var extension = Path.GetExtension(solution);
        var content = PathSafety.ReadText(solution, 1_000_000);
        var paths = extension.ToLowerInvariant() switch
        {
            ".slnx" => XDocument.Parse(content).Descendants().Where(x => x.Name.LocalName == "Project")
                .Select(x => x.Attribute("Path")?.Value).OfType<string>().ToArray(),
            ".sln" => Regex.Matches(content, """(?m)^Project\([^)]*\)\s*=\s*"[^"]+",\s*"([^"]+\.[a-z]+proj)"\s*,""")
                .Cast<Match>().Select(x => x.Groups[1].Value).ToArray(),
            _ => throw new UsageException("Expected .slnx or .sln.")
        };
        if (paths.Length is < 1 or > 80) throw new UsageException("Expected 1–80 projects in the solution.");
        var configPath = Path.Combine(root, "mkx.project.json");
        var contract = File.Exists(configPath)
            ? JsonSerializer.Deserialize<ProjectContract>(PathSafety.ReadText(PathSafety.Inside(root, "mkx.project.json"), 128_000), Program.Json)
                ?? throw new UsageException("Project contract cannot be null.")
            : new();
        contract.Validate(root);

        var projects = paths.Select(path =>
        {
            var full = PathSafety.Inside(root, path);
            if (!File.Exists(full)) throw new UsageException($"Solution project is missing: {PathSafety.Relative(root, full)}.");
            var relative = PathSafety.Relative(root, full);
            var name = Path.GetFileNameWithoutExtension(full);
            return new Project(relative, name, contract.Roles?.GetValueOrDefault(relative) ?? GuessRole(name));
        }).ToArray();
        if (projects.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new UsageException("Duplicate project path in solution.");
        if (contract.Roles?.Keys.Any(p => !projects.Any(q => q.Path == p)) is true)
            throw new UsageException("Project role override does not match a solution project path.");
        return new(root, PathSafety.Relative(root, solution), projects, contract);
    }

    internal static readonly string[] Roles = ["domain", "infrastructure", "application", "shared", "server", "client", "tests",
        "sdk-domain", "sdk-infrastructure", "sdk-application", "sdk-api", "sdk-server-shared", "sdk-shared", "other"];
    internal static string GuessRole(string name) => name switch
    {
        var n when n.EndsWith(".Sdk.Server.Domain") => "sdk-domain",
        var n when n.EndsWith(".Sdk.Server.Infrastructure") => "sdk-infrastructure",
        var n when n.EndsWith(".Sdk.Server.Application") => "sdk-application",
        var n when n.EndsWith(".Sdk.Server.Api") => "sdk-api",
        var n when n.EndsWith(".Sdk.Server.Shared") => "sdk-server-shared",
        var n when n.EndsWith(".Sdk.Shared") => "sdk-shared",
        var n when n.EndsWith(".Infrastructure") => "infrastructure",
        var n when n.EndsWith(".Application") => "application",
        var n when n.EndsWith(".Domain") => "domain",
        var n when n.EndsWith(".Shared") => "shared",
        var n when n.EndsWith(".Server") => "server",
        var n when n.EndsWith(".Client") => "client",
        var n when n.EndsWith(".Tests") => "tests",
        _ => "other"
    };

    internal Project? Owner(string path) => Projects
        .Where(x => path.StartsWith((Path.GetDirectoryName(x.Path) ?? "").Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(x => x.Path.Length).FirstOrDefault();
    internal Project RequireRole(string role)
    {
        var set = Projects.Where(x => x.Role == role).ToArray();
        return set.Length == 1 ? set[0] : throw new UsageException($"Scaffolding needs one '{role}' project; found {set.Length}. Configure roles in mkx.project.json.");
    }
}

internal sealed record VerificationRule(string Id, string[] Paths, string[]? TestClasses = null, string[]? NodeTests = null);
internal sealed record FeatureEntry(string Name, string[] Paths, string[]? Guides = null);
internal sealed record GuardException(string Rule, string Path, string Reason);
internal sealed record ProjectContract(
    int SchemaVersion = 1, string Template = "Mkx.Templates.Blazor", string? TemplateVersion = null, string ToolCompatibility = "0.1",
    Dictionary<string, string>? Roles = null, VerificationRule[]? Verification = null, FeatureEntry[]? Features = null,
    GuardException[]? GuardExceptions = null)
{
    internal void Validate(string root)
    {
        if (SchemaVersion != 1 || ToolCompatibility != "0.1")
            throw new UsageException("Unsupported mkx.project.json schema/tool major-minor compatibility.");
        if (Template is null || Template.Length is < 1 or > 100 || TemplateVersion is { Length: > 64 }) throw new UsageException("Invalid template contract identity.");
        if (Roles?.Count > 80 || Verification?.Length > 60 || Features?.Length > 100 || GuardExceptions?.Length > 80)
            throw new UsageException("Project contract exceeds its safety bounds.");
        if (Roles is not null)
            foreach (var (path, role) in Roles)
                if (PathSafety.Normalize(path) != path || !Workspace.Roles.Contains(role)) throw new UsageException("Invalid project role mapping.");
        foreach (var x in Verification ?? [])
        {
            if (x is null || !Identifier.Simple(x.Id) || x.Paths is null || x.Paths.Length is < 1 or > 40 || x.TestClasses?.Length > 30 || x.NodeTests?.Length > 40)
                throw new UsageException("Invalid verification rule.");
            foreach (var glob in x.Paths) Glob.Validate(glob);
            foreach (var item in x.TestClasses ?? [])
                if (!Identifier.Qualified(item)) throw new UsageException($"Invalid test class selector in {x.Id}.");
            foreach (var item in x.NodeTests ?? [])
                if (!PathSafety.Normalize(item).StartsWith("Tests/browser/", StringComparison.Ordinal) || !item.EndsWith(".test.mjs", StringComparison.Ordinal))
                    throw new UsageException("Node verify mappings must point to Tests/browser/*.test.mjs.");
        }
        foreach (var x in Features ?? [])
        {
            if (x is null || !Identifier.Simple(x.Name) || x.Paths is null || x.Paths.Length is < 1 or > 30 || x.Guides?.Length > 10)
                throw new UsageException("Invalid feature registry entry.");
            foreach (var path in x.Paths) Glob.Validate(path);
            foreach (var path in x.Guides ?? [])
                if (!PathSafety.Normalize(path).StartsWith("docs/ai/", StringComparison.Ordinal))
                    throw new UsageException("Feature guide must be under docs/ai.");
        }
        foreach (var x in GuardExceptions ?? [])
            if (x is null || !Identifier.Simple(x.Rule) || string.IsNullOrWhiteSpace(x.Reason) || x.Reason.Length > 260 || !PathSafety.IsWithin(root, PathSafety.Inside(root, x.Path)))
                throw new UsageException("Guard exceptions need an exact local path and a reason.");
    }
}

internal static class PathSafety
{
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal static string Normalize(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 420 || relative.Any(char.IsControl))
            throw new UsageException("Invalid or oversized workspace path.");
        var value = relative.Replace('\\', '/');
        if (value.StartsWith('/') || value.Contains(':') || value.Split('/').Any(x => x is "" or "." or ".."))
            throw new UsageException("Workspace paths must be relative and cannot traverse directories.");
        return value;
    }
    internal static string Inside(string root, string path)
    {
        var normalized = Normalize(path);
        var full = Path.GetFullPath(normalized, root);
        if (!IsWithin(root, full)) throw new UsageException("Path escapes workspace.");
        var current = root;
        foreach (var part in normalized.Split('/'))
        {
            current = Path.Combine(current, part);
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new UsageException($"Symlink/reparse path is not accepted: {normalized}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return full;
    }
    internal static bool IsWithin(string root, string path)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, Comparison) && !string.Equals(prefix, path, Comparison);
    }
    internal static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    internal static string ReadText(string fullPath, int maxBytes)
    {
        using var input = File.OpenRead(fullPath);
        if (input.Length > maxBytes) throw new UsageException($"Input exceeds {maxBytes} bytes: {Path.GetFileName(fullPath)}.");
        using var reader = new StreamReader(input);
        var buffer = new char[maxBytes + 1];
        var length = reader.ReadBlock(buffer);
        if (length > maxBytes) throw new UsageException("Input grew beyond size budget.");
        return new string(buffer, 0, length);
    }
}

internal static partial class Identifier
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SimplePattern();
    internal static bool Simple(string? value) => value is not null && SimplePattern().IsMatch(value);
    internal static bool Qualified(string? value) => value is { Length: <= 200 } && value.Split('.').All(Simple);
    internal static bool Pascal(string? value) => Simple(value) && char.IsAsciiLetterUpper(value![0]);
}

internal static class Glob
{
    internal static void Validate(string value)
    {
        if (value is null || value.Length > 240 || value.Contains('[') || value.Contains(']')) throw new UsageException("Unsupported path glob.");
        _ = PathSafety.Normalize(value);
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> Cache = new(StringComparer.Ordinal);
    internal static bool Match(string pattern, string path) => Cache.GetOrAdd(pattern, static key =>
    {
        var regex = Regex.Escape(key).Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal);
        return new Regex("^" + regex + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(150));
    }).IsMatch(path);
}
