# Commands

Select appropriate checks using [VERIFICATION.md](VERIFICATION.md); the full commands below are not required for every daily change. For an ordinary task start with an incremental Debug build (or its test project), then use the existing test runner selectors and --no-build only against current matching artifacts.

Prefer the known path or a narrow `rg` query first. The independent Mkx .NET tool is optional; do not install it for ordinary tasks just to satisfy a ritual. If already pinned:

- `mkx context --feature NAME --json` is a small list of locations when the path is unclear. Open only relevant source. `--changed` summarizes the diff instead of indexing source. Use `--details` only when the extra roles, guides or verification mappings would help.
- `mkx verify --smart` is a mapped daily check. Use `--plan` when a decision needs review, not as a required call before every run. Use `--full` directly when required.
- `mkx guard` helps when changing layer dependencies, API routes, policies or DI. It is not a business authorization verifier. `mkx doctor` diagnoses setup, not each edit.

`mkx.project.json` contains optional bounded role, feature and test mapping data, not executable commands. The generated app never installs the tool or requires an index.

Run from the generated root unless stated otherwise. Prefer rg/rg --files for discovery. Paths in commands point at executable reference files; inspect them before introducing equivalents.

```powershell
dotnet tool restore
dotnet restore Mkx.Templates.slnx
dotnet build Mkx.Templates.slnx
dotnet test --solution Mkx.Templates.slnx
./scripts/verify.ps1
```

Run tests from this root so `global.json` selects Microsoft.Testing.Platform (MTP). xUnit package 4.x uses MTP v2, whose VSTest compatibility target is unsupported on SDK 11. Use `--solution`/`--project` to select inputs; the verification script uses xUnit's built-in `--report-xunit-trx` reporter instead of VSTest's `--logger`. Keep its TRX count check so a successful command with zero executed tests cannot pass verification.

Run the configured local host with `dotnet run --project src/Server/Mkx.Templates.Server`. See the generated README for database and administrator secrets. Do not infer an endpoint from source code when the launch profile prints it.

EF uses the checked-in local dotnet-ef manifest:

```powershell
dotnet ef migrations add MeaningfulName --project src/Core/Mkx.Templates.Infrastructure --startup-project src/Server/Mkx.Templates.Server
dotnet ef migrations has-pending-model-changes --project src/Core/Mkx.Templates.Infrastructure --startup-project src/Server/Mkx.Templates.Server
dotnet ef migrations script --idempotent --project src/Core/Mkx.Templates.Infrastructure --startup-project src/Server/Mkx.Templates.Server --output artifacts/migrations.sql
```

The design-time host needs ConnectionStrings:Mkx.Templates configured even though adding a migration does not apply it. Review migration Up/Down before applying a database update. Production startup flags are false by default; use reviewed scripts/bundles and deployment credentials.

Docker is optional. From the generated root:

```powershell
docker compose up -d --wait
docker build -t mkx.templates:local -f src/Server/Mkx.Templates.Server/Dockerfile .
```

Compose requires your own `.env` SQL password. The Dockerfile build context is the generated root, which contains central package files and nuget.config. Run Docker only when needed for the authorized task; do not publish an image unless requested.

When output is locked, identify only the server process you own before stopping it. Do not edit source to work around a running host's DLL lock. Report executed checks and exact blockers truthfully.
