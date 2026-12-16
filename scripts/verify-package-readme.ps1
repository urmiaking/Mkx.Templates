param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$PackageId,
    [Parameter(Mandatory)][string]$ReadmeSource,
    [Parameter(Mandatory)][string]$EntryPoint
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Read-ZipText($Entry) {
    $reader = [IO.StreamReader]::new($Entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Package).ProviderPath)
try {
    $manifests = @($zip.Entries | Where-Object { $_.FullName -ceq "$PackageId.nuspec" })
    if ($manifests.Count -ne 1) { throw "Missing or ambiguous .nuspec for $PackageId." }
    [xml]$nuspec = Read-ZipText $manifests[0]
    $metadata = $nuspec.package.metadata
    if ([string]$metadata.id -cne $PackageId -or [string]$metadata.readme -cne 'NUGET.md') {
        throw "$PackageId must use its dedicated NUGET.md as the package README."
    }
    $entry = $zip.GetEntry('NUGET.md')
    if ($null -eq $entry) { throw "Package README entry is missing for $PackageId." }
    $stream = $entry.Open()
    try { $actual = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
    if ($actual -ne (Get-FileHash -LiteralPath $ReadmeSource).Hash) {
        throw "Packaged guide differs from the intended consumer README: $ReadmeSource."
    }
    $text = Read-ZipText $entry
    if (-not $text.Contains($EntryPoint)) { throw "Package README is missing the consumer command: $EntryPoint." }
    foreach ($match in [regex]::Matches($text, '\]\(\s*<?([^)\s>]+)')) {
        $href = $match.Groups[1].Value
        if (-not $href.StartsWith('https://', [StringComparison]::OrdinalIgnoreCase) -and -not $href.StartsWith('#')) {
            throw "Use an absolute HTTPS link or in-page anchor in the NuGet README: $href"
        }
    }
    Write-Host "$PackageId consumer README verified."
} finally { $zip.Dispose() }
