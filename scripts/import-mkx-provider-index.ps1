param(
    [Parameter(Mandatory)][ValidateSet("codebase-memory-mcp","graphify")][string]$Provider,
    [Parameter(Mandatory)][string]$IndexedRoot,
    [Parameter(Mandatory)][ValidatePattern('^(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})$')][string]$Revision,
    [Parameter(Mandatory)][string]$InputFile,
    [Parameter(Mandatory)][string]$OutputFile,
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_.]{0,199}$')][string]$Symbol
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $IndexedRoot).ProviderPath).TrimEnd([char[]]@('\','/'))
$fullInput = (Resolve-Path -LiteralPath $InputFile).ProviderPath
if ((Get-Item -LiteralPath $fullInput).Length -gt 200000) { throw 'Pass one bounded query result, not the full provider graph.' }
$raw = [IO.File]::ReadAllText($fullInput)
$rows = [Collections.Generic.List[object]]::new()
if ($Provider -eq 'codebase-memory-mcp') {
    $parsed = $raw | ConvertFrom-Json
    if ($parsed.PSObject.Properties.Name -contains 'structuredContent') { $parsed = $parsed.structuredContent }
    if ($null -eq $parsed -or $null -eq $parsed.cols -or $null -eq $parsed.groups -or @($parsed.groups).Count -gt 200) {
        throw 'Expected grouped JSON from a bounded search_graph query.'
    }
    $nameColumn = [Array]::IndexOf([object[]]$parsed.cols,'name')
    $lineColumn = [Array]::IndexOf([object[]]$parsed.cols,'lines')
    $labelColumn = [Array]::IndexOf([object[]]$parsed.cols,'label')
    if ($nameColumn -lt 0 -or $lineColumn -lt 0 -or $labelColumn -lt 0) { throw 'Query must include the default name/label/lines columns.' }
    foreach ($group in $parsed.groups) {
        foreach ($row in $group.rows) {
            if ([string]$row[$labelColumn] -in @('File','Module','Folder','Variable')) { continue }
            if ([string]$row[$lineColumn] -match '^\d+') {
                $rows.Add([pscustomobject]@{path=[string]$group.file; line=[int]$Matches[0]; symbol=[string]$row[$nameColumn]})
            }
        }
    }
} else {
    if (-not $Symbol) { throw 'Graphify input requires -Symbol and the terse output of graphify def for that symbol.' }
    foreach ($row in ($raw -split '\r?\n')) {
        if ($row -match '^(?<path>[^:\x00-\x1f]+):(?<line>\d+)(?:\s|$)') {
            $rows.Add([pscustomobject]@{path=$Matches.path; line=[int]$Matches.line; symbol=$Symbol})
        }
    }
}

$accepted = [Collections.Generic.List[object]]::new()
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($row in $rows) {
    if ($accepted.Count -ge 200) { break }
    $path = $row.path.Replace('\','/')
    if ($path -notmatch '^(?:src|Tests)/.+\.(?:cs|razor|cshtml|js|mjs|css|csproj)$' -or
        $path -match '(?:^|/)(\.{1,2}|bin|obj|secrets|\.secrets|artifacts|graphify-out)(?:/|$)|[:\x00-\x1f]' -or
        $row.symbol -notmatch '^[A-Za-z][A-Za-z0-9_.]{0,199}$' -or $row.line -lt 1 -or $row.line -gt 100000) { continue }
    $actual = [IO.Path]::GetFullPath((Join-Path $root $path))
    if (-not $actual.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $actual -PathType Leaf)) { continue }
    $reparse = $false
    $part = $root
    foreach ($component in ($path -split '/')) {
        $part = Join-Path $part $component
        if ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { $reparse = $true; break }
    }
    if ($reparse -or (Get-Item -LiteralPath $actual).Length -gt 250000) { continue }
    $symbolPattern = '\b' + [regex]::Escape(($row.symbol -split '\.')[-1]) + '\b'
    $lines = [IO.File]::ReadAllLines($actual)
    # Some AST tools anchor a declaration at its first attribute, not the signature.
    $anchor = 0
    foreach ($n in ($row.line..([Math]::Min($row.line + 4,$lines.Length)))) {
        if ($n -gt 0 -and $n -le $lines.Length -and $lines[$n-1] -match $symbolPattern) { $anchor = $n; break }
    }
    if ($anchor -gt 0 -and $seen.Add($path + ':' + $anchor + ':' + $row.symbol)) {
        $accepted.Add([pscustomobject]@{path=$path;line=$anchor;symbol=$row.symbol;sha256=(Get-FileHash -LiteralPath $actual -Algorithm SHA256).Hash})
    }
}
$packet = [ordered]@{schemaVersion=1;provider=$Provider;revision=$Revision.ToLowerInvariant();locations=$accepted.ToArray()}
$destination = [IO.Path]::GetFullPath($OutputFile)
if (Test-Path -LiteralPath $destination) { throw 'Refusing to overwrite an existing provider packet; choose a new output file.' }
[IO.File]::WriteAllText($destination,($packet | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
Write-Output ("Exported " + $accepted.Count + " verified local location(s).")
