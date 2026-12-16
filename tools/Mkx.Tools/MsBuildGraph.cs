using System.Text.Json;

namespace Mkx.Tools;

internal sealed record GraphProject(Project Project, string Assembly, string Namespace, bool IsTest, IReadOnlyList<string> References);
internal sealed record Graph(IReadOnlyList<GraphProject> Projects, IReadOnlyList<string> Incomplete)
{
    internal bool Complete => Incomplete.Count == 0;
    internal IReadOnlyList<GraphProject> ReverseClosure(IEnumerable<Project> from)
    {
        var seen = from.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var x in Projects)
                if (x.References.Any(seen.Contains)) changed |= seen.Add(x.Project.Path);
        }
        return Projects.Where(x => seen.Contains(x.Project.Path)).ToArray();
    }

    internal bool Reaches(string start, string target)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.TryPop(out var next))
        {
            if (!visited.Add(next)) continue;
            if (next.Equals(target, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var x in Projects.FirstOrDefault(x => x.Project.Path.Equals(next, StringComparison.OrdinalIgnoreCase))?.References ?? [])
                stack.Push(x);
        }
        return false;
    }
}

internal static class MsBuildGraph
{
    internal static async Task<Graph> Read(Workspace ws, IProcessRunner runner, string configuration, CancellationToken ct, TimeSpan? budget = null,
        IReadOnlyList<Project>? selected = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var planningBudget = budget ?? TimeSpan.FromSeconds(40);
        deadline.CancelAfter(planningBudget);
        var token = deadline.Token;
        using var queue = new SemaphoreSlim(4);
        (GraphProject? Result, string? Why)[] result;
        try
        {
            result = await Task.WhenAll((selected ?? ws.Projects).Select(async p =>
            {
                await queue.WaitAsync(token);
                try
                {
                    return await Evaluate(ws, p, runner, configuration, token);
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or
                                               IOException or UsageException or System.ComponentModel.Win32Exception)
                {
                    return (null, $"{p.Path}: graph metadata could not be evaluated.");
                }
                finally { queue.Release(); }
            }));
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return new([], [$"Project graph exceeded the {planningBudget.TotalSeconds:0.#}s planning budget."]);
        }
        var known = ws.Projects.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failures = result.Where(x => x.Result is null).Select(x => x.Why!).ToList();
        foreach (var item in result.Select(x => x.Result).OfType<GraphProject>())
            foreach (var r in item.References.Where(x => !known.Contains(x))) failures.Add($"{item.Project.Path}: reference outside solution: {r}");
        return new(result.Select(x => x.Result).OfType<GraphProject>().ToArray(), failures.Distinct().Take(80).ToArray());
    }

    private static async Task<(GraphProject? Result, string? Why)> Evaluate(Workspace ws, Project p, IProcessRunner runner, string config, CancellationToken ct)
    {
        var json = await EvaluatePass(null);
        if (json is null) return (null, $"{p.Path}: MSBuild evaluation failed.");
        using (json)
        {
            var props = json.RootElement.GetProperty("Properties");
            string Property(string key) => props.GetProperty(key).GetString() ?? "";
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!ReadRefs(json, refs)) return (null, $"{p.Path}: referenced project escapes workspace.");
            var frameworks = Property("TargetFrameworks").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (frameworks.Length > 8) return (null, $"{p.Path}: too many target frameworks for bounded evaluation.");
            foreach (var framework in frameworks)
            {
                if (framework.Length > 100 || framework.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.')))
                    return (null, $"{p.Path}: unsupported target framework value.");
                using var inner = await EvaluatePass(framework);
                if (inner is null || !ReadRefs(inner, refs)) return (null, $"{p.Path}: failed evaluation for {framework}.");
            }
            return (new(p, Property("AssemblyName"), Property("RootNamespace"), Property("IsTestProject").Equals("true", StringComparison.OrdinalIgnoreCase), refs.Order(StringComparer.Ordinal).ToArray()), null);
        }

        async Task<JsonDocument?> EvaluatePass(string? framework)
        {
            var command = new List<string> { "msbuild", "./" + p.Path, "-nologo", "-getProperty:AssemblyName,RootNamespace,IsTestProject,TargetFrameworks", "-getItem:ProjectReference",
                $"-property:Configuration={config}" };
            if (framework is not null) command.Add($"-property:TargetFramework={framework}");
            var run = await runner.Run("dotnet", command, ws.Root, 128_000, TimeSpan.FromSeconds(40), ct);
            if (run.ExitCode != 0 || run.Truncated) return null;
            var start = run.Stdout.IndexOf('{');
            var end = run.Stdout.LastIndexOf('}');
            if (start < 0 || end < start) return null;
            try { return JsonDocument.Parse(run.Stdout[start..(end + 1)]); } catch (JsonException) { return null; }
        }

        bool ReadRefs(JsonDocument result, HashSet<string> references)
        {
            foreach (var x in result.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray())
            {
                var full = x.GetProperty("FullPath").GetString();
                if (full is null || !PathSafety.IsWithin(ws.Root, full)) return false;
                var relative = PathSafety.Relative(ws.Root, full);
                _ = PathSafety.Inside(ws.Root, relative);
                references.Add(relative);
            }
            return true;
        }
    }
}
