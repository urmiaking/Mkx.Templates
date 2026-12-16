using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mkx.Tools;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var json = args.Contains("--json", StringComparer.Ordinal);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Emit(new { version = Version, usage = Help }, Help, json);
                return 0;
            }
            if (args.Length == 1 && args[0] == "--version")
            {
                Console.WriteLine(Version);
                return 0;
            }

            var command = args[0];
            var parsed = new Arguments(args.Skip(1), command switch
            {
                "doctor" => "--root --solution",
                "verify" => "--root --solution --base --file --configuration --log-dir",
                "guard" => "--root --solution",
                "context" => "--root --solution --feature --base --limit --max-bytes --provider-index",
                "scaffold" => "--root --solution --spec --only --blueprint --expect-plan",
                _ => throw new UsageException($"Unknown command '{Clip(command, 80)}'.")
            }, command switch
            {
                "verify" => "--plan --smart --full --warnings-as-errors",
                "context" => "--changed --details",
                "scaffold" => "--apply",
                _ => ""
            });
            if (parsed.Has("--help"))
            {
                Emit(new { version = Version, usage = Help }, Help, json);
                return 0;
            }

            var workspace = Workspace.Find(parsed.Value("--root"), parsed.Value("--solution"));
            var runner = new ProcessRunner();
            var cancellation = stop.Token;
            return command switch
            {
                "doctor" => await ContextCommand.Doctor(workspace, runner, json, cancellation),
                "verify" => await VerifyCommand.Run(workspace, parsed, runner, json, cancellation),
                "guard" => await Guard.Run(workspace, runner, json, cancellation),
                "context" => await ContextCommand.Run(workspace, parsed, runner, json, cancellation),
                "scaffold" => await Scaffold.Run(workspace, parsed, runner, json, cancellation),
                _ => throw new UnreachableException()
            };
        }
        catch (OperationCanceledException)
        {
            Error("cancelled", "Operation cancelled.", json);
            return 130;
        }
        catch (Exception e) when (e is UsageException or InvalidDataException or JsonException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Error("blocked", Clip(e.Message, 600), json);
            return 2;
        }
    }

    internal const string Help = """
        mkx doctor [--root DIR] [--solution PATH] [--json]
        mkx verify [--plan|--smart|--full] [--base REF | --file PATH ...]
                   [--configuration Debug|Release] [--warnings-as-errors] [--log-dir DIR] [--json]
        mkx guard [--root DIR] [--solution PATH] [--json]
        mkx context --feature NAME | --changed [--base REF] [--limit 1..30]
                    [--max-bytes 1024..16384] [--details] [--provider-index PATH] [--json]
        mkx scaffold --spec FILE [--only domain,storage,contracts,service,api,client,ui,tests]
                     [--blueprint DIR] [--apply [--expect-plan SHA256]] [--json]

        Use --root and --solution to select a local Mkx workspace.
        Verify defaults to --plan; scaffold previews unless --apply is explicit.
        Exit codes: 0 executed or advised, 1 checks or conflicts, 2 blocked/other gate required, 130 cancelled.
        """;

    internal static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);
    internal static string Clip(string value, int limit) => value.Length <= limit ? value : value[..limit] + "…";
    internal static void Emit(object value, string human, bool json)
        => Console.WriteLine(json ? JsonSerializer.Serialize(value, Json) : human.TrimEnd());
    internal static void Error(string status, string message, bool json)
    {
        if (json) Emit(new { status, message }, "", true);
        else Console.Error.WriteLine(message);
    }
}

internal sealed class UsageException(string message) : Exception(message);

internal sealed class Arguments
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    internal Arguments(IEnumerable<string> args, string valueNames, string flags)
    {
        var expected = valueNames.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var noValues = (flags + " --json --help").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        using var it = args.GetEnumerator();
        while (it.MoveNext())
        {
            var key = it.Current;
            if (!noValues.Contains(key) && !expected.Contains(key))
                throw new UsageException($"Unrecognized option '{Program.Clip(key, 100)}'.");
            if (!values.TryAdd(key, []) && key != "--file")
                throw new UsageException($"{key} may only be provided once.");
            if (expected.Contains(key))
            {
                if (!it.MoveNext() || it.Current.StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(it.Current))
                    throw new UsageException($"{key} requires a value.");
                values[key].Add(it.Current);
            }
        }
    }

    internal bool Has(string name) => values.ContainsKey(name);
    internal string? Value(string name) => values.GetValueOrDefault(name)?.FirstOrDefault();
    internal IReadOnlyList<string> Many(string name) => values.TryGetValue(name, out var list) ? list : [];
    internal int Integer(string name, int fallback, int min, int max)
    {
        if (!Has(name)) return fallback;
        var value = Value(name);
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
            throw new UsageException($"{name} must be between {min} and {max}.");
        return n;
    }
}
