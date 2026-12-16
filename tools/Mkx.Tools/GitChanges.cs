namespace Mkx.Tools;

internal sealed record ChangedPath(string Path, string Kind, bool OutsideWorkspace = false);
internal sealed record ChangeSet(string Revision, IReadOnlyList<ChangedPath> Files, bool Truncated, string? Notice = null, string Basis = "worktree", bool TemplateRepository = false);

internal static class GitChanges
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    internal static async Task<string?> ReadRevision(Workspace ws, IProcessRunner runner, CancellationToken ct)
    {
        try
        {
            var result = await runner.Run("git", ["--no-optional-locks", "rev-parse", "--verify", "HEAD"], ws.Root, 256, Timeout, ct);
            var value = result.Stdout.Trim();
            return result.ExitCode == 0 && !result.Truncated && IsObjectId(value) ? value : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    internal static async Task<ChangeSet> Read(Workspace ws, IProcessRunner runner, string? compare, IReadOnlyList<string> explicitFiles, CancellationToken ct)
    {
        if (explicitFiles.Count > 500) throw new UsageException("Use at most 500 --file selectors.");
        if (explicitFiles.Count > 0 && compare is not null) throw new UsageException("--base and --file cannot be combined.");
        if (explicitFiles.Count > 0)
            return new("explicit", explicitFiles.Select(p =>
            {
                var relative = PathSafety.Normalize(p);
                return new ChangedPath(relative, File.Exists(PathSafety.Inside(ws.Root, relative)) ? "explicit" : "explicit:D");
            }).Distinct().ToArray(), false, "Only the supplied paths are in scope; this is not a worktree review.", "explicit-paths");

        ProcessResult root;
        try { root = await runner.Run("git", ["--no-optional-locks", "rev-parse", "--show-toplevel"], ws.Root, 8192, Timeout, ct); }
        catch (System.ComponentModel.Win32Exception) when (compare is null)
        {
            return Unavailable("Git is unavailable; supply existing --file paths to limit verification.");
        }
        if (root.ExitCode != 0 || root.Truncated)
        {
            if (compare is not null) throw new UsageException("--base requires an accessible Git worktree.");
            return Unavailable("Git changes could not be established; supply existing --file paths to limit verification.");
        }
        var repo = Path.GetFullPath(root.Stdout.TrimEnd('\r', '\n'));
        var prefix = PathSafety.Relative(repo, ws.Root);
        prefix = prefix == "." ? "" : prefix + "/";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var files = new Dictionary<string, ChangedPath>(StringComparer.Ordinal);
        var basis = compare is null ? "worktree" : "base-and-worktree";

        var status = await runner.Run("git",
            ["--no-optional-locks", "status", "--porcelain=v2", "--branch", "--untracked-files=all", "--renames", "--ignore-submodules=none", "-z"],
            repo, 800_000, Timeout, ct);
        if (status.ExitCode != 0 && compare is not null)
            throw new UsageException("Working changes could not be read in addition to --base.");
        if (status.ExitCode != 0) return Unavailable("Git status failed; no focused change list was established.");
        var truncated = status.Truncated;
        var revision = "unknown";
        if (!truncated)
        {
            var parsed = ParseStatus(status.Stdout);
            revision = parsed.Revision;
            Add(parsed.Changes);
        }

        if (compare is not null)
        {
            if (compare.Length > 250 || compare.StartsWith('-') || compare.Any(char.IsControl))
                throw new UsageException("Invalid base ref.");
            var check = await runner.Run("git", ["--no-optional-locks", "rev-parse", "--verify", "--end-of-options", compare + "^{commit}"], repo, 256, Timeout, ct);
            var sha = check.Stdout.Trim();
            if (check.ExitCode != 0 || check.Truncated || !IsObjectId(sha))
                throw new UsageException("Could not resolve --base to a commit.");
            var diff = await runner.Run("git", ["--no-optional-locks", "diff", "--name-status", "-z", "--find-renames", "--no-ext-diff", sha, "--"], repo, 800_000, Timeout, ct);
            if (diff.ExitCode != 0) throw new UsageException("Git comparison failed; no verification plan was executed.");
            truncated |= diff.Truncated;
            if (!diff.Truncated) Add(Parse(diff.Stdout, "base"));
        }
        var templateRepository = File.Exists(Path.Combine(repo, "Mkx.Templates.Blazor.csproj")) &&
                                 File.Exists(Path.Combine(repo, "scripts", "verify-template.ps1"));
        return new(revision, files.Values.OrderBy(x => x.Path, StringComparer.Ordinal).ToArray(), truncated, Basis: basis, TemplateRepository: templateRepository);

        void Add(IEnumerable<(string Path, string Kind)> matches)
        {
            foreach (var (candidate, kind) in matches)
            {
                if (files.Count >= 5000) { truncated = true; break; }
                var path = PathSafety.Normalize(candidate);
                var inside = path.StartsWith(prefix, comparison);
                var value = new ChangedPath(inside ? path[prefix.Length..] : path, kind, !inside);
                var key = (inside ? "workspace:" : "repository:") + value.Path;
                if (files.TryGetValue(key, out var existing))
                    files[key] = existing with { Kind = string.Join('+', (existing.Kind + "+" + kind).Split('+').Distinct(StringComparer.Ordinal)) };
                else files.Add(key, value);
            }
        }
    }

    private static bool IsObjectId(string value) => value.Length is 40 or 64 && value.All(Uri.IsHexDigit);
    private static ChangeSet Unavailable(string why) => new("unversioned", [], true, why, "unavailable");

    internal static (string Revision, IReadOnlyList<(string Path, string Kind)> Changes) ParseStatus(string nulText)
    {
        var rows = nulText.Split('\0');
        var end = rows.Length - 1;
        if (rows[end].Length != 0) throw new UsageException("Incomplete Git status response.");
        var revision = "unknown";
        var changes = new List<(string Path, string Kind)>();
        for (var i = 0; i < end; i++)
        {
            var row = rows[i];
            if (row.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                var objectId = row["# branch.oid ".Length..];
                revision = IsObjectId(objectId) ? objectId : objectId == "(initial)" ? "unborn" : "unknown";
            }
            else if (row.StartsWith("# ", StringComparison.Ordinal) || row.StartsWith("! ", StringComparison.Ordinal)) continue;
            else if (row.StartsWith("? ", StringComparison.Ordinal)) changes.Add((row[2..], "untracked"));
            else
            {
                var parts = row.Split(' ', row.Length == 0 ? 0 : row[0] switch { '1' => 9, '2' => 10, 'u' => 11, _ => 0 });
                if (row.Length == 0 || parts.Length != (row[0] switch { '1' => 9, '2' => 10, 'u' => 11, _ => -1 }) || parts[1].Length != 2)
                    throw new UsageException("Incomplete Git status record.");
                var path = parts[^1];
                if (row[0] == 'u') { changes.Add((path, "worktree:conflict")); continue; }
                var original = row[0] == '2' && ++i < end ? rows[i] : null;
                if (row[0] == '2' && original is null) throw new UsageException("Incomplete Git rename/copy record.");
                Add(parts[1][0], "staged");
                Add(parts[1][1], "unstaged");

                void Add(char state, string origin)
                {
                    if (state == '.') return;
                    if (state is 'R' or 'C')
                    {
                        if (original is null) throw new UsageException("Missing Git rename/copy source.");
                        changes.Add((original, origin + (state == 'R' ? ":renamed-from" : ":copied-from")));
                        changes.Add((path, origin + (state == 'R' ? ":renamed-to" : ":copied-to")));
                    }
                    else changes.Add((path, origin + ":" + state));
                }
            }
        }
        return (revision, changes);
    }

    internal static IEnumerable<(string Path, string Kind)> Parse(string nulText, string origin)
    {
        if (nulText.Length == 0) yield break;
        var items = nulText.Split('\0');
        var end = items.Length - 1;
        if (items[end].Length != 0) throw new UsageException("Incomplete Git name-status response.");
        for (int i = 0; i < end;)
        {
            var change = items[i++];
            if (change.Length == 0 || i >= end) throw new UsageException("Incomplete Git name-status record.");
            if (change[0] is 'C' or 'R')
            {
                if (i + 1 >= end) throw new UsageException("Incomplete Git rename/copy record.");
                yield return (items[i++], origin + (change[0] == 'R' ? ":renamed-from" : ":copied-from"));
                yield return (items[i++], origin + (change[0] == 'R' ? ":renamed-to" : ":copied-to"));
            }
            else yield return (items[i++], origin + ":" + change[0]);
        }
    }
}
