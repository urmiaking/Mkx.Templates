param(
    [ValidateRange(1, 5)][int]$Samples = 1,
    [string]$ToolDll,
    [string]$OutputFile,
    [switch]$AdaptiveOnly,
    [string]$BaselineToolDll
)
$ErrorActionPreference = "Stop"
$env:MSBUILDTERMINALLOGGER = "off"
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root "template-content"
$tool = if ($ToolDll) { [IO.Path]::GetFullPath($ToolDll) } else { Join-Path $root "tools/Mkx.Tools/bin/Release/net11.0/Mkx.Tools.dll" }
if (-not (Test-Path -LiteralPath $tool)) { throw "Build Mkx.Tools in Release first or specify -ToolDll." }


function New-TokenFields {
    # The CLI does not call an LLM. Tool bytes are not model usage, not even an estimate.
    return [pscustomobject]@{ measured=$false; inputTokens=$null; cachedInputTokens=$null; outputTokens=$null; totalTokens=$null }
}

if ($BaselineToolDll -and -not $AdaptiveOnly) { throw '-BaselineToolDll requires -AdaptiveOnly.' }
if ($AdaptiveOnly) {
    $variants = @(@{ Name='after'; Dll=$tool })
    if ($BaselineToolDll) {
        $before = [IO.Path]::GetFullPath($BaselineToolDll)
        if (-not (Test-Path -LiteralPath $before -PathType Leaf)) { throw 'Baseline tool DLL does not exist.' }
        if ($before -eq $tool) { throw 'Baseline and candidate tool DLLs must be distinct builds.' }
        $variants = @(@{ Name='before'; Dll=$before }, @{ Name='after'; Dll=$tool })
    }
    $scratch = Join-Path ([IO.Path]::GetTempPath()) ("mkx-bench-provider-" + [guid]::NewGuid().ToString("N") + ".json")
    [IO.File]::WriteAllText($scratch, '{malformed benchmark fixture')
    $adaptive = @(
        @{ Name='explicit-docs'; Args=@('verify','--plan','--file','docs/ai/VERIFICATION.md','--json'); Scope='review' },
        @{ Name='small-js'; Args=@('verify','--smart','--configuration','Release','--file','src/Server/Mkx.Templates.Server/wwwroot/js/developer-signature.js','--json'); Scope='focused' },
        @{ Name='shared-auth-plan'; Args=@('verify','--plan','--file','src/Shared/Mkx.Templates.Shared/Authorization/AppPolicies.cs','--json'); Scope='full' },
        @{ Name='feature-native'; Args=@('context','--feature','SampleItems','--json') },
        @{ Name='diff-native'; Args=@('context','--changed','--json') },
        @{ Name='domain-scaffold-preview'; Args=@('scaffold','--spec',(Join-Path $root 'tools/samples/catalog-rule.json'),'--only','domain','--json'); Artifact='domain' },
        @{ Name='malformed-provider'; Args=@('context','--feature','SampleItems','--provider-index',$scratch,'--json') }
    )
    $rows = [Collections.Generic.List[object]]::new()
    Push-Location $app
    try {
        for ($i=1; $i -le $Samples; $i++) {
            # Alternate order to reduce a consistent first/second process or file-cache advantage.
            $orderedVariants = if ($i % 2 -eq 1) { $variants } else { $variants[($variants.Length-1)..0] }
            foreach ($case in $adaptive) {
                foreach ($variant in $orderedVariants) {
                    $tick = [Diagnostics.Stopwatch]::StartNew()
                    $toolArgs = $case.Args
                    $out = & dotnet $variant.Dll @toolArgs
                    $code = $LASTEXITCODE
                    $wall = [math]::Round($tick.Elapsed.TotalSeconds,3)
                    $raw = $out -join [Environment]::NewLine
                    $value = $null
                    try { $value = $raw | ConvertFrom-Json } catch { }
                    $scope = if ($value.plan) { $value.plan.scope } else { $value.scope }
                    $locations = @($value.locations | Where-Object { $null -ne $_ })
                    $roles = @($locations | Where-Object Role | Select-Object -ExpandProperty Role -Unique)
                    $expected = if ($case.Scope) { $code -eq 0 -and $scope -eq $case.Scope } else {
                        $code -eq 0 -and $null -ne $value -and ($case.Name -eq 'diff-native' -or ($locations.Count -gt 0 -and
                            'client' -in $roles -and 'domain' -in $roles -and 'application' -in $roles -and 'server' -in $roles -and 'shared' -in $roles))
                    }
                    if ($case.Artifact) {
                        $expected = $code -eq 0 -and $value.status -eq 'preview' -and @($value.files).Count -eq 1 -and $value.files[0].kind -eq $case.Artifact
                    }
                    if ($case.Name -eq 'small-js') { $expected = $expected -and $value.results.Count -eq 1 -and [int]$value.results[0].tests -eq 2 }
                    $rows.Add([pscustomobject]@{
                        sample=$i; scenario=$case.Name; variant=$variant.Name; seconds=$wall; exitCode=$code
                        jsonBytes=[Text.Encoding]::UTF8.GetByteCount($raw); verified=$expected; scope=$scope
                        observedStatus=$value.status; locations=$locations.Count; candidateCount=$value.candidateCount; roles=$roles
                        verificationCommands=@($value.results | Where-Object { $null -ne $_ }).Count; modelUsage=(New-TokenFields)
                    })
                }
            }
        }
    } finally {
        Pop-Location
        Remove-Item -LiteralPath $scratch -Force
    }
    $summary = foreach ($group in ($rows | Group-Object scenario,variant)) {
        $values = @($group.Group.seconds | Sort-Object)
        $mid = [int][Math]::Floor($values.Count / 2)
        $median = if ($values.Count % 2 -eq 0) { ($values[$mid-1] + $values[$mid]) / 2 } else { $values[$mid] }
        [pscustomobject]@{ scenario=$group.Group[0].scenario; variant=$group.Group[0].variant
            medianSeconds=[math]::Round($median,3); minSeconds=$values[0]; maxSeconds=$values[-1]
            jsonBytes=$group.Group[0].jsonBytes; successful=@($group.Group | Where-Object verified).Count; samples=$values.Count }
    }
    $report = [pscustomobject]@{
        schemaVersion=1; experiment='paired-local-cli'; measuredAtUtc=[DateTime]::UtcNow.ToString("O")
        methodology='Same checkout, alternating local process order, repeated fresh CLI processes with warm OS caches. No agent or LLM usage measured. Byte counts exclude shell/tool wrappers.'
        modelUsage=(New-TokenFields); summary=@($summary); trials=$rows.ToArray()
    }
    $json = $report | ConvertTo-Json -Depth 10
    if ($OutputFile) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputFile),$json) }
    $json
    if (@($rows | Where-Object { $_.variant -eq 'after' -and -not $_.verified }).Count -gt 0) { throw 'An adaptive candidate check did not meet the expected evidence.' }
    return
}

$cases = @(
    @{ Name = "documentation"; Path = "docs/ai/VERIFICATION.md" },
    @{ Name = "small-js"; Path = "src/Server/Mkx.Templates.Server/wwwroot/js/developer-signature.js" },
    @{ Name = "mapped-ui"; Path = "src/Client/Mkx.Templates.Client/Components/UI/UiTextField.razor" },
    @{ Name = "mixed-mapped"; Path = "src/Client/Mkx.Templates.Client/Pages/SampleItems.razor" },
    @{ Name = "cross-cutting"; Path = "src/Shared/Mkx.Templates.Shared/Authorization/AppPolicies.cs" }
)
$results = [Collections.Generic.List[object]]::new()
Push-Location $app
try {
    $solution = (Get-ChildItem -LiteralPath $app -Filter '*.slnx' | Select-Object -First 1).Name
    $nodeFiles = @(Get-ChildItem -LiteralPath (Join-Path $app 'Tests/browser') -Filter '*.test.mjs' | Sort-Object Name | Select-Object -ExpandProperty FullName)
    for ($i = 1; $i -le $Samples; $i++) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $trx = Join-Path ([IO.Path]::GetTempPath()) ("mkx-bench-baseline-" + [guid]::NewGuid().ToString("N"))
        & dotnet build $solution -c Release --tl:off --nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Baseline build failed." }
        & dotnet test --solution $solution -c Release --no-build -- --results-directory $trx --report-xunit-trx | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Baseline .NET tests failed." }
        $testOutput = & node --test --test-reporter=tap @nodeFiles
        if ($LASTEXITCODE -ne 0) { throw "Baseline Node tests failed." }
        $baseSeconds = [math]::Round($timer.Elapsed.TotalSeconds, 3)
        $dotnetCount = 0
        foreach ($result in Get-ChildItem -LiteralPath $trx -Filter '*.trx' -Recurse) {
            [xml]$xml = Get-Content -LiteralPath $result.FullName -Raw
            $dotnetCount += [int]$xml.TestRun.ResultSummary.Counters.executed
        }
        $nodeCount = [regex]::Match(($testOutput -join [Environment]::NewLine), '(?m)^#\s+tests\s+(\d+)')
        if ($dotnetCount -eq 0 -or -not $nodeCount.Success) { throw "Baseline did not capture nonzero test counts." }
        $results.Add([pscustomobject]@{
            sample=$i; scenario="legacy-full"; seconds=$baseSeconds; builds=1
            dotnetTests=$dotnetCount; nodeTests=[int]$nodeCount.Groups[1].Value
            commands=3; jsonBytes=$null; scope="full"; succeeded=$true
        })
        foreach ($case in $cases) {
            $timer.Restart()
            $out = & dotnet $tool verify --smart --configuration Release --file $case.Path --json
            $status = $LASTEXITCODE
            $wall = [math]::Round($timer.Elapsed.TotalSeconds, 3)
            $value = ($out -join [Environment]::NewLine) | ConvertFrom-Json
            $plan = if ($value.PSObject.Properties.Name -contains "plan") { $value.plan } else { $value }
            $checks = if ($value.PSObject.Properties.Name -contains "results") { @($value.results) } else { @() }
            $results.Add([pscustomobject]@{
                sample=$i; scenario=$case.Name; seconds=$wall; builds=@($checks | Where-Object Kind -eq "build").Count
                dotnetTests=[int]($checks | Where-Object Kind -eq "dotnet-test" | Select-Object -ExpandProperty Tests)
                nodeTests=[int]($checks | Where-Object Kind -eq "node-test" | Select-Object -ExpandProperty Tests)
                commands=@($checks).Count; jsonBytes=[Text.Encoding]::UTF8.GetByteCount(($out -join [Environment]::NewLine))
                scope=$plan.scope; succeeded=($status -eq 0)
            })
            if ($status -ne 0) { Write-Warning ("Scenario " + $case.Name + " failed: " + ($out -join ' ')) }
        }
    }
    $context = & dotnet $tool context --feature SampleItems --limit 12 --json
    if ($LASTEXITCODE -ne 0) { throw "Context benchmark failed." }
    $parsed = ($context -join '') | ConvertFrom-Json
    $evidence = [pscustomobject]@{
        methodology = "Warm Release artifacts; same source tree. --file simulates scope without modifying app files. Count commands executed by verification, excluding discovery. Timings are wall-clock; not CI or token estimates."
        measuredAtUtc = [DateTime]::UtcNow.ToString("O")
        schemaVersion = 1; samples = $Samples; verification = $results.ToArray(); modelUsage = (New-TokenFields)
        context = [pscustomobject]@{
            feature="SampleItems"; candidates=$parsed.candidateCount; returned=@($parsed.locations).Count
            outputBytes=[Text.Encoding]::UTF8.GetByteCount(($context -join '')); internalElapsedMs=$parsed.elapsedMs
        }
    }
    $json = $evidence | ConvertTo-Json -Depth 8
    if ($OutputFile) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputFile),$json) }
    $json
    if (@($results | Where-Object succeeded -eq $false).Count -gt 0) { throw "A benchmark scenario failed." }
} finally { Pop-Location }
