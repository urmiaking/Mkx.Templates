# Mkx.Templates.Blazor

Start a .NET 11 Blazor application with a **Persian right-to-left UI**, ASP.NET Core Identity, SQL Server, and installable PWA infrastructure. The template creates a complete solution you own and can edit. It is a `dotnet new` template, not a library to add to an existing project.

## 1. Install and create a project

Install [.NET SDK 11.0.100 or a later .NET 11 feature band](https://dotnet.microsoft.com/download/dotnet/11.0), then run:

```bash
dotnet new install Mkx.Templates.Blazor
dotnet new mkx-blazor -n Acme.Starter -o Acme.Starter
cd Acme.Starter
```

The default includes a worked **SampleItem CRUD** feature with storage, API, UI and tests. To start without those sample files, add `--IncludeSample false` to the creation command; the rest of the starter and the test suite remain.

## 2. Configure SQL Server and run

The app uses the connection key `ConnectionStrings:Acme.Starter` for the project above. The default connection uses the local Windows SQL Server instance with integrated authentication. If you use a different instance, set the connection for the generated server project. For example, with the optional local SQL container:

```powershell
Copy-Item .env.example .env
# Edit .env and set your own strong MSSQL_SA_PASSWORD before starting SQL Server.
docker compose up -d --wait

$server = 'src/Server/Acme.Starter.Server'
dotnet user-secrets set 'ConnectionStrings:Acme.Starter' 'Server=127.0.0.1,14333;Database=Acme.Starter;User ID=sa;Password=YOUR_SQL_PASSWORD;TrustServerCertificate=True' --project $server
```

Replace `YOUR_SQL_PASSWORD` with the password from your local `.env`. The container is optional, listens on localhost, and is for development. Never commit the `.env` file or put real passwords in appsettings. Use the connection configuration for **your** database; the localhost and trust settings above are not production defaults.

Start the host from the generated solution directory:

```bash
dotnet dev-certs https --trust
dotnet run --project src/Server/Acme.Starter.Server --launch-profile Server
```

Open the HTTPS URL printed by the host rather than assuming a port. The `Server` profile runs in Development, where the app applies migrations and seeds built-in policies. There is **no built-in administrator or default password**. To sign in as the first administrator, follow the [bootstrap steps](https://github.com/urmiaking/Mkx.Templates/blob/master/template-content/README.md#first-administrator) in the generated README. Production database setup and secret handling are separate.

## 3. Build on the starter

- Replace the default app name, favicon, and PWA icons using the [product setup guide](https://github.com/urmiaking/Mkx.Templates/blob/master/template-content/docs/ai/PROJECT_SETUP.md).
- If included, sign in and open `/sample-items` to see the end-to-end CRUD reference. The [feature development guide](https://github.com/urmiaking/Mkx.Templates/blob/master/template-content/docs/ai/DEVELOPMENT_GUIDE.md) points to the related domain, API, client, and tests.
- Run `pwsh -File ./scripts/verify.ps1` from your generated directory for the complete Release check. This needs PowerShell 7 and Node.js 22+; the integration tests don't require an external SQL Server.
- The PWA supports explicitly approved offline reads; writes remain online-only. Follow the [PWA guide](https://github.com/urmiaking/Mkx.Templates/blob/master/template-content/docs/ai/OFFLINE.md) before enabling product-specific offline data.

`dotnet new update` updates installed templates for **future** projects. It does not modify projects you already generated. You don't need the optional Mkx CLI to build or run this template.

[Source and contributor guide](https://github.com/urmiaking/Mkx.Templates) · [Report a problem](https://github.com/urmiaking/Mkx.Templates/issues)
