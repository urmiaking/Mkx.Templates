param([string]$Configuration = "Release")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$verification = Join-Path ([IO.Path]::GetTempPath()) ("mkx-template-" + [guid]::NewGuid().ToString("N"))
$packageOutput = Join-Path $verification "packages"
$hive = Join-Path $verification "hive"
$generated = Join-Path $verification "Acme.Starter"
$minimal = Join-Path $verification "Acme.Minimal"
function Assert-GeneratedBoundary([string]$Directory) {
    if (-not (Test-Path -LiteralPath (Join-Path $Directory 'dotnet-tools.json'))) { throw 'Generated solution lost its local EF tool manifest.' }
    $contract = Join-Path $Directory 'mkx.project.json'
    if (-not (Test-Path -LiteralPath $contract)) { throw 'Missing optional tool contract.' }
    $data = Get-Content -LiteralPath $contract -Raw | ConvertFrom-Json
    if ($data.template -cne 'Mkx.Templates.Blazor' -or $data.schemaVersion -ne 1) { throw 'Template provenance was rewritten during generation.' }
    if (-not ($data.features | Where-Object Name -ceq 'AdaptiveUiPatterns')) { throw 'Generated pattern chooser is missing from the optional context map.' }
    foreach ($forbidden in @('ROADMAP.md','NUGET.md','tools','benchmarks','.github','scripts/verify-tools.ps1')) {
        if (Test-Path -LiteralPath (Join-Path $Directory $forbidden)) { throw "Maintainer-only artifact leaked into generated application: $forbidden" }
    }
}

Push-Location $root
try {
    & ./template-content/scripts/verify.ps1 -Configuration $Configuration
    dotnet pack Mkx.Templates.Blazor.csproj -c $Configuration -o $packageOutput
    if ($LASTEXITCODE -ne 0) { throw "Packing failed." }
    $package = Get-ChildItem -LiteralPath $packageOutput -Filter *.nupkg | Select-Object -First 1
    & ./scripts/verify-package-readme.ps1 -Package $package.FullName -PackageId 'Mkx.Templates.Blazor' -ReadmeSource './NUGET.md' -EntryPoint 'dotnet new install Mkx.Templates.Blazor'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $entries = @($zip.Entries | ForEach-Object FullName)
        $forbidden = $entries | Where-Object { $_ -match '/(bin|obj|TestResults|node_modules|artifacts|\.vs|\.git)/|/(appsettings\.Local\.json|\.env)$|\.(user|pfx|log)$|/\.env\.(?!example$)' -or $_ -match '^content/(ROADMAP\.md|NUGET\.md|tools/|benchmarks/|\.github/|scripts/verify-tools\.ps1)' }
        if ($forbidden) { throw "Unexpected package entries: $($forbidden -join ', ')" }
        foreach ($required in @('content/AGENTS.md','content/mkx.project.json','content/docs/ai/AUDIT_TRAIL.md','content/docs/ai/OFFLINE.md','content/docs/ai/UI_PATTERNS.md','content/Tests/browser/adaptive-ui.test.mjs','content/Tests/browser/offline-store.test.mjs','content/src/Server/Mkx.Templates.Server/wwwroot/js/offline-config.js','content/src/Server/Mkx.Templates.Server/wwwroot/js/offline-store.js','content/src/Server/Mkx.Templates.Server/wwwroot/js/offline-client.js','content/README.md','content/dotnet-tools.json','content/Directory.Packages.props','content/.env.example','content/scripts/verify.ps1','content/src/Server/Mkx.Templates.Server/wwwroot/fonts/IRANSANS/IRANSANS-font-face.css','content/src/Server/Mkx.Templates.Server/wwwroot/fonts/IRANSANS/woff2/IRANSansWeb(FaNum)_Medium.woff2','content/src/Server/Mkx.Templates.Server/wwwroot/fonts/Google/google-fonts.css')) {
            if ($required -notin $entries) { throw "Package is missing $required" }
        }
        foreach ($settings in $zip.Entries | Where-Object { $_.FullName -match '/appsettings(?:\.[^/]+)?\.json$' }) {
            $reader = [IO.StreamReader]::new($settings.Open())
            try { $json = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $config = ($json -replace '/\*.*?\*/', '') | ConvertFrom-Json
            if ($config.BootstrapAdmin.Enabled -eq $true -or -not [string]::IsNullOrWhiteSpace($config.BootstrapAdmin.Password)) {
                throw "Template package must not contain active bootstrap credentials: $($settings.FullName)"
            }
        }
    } finally { $zip.Dispose() }
    dotnet new install $package.FullName --debug:custom-hive $hive
    if ($LASTEXITCODE -ne 0) { throw "Isolated installation failed." }
    dotnet new mkx-blazor -n Acme.Starter -o $generated --debug:custom-hive $hive --no-update-check
    if ($LASTEXITCODE -ne 0) { throw "Instantiation failed." }
    Assert-GeneratedBoundary $generated
    if (-not (Test-Path -LiteralPath (Join-Path $generated '.env.example'))) { throw "Generated configuration example is missing." }
    foreach ($font in @('IRANSANS/IRANSANS-font-face.css','IRANSANS/woff2/IRANSansWeb(FaNum)_Medium.woff2','Google/google-fonts.css')) {
        if (-not (Test-Path -LiteralPath (Join-Path $generated "src/Server/Acme.Starter.Server/wwwroot/fonts/$font"))) { throw "Generated font is missing: $font" }
    }
    $generatedSettings = Get-Content -LiteralPath (Join-Path $generated 'src/Server/Acme.Starter.Server/appsettings.json') -Raw | ConvertFrom-Json
    $generatedConnection = $generatedSettings.ConnectionStrings.'Acme.Starter'
    if ($generatedConnection -notmatch 'Database=Acme\.Starter;' -or $generatedSettings.ConnectionStrings.PSObject.Properties.Name -contains 'Mkx.Templates' -or $generatedSettings.ConnectionStrings.PSObject.Properties.Name -contains 'Default') {
        throw "Connection key/database did not use the generated project name."
    }
    [xml]$sourceProject = Get-Content -LiteralPath 'template-content/src/Server/Mkx.Templates.Server/Mkx.Templates.Server.csproj' -Raw
    [xml]$generatedProject = Get-Content -LiteralPath (Join-Path $generated 'src/Server/Acme.Starter.Server/Acme.Starter.Server.csproj') -Raw
    if ($sourceProject.Project.PropertyGroup.UserSecretsId -eq $generatedProject.Project.PropertyGroup.UserSecretsId) { throw "Generated project shares the template UserSecretsId." }
    Push-Location $generated
    try { & ./scripts/verify.ps1 -Configuration $Configuration } finally { Pop-Location }
    if (-not (Test-Path -LiteralPath (Join-Path $generated 'src/Core/Acme.Starter.Domain/SampleItemAggregate/SampleItem.cs'))) { throw "Default generation lost the SampleItem reference." }
    dotnet new mkx-blazor -n Acme.Minimal -o $minimal --IncludeSample false --debug:custom-hive $hive --no-update-check
    if ($LASTEXITCODE -ne 0) { throw "Instantiation without sample failed." }
    Assert-GeneratedBoundary $minimal
    $minimalSources = Get-ChildItem -LiteralPath (Join-Path $minimal 'src') -Recurse -File | Where-Object { $_.Extension -in '.cs', '.razor' }
    foreach ($file in $minimalSources) {
        $source = Get-Content -LiteralPath $file.FullName -Raw
        # Ignore compile-time excluded sample blocks in EF snapshots and migrations.
        $source = [regex]::Replace($source, '(?ms)^[ \t]*#if[ \t]*\([ \t]*IncludeSample[ \t]*\)[ \t]*\r?\n.*?^[ \t]*#endif[ \t]*(?:\r?\n|$)', '')
        if ($source -match 'SampleItem|TestAggregate|(?:name|table): "Tests"') { throw "Sample reference leaked into minimal source: $($file.FullName)" }
    }
    Push-Location $minimal
    try { & ./scripts/verify.ps1 -Configuration $Configuration } finally { Pop-Location }
    Write-Host "Template verified. Package and generated solution: $verification"
} finally { Pop-Location }
