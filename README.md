# Mkx.Templates.Blazor

A .NET 11 Blazor solution template with Persian RTL native Blazor UI, SQL Server, Identity, online-first offline-readable PWA infrastructure and a tested agent-oriented development path. Application source and durable instructions live in `template-content/`.

## Validate the application and package

```powershell
./scripts/verify-template.ps1
```

Use .NET SDK 11.0.100 or a later .NET 11 feature band and Node.js 22+. The script builds/tests the source, packs the template, inspects package exclusions, installs into an isolated template hive, then generates and builds/tests `Acme.Starter` with the sample and `Acme.Minimal` without it. It never changes your normal template installation.

## Package and install

```powershell
dotnet pack Mkx.Templates.Blazor.csproj -c Release
dotnet new install bin/Release/Mkx.Templates.Blazor.2.0.32.nupkg
```

For editable local installation, use `dotnet new install ./template-content`.

## Generate

```powershell
dotnet new mkx-blazor -n MyCompany.MyProject -o MyCompany.MyProject
```

The tested `SampleItem` CRUD reference is included by default. For a product without the demonstration feature:

```powershell
dotnet new mkx-blazor -n MyCompany.MyProject -o MyCompany.MyProject --IncludeSample false
```

Both variants retain the test project and shared offline PWA infrastructure, including the full WASM app shell, explicit GET caching, connection status and update progress. Read the generated docs/ai/OFFLINE.md for Agent guidance and product-specific cache policy. Agents setting up a new product must replace the default application icons and branding; see the generated `docs/ai/PROJECT_SETUP.md`.

`-o` explicitly selects the output directory. The generated solution has six numbered folders: Server, Client, Shared, Core, Sdk and Tests (13 projects). It includes its own README, agent guide, package versions, EF tool manifest and optional local SQL compose configuration. Follow the generated README to configure database and first administrator secrets; no fixed administrator credentials ship with the template.

Pushes to `master` run template verification and publish `2.0.<workflow-run-number>` to NuGet after verification succeeds. The packaging project supplies version `2.0.32` for local builds. Pull requests run verification without publishing.

NuGet Trusted Publishing authorizes `urmiaking/Mkx.Templates`, `publish.yml` and the `production` environment for the package owner `mskhodadadi`. The publish job exchanges a GitHub OIDC token for a short-lived NuGet key.

## Optional maintainer tooling

[Mkx.Tools](tools/README.md) is a separate, opt-in SDK tool for verification, feature scaffolding, architecture checks and bounded agent context. It has independent releases and is not part of generated application runtime or the template package.
