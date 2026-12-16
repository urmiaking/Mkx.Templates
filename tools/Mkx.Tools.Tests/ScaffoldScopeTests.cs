using System.Text.Json;
using Mkx.Tools;

internal static class ScaffoldScopeTests
{
    internal static async Task DomainOnly()
    {
        using var f = new Fixture();
        var root = f.Workspace.Root;
        var domain = "src/Demo.Domain/Demo.Domain.csproj";
        var sdk = "src/Demo.Sdk.Server.Domain/Demo.Sdk.Server.Domain.csproj";
        var unrelated = "src/Demo.Server/Demo.Server.csproj";
        f.Write(sdk, """<Project Sdk="Microsoft.NET.Sdk"/>""");
        var solution = f.Write("DomainOnly.slnx", $"<Solution><Project Path=\"{domain}\"/><Project Path=\"{sdk}\"/><Project Path=\"{unrelated}\"/></Solution>");
        var ws = Workspace.Load(root, solution);
        var spec = f.Write("spec.json", """
            {"schemaVersion":1,"entity":"DeliveryNote","collection":"DeliveryNotes","route":"delivery-notes","label":"Note",
             "fields":[{"name":"Name","type":"string","label":"Name","maxLength":30}]}
            """);
        var runner = new RecordingRunner((exe, a, _) =>
        {
            if (exe == "git") return Task.FromResult(new ProcessResult(0, "", "", 0, false));
            var name = a[1] == "./" + domain ? "Demo.Domain" : a[1] == "./" + sdk ? "Demo.Sdk.Server.Domain" :
                throw new InvalidOperationException("An unrelated layer was evaluated.");
            var metadata = JsonSerializer.Serialize(new
            {
                Properties = new { AssemblyName = name, RootNamespace = name, IsTestProject = "", TargetFrameworks = "" },
                Items = new { ProjectReference = Array.Empty<object>() }
            });
            return Task.FromResult(new ProcessResult(0, metadata, "", 0, false));
        });
        using var capture = new StringWriter();
        var prior = Console.Out;
        Console.SetOut(capture);
        try
        {
            var a = new Arguments(["--spec", spec, "--only", "domain"], "--spec --only", "");
            if (await Scaffold.Run(ws, a, runner, true, CancellationToken.None) != 0) throw new InvalidOperationException("Expected usable preview.");
        }
        finally { Console.SetOut(prior); }
        using var json = JsonDocument.Parse(capture.ToString());
        var result = json.RootElement;
        var files = result.GetProperty("files");
        var generatedPath = files[0].GetProperty("path").GetString();
        if (result.GetProperty("status").GetString() != "preview" || result.GetProperty("risk").GetString() != "source-only"
            || files.GetArrayLength() != 1 || generatedPath is null || File.Exists(PathSafety.Inside(root, generatedPath))
            || runner.Seen.Count(x => x[0] == "dotnet") != 2)
            throw new InvalidOperationException("Domain preview didn't stay in the requested scope.");
    }
}
