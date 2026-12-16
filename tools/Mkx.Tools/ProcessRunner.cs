using System.Diagnostics;
using System.Text;

namespace Mkx.Tools;

internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, double Seconds, bool Truncated);
internal interface IProcessRunner
{
    Task<ProcessResult> Run(string file, IReadOnlyList<string> args, string cwd, int maxChars, TimeSpan timeout, CancellationToken cancellation, string? log = null);
}

internal sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> Run(string file, IReadOnlyList<string> args, string cwd, int maxChars, TimeSpan timeout, CancellationToken cancellation, string? log = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd, RedirectStandardError = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        var sw = Stopwatch.StartNew();
        // Keep exact stdout/stderr separately. Never echo child logs as agent context.
        using var logOut = log is null ? null : new StreamWriter(log, false, Encoding.UTF8);
        using var logErr = log is null ? null : new StreamWriter(log + ".stderr", false, Encoding.UTF8);
        using var process = Process.Start(info) ?? throw new IOException($"Could not start {file}.");
        var stdout = Read(process.StandardOutput, maxChars, logOut);
        var stderr = Read(process.StandardError, maxChars, logErr);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            // A descendant may hold inherited pipe handles after the direct process stops.
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { }
            if (cancellation.IsCancellationRequested) throw;
            return new ProcessResult(124, "", $"Timed out after {timeout.TotalSeconds:0} seconds.", sw.Elapsed.TotalSeconds, false);
        }
        var a = await stdout;
        var b = await stderr;
        return new ProcessResult(process.ExitCode, a.Value, b.Value, sw.Elapsed.TotalSeconds, a.Truncated || b.Truncated);
    }

    private static async Task<(string Value, bool Truncated)> Read(StreamReader input, int max, StreamWriter? log)
    {
        char[] buffer = new char[4096];
        var captured = new StringBuilder(Math.Min(4096, max));
        var truncated = false;
        while (true)
        {
            var n = await input.ReadAsync(buffer.AsMemory());
            if (n == 0) break;
            if (log is not null) await log.WriteAsync(buffer.AsMemory(0, n));
            var take = Math.Min(n, max - captured.Length);
            if (take > 0) captured.Append(buffer, 0, take);
            truncated |= take < n;
        }
        return (captured.ToString(), truncated);
    }
}
