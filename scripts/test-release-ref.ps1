$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$workflow = Get-Content -LiteralPath (Join-Path $root '.github/workflows/publish.yml') -Raw
$trigger = [regex]::Match($workflow, '(?ms)^on:\s*\r?\n(.*?)^(?=\S)').Groups[1].Value.Trim()
if ($trigger -cnotmatch '^push:\s*\r?\n\s+tags: \[''release-\*''\]$') {
    throw 'Template publish must only trigger on release-* tag pushes.'
}
if ($workflow -cnotmatch 'github\.event\.created == true && github\.event\.deleted == false' -or
    $workflow -cnotmatch '(?m)^    needs: \[release-ref, verify\]\s*$' -or
    $workflow -cnotmatch '(?m)^    needs: release-ref\s*$' -or
    $workflow -cnotmatch '(?m)^        run: ./scripts/assert-release-ref\.ps1\s*$') {
    throw 'Publication must depend on validation and ancestry checks.'
}
$guard = Join-Path $PSScriptRoot 'assert-release-ref.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("mkx-release-check-" + [guid]::NewGuid().ToString('N'))
$keys = @('GITHUB_EVENT_NAME','GITHUB_REF_TYPE','GITHUB_REF_NAME','GITHUB_REF','GITHUB_SHA','GITHUB_EVENT_PATH')
$saved = @{}
foreach ($key in $keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key) }
function Git-Check {
    $output = git @args 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Fixture git failed: $output" }
    return $output
}
function Assert-Guard([string]$Name,[bool]$Expected) {
    $pass = $false
    try { & $guard; $pass = $true } catch { if ($Expected) { throw } }
    if ($pass -ne $Expected) { throw "Unexpected release decision: $Name" }
    Write-Host "PASS: $Name"
}
New-Item -ItemType Directory -Path $tmp | Out-Null
Push-Location $tmp
try {
    Git-Check init --initial-branch=master | Out-Null
    Git-Check -c user.name=Fixture -c user.email=fixture@example.invalid commit --allow-empty -m initial | Out-Null
    $initial = Git-Check rev-parse HEAD
    Git-Check update-ref refs/remotes/origin/master $initial | Out-Null
    Git-Check update-ref refs/tags/release-fixture $initial | Out-Null
    $env:GITHUB_EVENT_NAME = 'push'
    $env:GITHUB_REF_TYPE = 'tag'
    $env:GITHUB_REF_NAME = 'release-fixture'
    $env:GITHUB_REF = 'refs/tags/release-fixture'
    $env:GITHUB_SHA = $initial
    $env:GITHUB_EVENT_PATH = Join-Path $tmp 'event.json'
    function Set-PushEvent([bool]$Created,[bool]$Deleted) {
        @{ created = $Created; deleted = $Deleted; ref = $env:GITHUB_REF } | ConvertTo-Json | Set-Content -LiteralPath $env:GITHUB_EVENT_PATH
    }
    Set-PushEvent $true $false
    Assert-Guard 'master release tag' $true
    Set-PushEvent $false $false
    Assert-Guard 'existing tag update' $false
    Set-PushEvent $false $true
    Assert-Guard 'release tag deletion' $false
    Set-PushEvent $true $false
    $env:GITHUB_REF_TYPE='branch'
    $env:GITHUB_REF='refs/heads/master'
    Assert-Guard 'master push' $false
    $env:GITHUB_REF_TYPE='tag'
    $env:GITHUB_REF='refs/tags/release-fixture'
    $env:GITHUB_EVENT_NAME='workflow_dispatch'
    Assert-Guard 'manual invocation' $false
    $env:GITHUB_EVENT_NAME='push'
    $env:GITHUB_REF_NAME='mkx-tools-v1.2.3'
    $env:GITHUB_REF='refs/tags/mkx-tools-v1.2.3'
    Assert-Guard 'unrelated package tag' $false
    $env:GITHUB_REF_NAME='release-fixture'
    $env:GITHUB_REF='refs/tags/release-fixture'
    Git-Check switch -c fixture-branch | Out-Null
    Git-Check -c user.name=Fixture -c user.email=fixture@example.invalid commit --allow-empty -m unmerged | Out-Null
    $unmerged = Git-Check rev-parse HEAD
    Assert-Guard 'wrong event checkout' $false
    $env:GITHUB_SHA = $unmerged
    Assert-Guard 'moved tag mismatch' $false
    Git-Check update-ref refs/tags/release-fixture $unmerged | Out-Null
    Assert-Guard 'tag outside master' $false
    Git-Check update-ref refs/remotes/origin/master $unmerged | Out-Null
    Assert-Guard 'tag on subsequently merged commit' $true
} finally {
    Pop-Location
    foreach ($key in $keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    $resolved = (Resolve-Path -LiteralPath $tmp).Path
    if ($resolved -cne $tmp) { throw 'Unexpected fixture path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
