param([switch]$ScaffoldSmoke)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("mkx-cli-" + [guid]::NewGuid().ToString("N"))
$feed = Join-Path $work "feed"
$local = Join-Path $work "local"
$hive = Join-Path $work "hive"
$toolBin = Join-Path $work "bin"
$nuget = Join-Path $work "NuGet.Config"
New-Item -ItemType Directory -Path $feed,$local -Force | Out-Null

function Invoke-Dotnet([string[]]$CommandArgs) {
    & dotnet @CommandArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($CommandArgs[0]) failed (exit $LASTEXITCODE)." }
}

function Write-MkxVerificationFailure([string]$Response) {
    try { $verification = $Response | ConvertFrom-Json -ErrorAction Stop } catch { return }
    $directory = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) 'mkx-verify')) + [IO.Path]::DirectorySeparatorChar
    $comparison = if ($env:OS -eq 'Windows_NT') { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    foreach ($result in @($verification.results | Where-Object { $_.exitCode -ne 0 -and $_.log })) {
        try { $log = [IO.Path]::GetFullPath($result.log) } catch { continue }
        if (-not $log.StartsWith($directory, $comparison)) { continue }
        foreach ($file in @($log, "$log.stderr")) {
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
            Write-Host "Tail of $([IO.Path]::GetFileName($file)) for $($result.kind):"
            Get-Content -LiteralPath $file -Tail 60 | ForEach-Object {
                Write-Host ('[mkx] ' + $_.Substring(0, [Math]::Min($_.Length, 1200)))
            }
        }
    }
}

function Invoke-Mkx([string[]]$CommandArgs, [int]$ExpectedExit = 0) {
    $out = & $script:tool @CommandArgs
    $actualExit = $LASTEXITCODE
    $response = $out -join [Environment]::NewLine
    if ($actualExit -ne $ExpectedExit) {
        if ($CommandArgs[0] -eq 'verify') { Write-MkxVerificationFailure $response }
        throw "mkx $($CommandArgs[0]) expected exit $ExpectedExit, got $actualExit. $response"
    }
    return $response
}

function Assert-True([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
}

Push-Location $root
try {
    $toolBuild = Join-Path $work "tool-build"
    Invoke-Dotnet @("run","--project","tools/Mkx.Tools.Tests","-c","Release","--artifacts-path",$toolBuild)
    Invoke-Dotnet @("pack","tools/Mkx.Tools/Mkx.Tools.csproj","-c","Release","--artifacts-path",$toolBuild,"-o",$feed)
    [xml]$project = Get-Content -Raw -LiteralPath "tools/Mkx.Tools/Mkx.Tools.csproj"
    $version = [string]$project.Project.PropertyGroup.Version
    $package = Join-Path $feed "Mkx.Tools.$version.nupkg"
    Assert-True (Test-Path -LiteralPath $package) "Tool package not found."
    & ./scripts/verify-package-readme.ps1 -Package $package -PackageId 'Mkx.Tools' -ReadmeSource './tools/NUGET.md' -EntryPoint 'dotnet tool install Mkx.Tools --local'
    [IO.File]::WriteAllText($nuget, '<?xml version="1.0"?><configuration><packageSources><clear/><add key="fixture" value="' + [Security.SecurityElement]::Escape($feed) + '"/></packageSources></configuration>')
    Invoke-Dotnet @("tool","install","Mkx.Tools","--version",$version,"--tool-path",$toolBin,"--configfile",$nuget)
    $script:tool = Join-Path $toolBin $(if ($env:OS -eq 'Windows_NT') { 'mkx.exe' } else { 'mkx' })
    Assert-True ((Invoke-Mkx @("--version")).Trim() -eq $version) "Unexpected tool-path package version."

    Copy-Item -LiteralPath 'global.json' -Destination $local
    Push-Location $local
    $previousPackages = $env:NUGET_PACKAGES
    $previousCliHome = $env:DOTNET_CLI_HOME
    try {
        # Install the fixture even when another build of the same tool version is cached.
        $env:NUGET_PACKAGES = Join-Path $work 'local-packages'
        $env:DOTNET_CLI_HOME = Join-Path $work 'local-cli'
        Invoke-Dotnet @("new","tool-manifest")
        Invoke-Dotnet @("tool","install","Mkx.Tools","--local","--version",$version,"--configfile",$nuget)
        Invoke-Dotnet @("tool","restore","--configfile",$nuget)
        $pinned = & dotnet tool run mkx -- --version
        Assert-True ($LASTEXITCODE -eq 0 -and ($pinned -join "").Trim() -eq $version) "Pinned local tool did not run."
    } finally {
        $env:NUGET_PACKAGES = $previousPackages
        $env:DOTNET_CLI_HOME = $previousCliHome
        Pop-Location
    }

    $doctor = (Invoke-Mkx @("doctor","--root",$root,"--json")) | ConvertFrom-Json
    Assert-True ($doctor.status -eq 'ready' -and $doctor.contract -eq 'configured') "Packaged doctor couldn't read source contract."
    $review = (Invoke-Mkx @("verify","--root",$root,"--plan","--file","docs/ai/TOOLS.md","--json")) | ConvertFrom-Json
    Assert-True ($review.scope -eq 'review' -and $review.steps.Count -eq 0) "Docs unexpectedly trigger build."
    $js = (Invoke-Mkx @("verify","--root",$root,"--smart","--file","src/Server/Mkx.Templates.Server/wwwroot/js/developer-signature.js","--json")) | ConvertFrom-Json
    Assert-True ($js.status -eq 'passed' -and $js.results.Count -eq 1 -and $js.results[0].tests -gt 0) "Targeted Node smoke failed."
    $badProvider = Join-Path $work 'malformed-provider.json'
    [IO.File]::WriteAllText($badProvider,'{ invalid provider fixture')
    $locator = Invoke-Mkx @("context","--root",$root,"--feature","SampleItems","--provider-index",$badProvider,"--max-bytes","2400","--json")
    $loc = $locator | ConvertFrom-Json
    Assert-True ($loc.locations.Count -gt 0 -and $loc.notices -match 'direct local' -and [Text.Encoding]::UTF8.GetByteCount($locator) -le 2400) "Invalid provider did not fall back to a bounded local context."

    if ($ScaffoldSmoke) {
        Invoke-Dotnet @("pack","Mkx.Templates.Blazor.csproj","-c","Release","-o",$feed)
        $template = Get-ChildItem -LiteralPath $feed -Filter 'Mkx.Templates.Blazor.*.nupkg' | Select-Object -First 1
        Assert-True ($null -ne $template) "Template pack failed."
        Invoke-Dotnet @("new","install",$template.FullName,"--debug:custom-hive",$hive)
        $blueprint = Join-Path $work "blueprint"
        New-Item -ItemType Directory -Path $blueprint | Out-Null
        [IO.File]::WriteAllText((Join-Path $blueprint 'WarehouseBin.cs.tmpl'), "// Reviewed blueprint fixture" + [Environment]::NewLine + "[[CONTENT]]")
        foreach ($case in @(
            @{ Name="Pilot.Warehouse"; Sample="true"; Spec="warehouse-bin.json"; Entity="WarehouseBin"; UseBlueprint=$true },
            @{ Name="Pilot.Catalog"; Sample="false"; Spec="catalog-rule.json"; Entity="CatalogRule"; UseBlueprint=$false }
        )) {
            $target = Join-Path $work $case.Name
            $spec = Join-Path $root ("tools/samples/" + $case.Spec)
            Invoke-Dotnet @("new","mkx-blazor","-n",$case.Name,"-o",$target,"--IncludeSample",$case.Sample,"--debug:custom-hive",$hive,"--no-update-check")
            foreach ($excluded in @("ROADMAP.md","NUGET.md","tools","benchmarks","scripts/verify-tools.ps1")) {
                Assert-True (-not (Test-Path -LiteralPath (Join-Path $target $excluded))) "Generated project leaked $excluded."
            }
            $invoke = @("scaffold","--root",$target,"--spec",$spec,"--json")
            $preview = (Invoke-Mkx $invoke) | ConvertFrom-Json
            Assert-True ($preview.status -eq 'preview' -and $preview.planId.Length -eq 64 -and ($preview.files | Where-Object Action -eq "create").Count -ge 10) "Invalid scaffold preview."
            $dest = Join-Path $target (($preview.files | Where-Object Kind -eq "domain")[0].Path)
            Assert-True (-not (Test-Path -LiteralPath $dest)) "Preview wrote source."

            if ($case.UseBlueprint) {
                $apiPreview = (Invoke-Mkx ($invoke + @("--only","api"))) | ConvertFrom-Json
                Assert-True ($apiPreview.files.Count -eq 1 -and $apiPreview.files[0].kind -eq "api") "API-only preview expanded into shared registrations."
                # An actual different set of inputs must invalidate the reviewed plan without writing anything.
                $partialArgs = $invoke + @("--only","domain,contracts","--blueprint",$blueprint)
                $stale = Invoke-Mkx ($partialArgs + @("--apply","--expect-plan",$preview.planId)) 1 | ConvertFrom-Json
                Assert-True ($stale.status -eq "plan-changed" -and -not (Test-Path -LiteralPath $dest)) "Stale review wrote source."
                $partial = (Invoke-Mkx ($partialArgs + @("--apply","--expect-plan",$stale.planId))) | ConvertFrom-Json
                Assert-True ($partial.status -eq 'applied' -and (Get-Content -Raw -LiteralPath $dest).StartsWith("// Reviewed blueprint fixture")) "Partial scaffold blueprint failed."
                $invoke += @("--blueprint",$blueprint)
                $preview = (Invoke-Mkx $invoke) | ConvertFrom-Json
            }
            $applied = (Invoke-Mkx ($invoke + @("--apply","--expect-plan",$preview.planId))) | ConvertFrom-Json
            Assert-True ($applied.status -eq "applied") "Scaffold apply failed."
            $repeated = (Invoke-Mkx ($invoke + "--apply")) | ConvertFrom-Json
            Assert-True ($repeated.status -eq "unchanged" -and -not ($repeated.files | Where-Object Action -ne "unchanged")) "Re-run proposed non-idempotent changes."

            $before = [IO.File]::ReadAllText($dest)
            $changed = $before + [Environment]::NewLine + "// intentional developer edit"
            [IO.File]::WriteAllText($dest,$changed)
            $conflict = Invoke-Mkx ($invoke + "--apply") 1 | ConvertFrom-Json
            Assert-True ($conflict.status -eq 'conflict' -and [IO.File]::ReadAllText($dest) -eq $changed) "Apply overwrote customized source."
            [IO.File]::WriteAllText($dest,$before)

            $guard = (Invoke-Mkx @("guard","--root",$target,"--json")) | ConvertFrom-Json
            Assert-True ($guard.totalDiagnostics -eq 0) "Generated feature triggered architecture guard."
            Push-Location $target
            try {
                $connectionKey = "ConnectionStrings__" + $case.Name
                $old = [Environment]::GetEnvironmentVariable($connectionKey)
                try {
                    [Environment]::SetEnvironmentVariable($connectionKey, 'Server=localhost;Database=mkx_design_time_only;Integrated Security=true;TrustServerCertificate=true')
                    # EF design-time metadata requires a restored project before invoking the tool.
                    Invoke-Dotnet @("restore","$($case.Name).slnx")
                    Invoke-Dotnet @("tool","restore")
                    Invoke-Dotnet @("ef","migrations","add","AddPilotFeature","--project",("src/Core/" + $case.Name + ".Infrastructure"),
                        "--startup-project",("src/Server/" + $case.Name + ".Server"))
                } finally { [Environment]::SetEnvironmentVariable($connectionKey, $old) }
                $focusedCount = "covered-in-Warehouse"
                if ($case.UseBlueprint) {
                    # Validate the actual focused command once, in Debug. Then exercise the full Release gate for both variants.
                    $focus = (Invoke-Mkx @("verify","--smart","--file",("Tests/" + $case.Name + ".Tests/" + $case.Entity + "ScaffoldTests.cs"),"--json")) | ConvertFrom-Json
                    $focusedCount = ($focus.results | Where-Object Kind -eq "dotnet-test").Tests
                    Assert-True ($focus.status -eq "passed" -and $focus.plan.scope -eq "focused" -and $focusedCount -gt 0) "Focused generated tests did not execute."
                }
                $full = (Invoke-Mkx @("verify","--full","--warnings-as-errors","--json")) | ConvertFrom-Json
                Assert-True ($full.status -eq "passed" -and ($full.results | Where-Object Kind -eq "dotnet-test").Tests -gt 0) "Full generated verification failed."
                Write-Output ("PILOT_OK " + $case.Name + " fullDotnet=" + ($full.results | Where-Object Kind -eq "dotnet-test").Tests + " fullNode=" + ($full.results | Where-Object Kind -eq "node-test").Tests + " focused=" + $focusedCount)
            } finally { Pop-Location }
        }
    }
    Write-Output "Mkx.Tools $version verified. Isolated artifacts: $work"
} finally { Pop-Location }
