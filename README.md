# Mkx.Templates.Blazor

Source repository for the [Mkx.Templates.Blazor NuGet template](https://www.nuget.org/packages/Mkx.Templates.Blazor). It generates a .NET 10 Blazor solution with a native Persian RTL interface, SQL Server, ASP.NET Core Identity and policy-based authorization, optional SampleItem CRUD, and an online-first PWA. The template and the developer tool are separate packages.

**Using the template?** Start with the [installation and first-run guide](NUGET.md). After generation, follow the new solution's [README](template-content/README.md) for SQL, its first administrator, and deployment settings.

## Repository map

| Path | Purpose |
|---|---|
| [template-content/](template-content/) | Source of the generated solution, including its own README, [agent guide](template-content/AGENTS.md), and app docs |
| [Mkx.Templates.Blazor.csproj](Mkx.Templates.Blazor.csproj) | Packages the template and the separate [NuGet README](NUGET.md) |
| [scripts/verify-template.ps1](scripts/verify-template.ps1) | Release verification for the source, package, and both generated variants |
| [tools/](tools/README.md) | Optional, independently versioned Mkx CLI for context, verification, guard checks, and scaffolding |

From the generated solution perspective, Server hosts APIs and account pages; Client hosts interactive WebAssembly pages; Shared holds contracts and routes; Core and Sdk hold domain/infrastructure layers; Tests holds integration and browser-behavior checks. See the [architecture guide](template-content/docs/ai/ARCHITECTURE.md) before changing those boundaries. Product branding and sample removal are covered in [project setup](template-content/docs/ai/PROJECT_SETUP.md).

## Develop and verify

Use the latest .NET 10 SDK (minimum **10.0.400**), PowerShell 7, and Node.js **22+** for the complete verification gate. The .NET integration tests use in-memory SQLite.

For a single application change, work from `template-content/` so its `global.json` selects the correct test runner. Use the narrow checks described in [verification guidance](template-content/docs/ai/VERIFICATION.md). For a template release or packaging change, run this from the repository root:

```powershell
./scripts/verify-template.ps1
```

It builds and tests the source, packs and inspects the .nupkg, then installs it into an isolated template hive and builds/tests both a default project and one with `--IncludeSample false`. Use that gate instead of repeating its pack/build/test steps.

For a **pack-only** investigation without changing your normal template registration:

```powershell
$work = Join-Path ([IO.Path]::GetTempPath()) ("mkx-local-" + [guid]::NewGuid().ToString("N"))
dotnet pack Mkx.Templates.Blazor.csproj -c Release -o $work
$package = Get-ChildItem -LiteralPath $work -Filter 'Mkx.Templates.Blazor.*.nupkg' | Select-Object -First 1
$hive = Join-Path $work 'hive'
dotnet new install $package.FullName --debug:custom-hive $hive
dotnet new mkx-blazor -n Acme.Starter -o (Join-Path $work 'Acme.Starter') --debug:custom-hive $hive --no-update-check
```

The project file holds the fallback version for local packages. CI supplies the actual release number; don't copy a local .nupkg filename into consumer instructions.

## Releases

- Pull requests run [template verification](.github/workflows/verify.yml). Relevant changes also run [developer-tool verification](.github/workflows/verify-tools.yml), which tests the packaged CLI, not just its source.
- Pushing an explicit `release-*` tag on a commit already contained in `master` triggers [template publishing](.github/workflows/publish.yml). Merging or pushing to `master` alone no longer publishes or allocates a package version. It verifies the release commit and tests first, then publishes `2.0.<workflow-run-number>` to NuGet using Trusted Publishing in the `production` environment. The published version is visible on the [template package page](https://www.nuget.org/packages/Mkx.Templates.Blazor).
- **Mkx.Tools** is opt-in and never ships inside a generated application. Its [independent release workflow](.github/workflows/publish-tools.yml) runs on matching `mkx-tools-v<version>` tags; merging to `master` alone does not publish the CLI. See the [tool maintainer guide](tools/README.md).

To intentionally release the template after reviewing and merging the desired changes, from a clean checkout of an up-to-date `master` run:

```powershell
git pull --ff-only
$tag = 'release-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
git tag $tag
git push origin $tag
```

Use your actual remote name if it differs from `origin`. Publish only one intended tag at a time; the version remains `2.0.<workflow-run-number>` (so existing package versions are preserved). A failed release can be rerun through Actions using the same tag and run number. Do not move or reuse a release tag for a different commit.
