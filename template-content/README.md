# Mkx.Templates

A .NET 10 Blazor application starter with Persian RTL UI, SQL Server, ASP.NET Core Identity, permission policies and an optional CRUD reference. Start work on a feature at [AGENTS.md](AGENTS.md). This README covers running and configuring **this generated application**.

## Run locally

Use the latest .NET 10 SDK (minimum **10.0.400**) and a SQL Server database to run the app. The PowerShell examples use PowerShell 7. The browser-behavior tests require Node.js 22+, and the .NET integration tests use isolated SQLite.

### 1. Connect to SQL Server

The app reads `ConnectionStrings:Mkx.Templates`. Generation substitutes the project name in both the connection key and database name, and gives the server its own `UserSecretsId`.

- **Local Windows SQL Server:** The connection in `src/Server/Mkx.Templates.Server/appsettings.json` already targets the local default instance with integrated authentication. Use it unchanged if that is your setup.
- **Local Docker SQL Server:** Copy `.env.example` to `.env`, set your own strong `MSSQL_SA_PASSWORD`, and start the development-only SQL Server container:

  ```powershell
  Copy-Item .env.example .env
  # Edit .env before running the next command.
  docker compose up -d --wait
  ```

  Set the local connection for the server project, replacing `YOUR_SQL_PASSWORD` with the password you configured:

  ```powershell
  $server = 'src/Server/Mkx.Templates.Server'
  dotnet user-secrets set 'ConnectionStrings:Mkx.Templates' 'Server=127.0.0.1,14333;Database=Mkx.Templates;User ID=sa;Password=YOUR_SQL_PASSWORD;TrustServerCertificate=True' --project $server
  ```

- **Another instance:** Supply its own server, database and authentication in that same connection key. Do not commit passwords or `.env`. The example's `sa` login and trust settings are for loopback development only.

### 2. Start the host

From the solution root:

```powershell
dotnet dev-certs https --trust
dotnet run --project src/Server/Mkx.Templates.Server --launch-profile Server
```

Open the HTTPS URL printed by the host. The `Server` profile uses Development, loads user-secrets, applies pending migrations and seeds the built-in roles and policies. Without this profile or an environment override, a published app defaults to Production and does not automatically load user-secrets, migrate, or seed.

The .NET 10 template includes a fresh EF Core baseline with the Identity passkey table. Use an empty database when starting from this baseline. For an existing application with data and an older migration history, follow the [database guide](docs/ai/DATABASE.md) before deploying.

### First administrator

Local login is available, but local registration is off by default and there are **no seeded credentials**. Set up your account with a unique username and a strong passphrase. If the host is already running, stop it before these steps:

```powershell
$server = 'src/Server/Mkx.Templates.Server'
$adminPassword = Read-Host 'Choose a local administrator passphrase (8+ characters)' -MaskInput
dotnet user-secrets set 'BootstrapAdmin:Enabled' 'true' --project $server
dotnet user-secrets set 'BootstrapAdmin:Username' 'your-admin-name' --project $server
dotnet user-secrets set 'BootstrapAdmin:Password' $adminPassword --project $server
$adminPassword = $null
dotnet run --project $server --launch-profile Server
```

Bootstrap creates an administrator only if that username does not already exist. Identity validates the credentials; an invalid passphrase stops the bootstrap with an error. Once you have verified you can sign in, turn off bootstrap and remove the saved bootstrap password. This doesn't delete the account:

```powershell
dotnet user-secrets set 'BootstrapAdmin:Enabled' 'false' --project $server
dotnet user-secrets remove 'BootstrapAdmin:Password' --project $server
```

## Make it yours

- [Open the application-page recipes](docs/ai/UI_PATTERNS.md), or use the simplest native HTML and Blazor. The `/dev/components/patterns` operations workspace (Debug + Development only) shows complete workflows without adding runtime dependencies.
- Follow [product setup](docs/ai/PROJECT_SETUP.md) to replace the title, brand mark, favicon and PWA icons.
- If the `SampleItem` reference was included at generation, sign in and open `/sample-items` to see a complete domain, persistence, API, UI and test example. The [development guide](docs/ai/DEVELOPMENT_GUIDE.md) maps the layers. A solution generated without the sample keeps the shared infrastructure and general regression tests.
- Run `dotnet tool restore` in the solution root to restore the local tools in `dotnet-tools.json` before using the pinned `dotnet ef` commands in the [tools guide](docs/ai/TOOLS.md).
- The UI ships with local Vazirmatn and IRANSans fallback, light/dark palettes, responsive navigation and reduced-motion support. Vazirmatn's SIL OFL license is at `src/Server/Mkx.Templates.Server/wwwroot/fonts/vazir/OFL.txt`.

## Verify changes

For a complete Release check, run `pwsh -File ./scripts/verify.ps1` from the solution root. It builds once, checks actual .NET test execution, and runs the dependency-free Node suites. For an isolated edit, choose the focused checks in [VERIFICATION.md](docs/ai/VERIFICATION.md). The solution's `global.json` selects Microsoft.Testing.Platform; VSTest options such as `--logger` are not applicable.

## Prepare for deployment

Set the SQL connection via deployment configuration or `ConnectionStrings__Mkx.Templates`, configure TLS and trusted reverse proxies, and apply a reviewed migration script or bundle before starting the app. Production doesn't migrate or seed at startup by default. `/health/live` checks the host; `/health/ready` checks SQL connectivity and pending migrations.

The PWA's offline mode caches only approved reads; writes stay online. Development registration is opt-in via `Features:PwaInDevelopment`. Safe updates wait for dirty editors, then apply and reload once. See [OFFLINE.md](docs/ai/OFFLINE.md) for the app-shell and cache policy.

SQL logging is on by default. An administrator can browse persisted events at `/logs`; use `Logging:UseSqlStore=false` to disable that store. See [OPERATIONS.md](docs/ai/OPERATIONS.md) for startup settings, SMS, logging, and other optional integrations.
