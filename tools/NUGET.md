# Mkx.Tools

An optional local .NET tool for solutions created with [Mkx.Templates.Blazor](https://www.nuget.org/packages/Mkx.Templates.Blazor). The `mkx` CLI helps find relevant files, pick verification checks, inspect architecture conventions and preview conventional new features. It is not an application dependency and does not require an AI service or a code index.

## Install in your solution

Use the .NET 11 SDK. From the generated solution directory, use its existing `dotnet-tools.json` local manifest, which already pins EF tools. Run `dotnet new tool-manifest` first **only if** your repository does not already have one.

```bash
dotnet tool install Mkx.Tools --local --version 0.1.0
dotnet tool run mkx -- doctor --json
```

Commit the pinned manifest if your team shares it and run `dotnet tool restore` on another checkout. Git provides change discovery. Node.js is needed when running the generated browser-behavior test suites. The CLI has an independent version from the template.

## Common workflows

```bash
dotnet tool run mkx -- context --feature SampleItems --json
dotnet tool run mkx -- verify --smart
dotnet tool run mkx -- verify --full
```

Use a direct file search or native test when the answer is already clear. Context returns a bounded list of locations, not full source or proof of behavior. Use `verify --plan` to see the scope **without** building. `--smart` can fall back to a full check if it cannot establish focused coverage. Use `--full` for an explicit full solution run. It does not replace your app's separate release, database, or browser checks.

For a conventional new feature, start with a [sample feature spec](https://github.com/urmiaking/Mkx.Templates/blob/master/tools/samples/warehouse-bin.json), adapt it to your app, and preview the output before applying:

```bash
dotnet tool run mkx -- scaffold --spec my-feature.json --json
dotnet tool run mkx -- scaffold --spec my-feature.json --apply --expect-plan PREVIEW_SHA256
```

Replace `PREVIEW_SHA256` with the returned `planId`. The CLI refuses a changed preview or conflicting source. Use `--only` to generate just the layers you want. It doesn't update databases or implement your product's authorization and business rules.

[Full command guide](https://github.com/urmiaking/Mkx.Templates/tree/master/tools) · [Report a problem](https://github.com/urmiaking/Mkx.Templates/issues)
