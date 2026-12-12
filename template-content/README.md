# Mkx.Templates

.NET 11 Blazor template with a Persian RTL interface, native Blazor components, SQL Server, Identity, policies and a tested CRUD reference. Start agent work at [AGENTS.md](AGENTS.md). The solution contains 12 application/SDK projects and one executable test project.

## Prerequisites

Install .NET SDK 11.0.100 or a later .NET 11 feature band, as selected by `global.json`. Node.js 22+ runs the dependency-free PWA tests. SQL Server is required to run the application; integration tests use isolated in-memory SQLite and need no external database. Optional local SQL setup requires Docker with Linux containers.

## Local start

From this generated directory:

```powershell
dotnet tool restore
dotnet restore Mkx.Templates.slnx
dotnet dev-certs https --trust
```

Windows with a local SQL Server instance can use the password-free integrated-security connection in `src/Server/Mkx.Templates.Server/appsettings.json`; no user-secret is required for that setup. The connection key and database name are `Mkx.Templates`. When creating a project with `-n Acme.Starter`, both become `Acme.Starter`, and a new UserSecretsId is generated. For other installations, edit that connection or optionally override `ConnectionStrings:Mkx.Templates` with user-secrets in Development:

```powershell
$server = 'src/Server/Mkx.Templates.Server'
dotnet user-secrets set 'ConnectionStrings:Mkx.Templates' 'Server=127.0.0.1,14333;Database=Mkx.Templates;User ID=sa;Password=YOUR_SQL_PASSWORD;TrustServerCertificate=true' --project $server
```

The SQL password must be your own. For the optional container, copy `.env.example` to `.env`, fill its password, then run `docker compose up -d --wait`. The port binds to localhost. SQL Developer is for development; choose appropriate licensing and credentials for deployment. Keep `.env` out of source control.

For ordinary local execution, use the Development launch profile:

```powershell
dotnet run --project src/Server/Mkx.Templates.Server --launch-profile Server
```

Running without a launch profile or running the published DLL defaults to Production, which does not automatically apply migrations or load user-secrets. The base local connection still works when SQL Server is available.

There is no preconfigured administrator or fixed password. To bootstrap your first administrator:

```powershell
$server = 'src/Server/Mkx.Templates.Server'
$adminPassword = Read-Host 'Choose an administrator passphrase (at least 8 characters)' -MaskInput
dotnet user-secrets set 'BootstrapAdmin:Enabled' 'true' --project $server
dotnet user-secrets set 'BootstrapAdmin:Username' 'your-admin-name' --project $server
dotnet user-secrets set 'BootstrapAdmin:Password' $adminPassword --project $server
$adminPassword = $null
dotnet run --project $server
```

Use the HTTPS URL printed by the launch profile. Development applies pending migrations and seeds built-in role policies. Bootstrap is opt-in and creates an account only when the configured username does not exist. After the first start, set `BootstrapAdmin:Enabled=false` and remove `BootstrapAdmin:Password` from secrets. Identity validates the password; invalid credentials stop seeding with a clear startup error.

## Verify and extend

```powershell
./scripts/verify.ps1
```

This builds Release, executes .NET tests, fails when no tests run, and runs Node tests for PWA, Web Push, OTP, appearance, startup and CAPTCHA. From the generated root, `dotnet build Mkx.Templates.slnx` and `dotnet test --solution Mkx.Templates.slnx` are the quick checks. `global.json` selects Microsoft.Testing.Platform for xUnit package 4.x; VSTest runner options such as `--logger` do not apply. The reference starts at `src/Client/Mkx.Templates.Client/Pages/SampleItems.razor` and is mapped in [DEVELOPMENT_GUIDE.md](docs/ai/DEVELOPMENT_GUIDE.md).

## Production configuration

Override the local SQL connection for the deployment host, using `ConnectionStrings:Mkx.Templates` in your deployment configuration or the environment variable `ConnectionStrings__Mkx.Templates`. User-secrets are loaded automatically only in Development. Configure TLS and trusted reverse proxies. Production defaults disable automatic migrations and seeding; SQL logging/UI is enabled by default. Apply a reviewed migration script/bundle with deployment credentials before starting the application. `/health/live` checks the host; `/health/ready` checks database connectivity and pending migrations. Use [OPERATIONS.md](docs/ai/OPERATIONS.md) for deployment, SMS, feature flags and optional integrations.

PWA registration is controlled by `Features:Pwa`. ReadOnly mode (default) precaches the normal Blazor WASM workspace and automatically retains explicitly approved GET data in encrypted session-bound IndexedDB. The avatar shows connectivity; all writes remain online-only. Development registration is opt-in via Features:PwaInDevelopment. See [OFFLINE.md](docs/ai/OFFLINE.md) for configuration, feature policies and acceptance. An updated worker activates automatically when the current page is safe to reload. Dirty editors defer the update and reload until changes are resolved. The UI defaults to opaque surfaces on phones and automatically respects the operating system reduced-motion preference.

The workspace uses local Vazirmatn with IRANSans as fallback. Its light theme follows the navy/teal reference; dark mode uses charcoal surfaces and saturated jade accents. The fixed desktop sidebar, mobile central action, full-height notification panel and centered authentication card share the same tokens. `UiOtpField` provides the reference’s six-cell presentation for recovery, phone verification and authenticator setup. Vazirmatn’s SIL OFL license is bundled under `wwwroot/fonts/vazir/OFL.txt`.

Open **لاگ‌های سامانه** in the administrator workspace (`/logs`) to browse SQL-backed Serilog events as they are persisted, filter by time and severity, and copy event details as JSON. SQL logging is enabled by default (`Logging:UseSqlStore=true`). Setting the flag to false disables the SQL log store.

## Product setup

The optional CRUD reference is named `SampleItem` and appears at `/sample-items`. The template includes it by default; `--IncludeSample false` omits it during project generation while preserving the test project and shared infrastructure. Follow [PROJECT_SETUP.md](docs/ai/PROJECT_SETUP.md) to replace the default favicon, PWA icons and visible branding when starting a product.
