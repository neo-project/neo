param(
    [Parameter(Mandatory = $true)][string]$InstrumentedRoot,
    [Parameter(Mandatory = $true)][string]$MainnetCsv,
    [Parameter(Mandatory = $true)][string]$TestnetCsv,
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$marker = '// Hardfork coverage (#4815):'
$sitePattern = 'IsHardforkEnabled\s*\(\s*Hardfork\.(HF_\w+)'

function Get-Sites([string[]]$lines, [string]$relativePath) {
    $result = [System.Collections.Generic.List[object]]::new()
    $ordinals = @{}
    for ($i = 0; $i -lt $lines.Length; $i++) {
        if ($lines[$i] -notmatch 'IsHardforkEnabled\s*\(') { continue }
        $last = [Math]::Min($i + 2, $lines.Length - 1)
        $match = [regex]::Match(($lines[$i..$last] -join ' '), $sitePattern)
        if (-not $match.Success) { continue }
        $hardfork = $match.Groups[1].Value
        $ordinalKey = "$relativePath|$hardfork"
        $ordinal = if ($ordinals.ContainsKey($ordinalKey)) { $ordinals[$ordinalKey] + 1 } else { 1 }
        $ordinals[$ordinalKey] = $ordinal
        $result.Add([pscustomobject]@{
            RelativePath = $relativePath
            Line = $i + 1
            Hardfork = $hardfork
            Key = "$ordinalKey|$ordinal"
        })
    }
    return $result.ToArray()
}

$observations = @{}
foreach ($network in @(
    @{ Name = 'MainNet'; Path = $MainnetCsv },
    @{ Name = 'TestNet'; Path = $TestnetCsv }
)) {
    foreach ($row in (Import-Csv -LiteralPath $network.Path)) {
        if ([string]::IsNullOrWhiteSpace($row.file)) { continue }
        $key = "$($row.file)|$($row.line)|$($row.hardfork)"
        if (-not $observations.ContainsKey($key)) { $observations[$key] = @{} }
        if (-not $observations[$key].ContainsKey($network.Name)) { $observations[$key][$network.Name] = @{} }
        $observations[$key][$network.Name][$row.enabled.ToLowerInvariant()] = $row.first_height
    }
}

function Format-Result([string]$key, [string]$network, [string]$result) {
    if ($observations.ContainsKey($key) -and
        $observations[$key].ContainsKey($network) -and
        $observations[$key][$network].ContainsKey($result)) {
        return $observations[$key][$network][$result]
    }
    return 'pending'
}

$changedFiles = 0
$annotatedSites = 0
$sourceDir = Join-Path $repoRoot 'src\Neo'
foreach ($file in (Get-ChildItem -LiteralPath $sourceDir -Recurse -Filter '*.cs' -File)) {
    $relative = [System.IO.Path]::GetRelativePath($repoRoot, $file.FullName).Replace('\', '/')
    $instrumentedPath = Join-Path $InstrumentedRoot $relative
    if (-not (Test-Path -LiteralPath $instrumentedPath)) { throw "Missing instrumented source: $relative" }

    $originalText = [System.IO.File]::ReadAllText($file.FullName)
    $newline = if ($originalText.Contains("`r`n")) { "`r`n" } else { "`n" }
    $cleanLines = @([regex]::Split($originalText, '\r?\n') | Where-Object {
        $_ -notmatch ('^\s*' + [regex]::Escape($marker))
    })
    $instrumentedLines = [System.IO.File]::ReadAllLines($instrumentedPath)
    $sourceSites = @(Get-Sites $cleanLines $relative)
    $instrumentedSites = @(Get-Sites $instrumentedLines $relative)
    if ($sourceSites.Count -ne $instrumentedSites.Count) {
        throw "Call-site count mismatch in $relative : cleanup=$($sourceSites.Count), instrumented=$($instrumentedSites.Count)"
    }
    if ($sourceSites.Count -eq 0) { continue }

    $instrumentedByKey = @{}
    foreach ($site in $instrumentedSites) { $instrumentedByKey[$site.Key] = $site }
    $commentsByLine = @{}
    foreach ($site in $sourceSites) {
        if (-not $instrumentedByKey.ContainsKey($site.Key)) { throw "Missing mapped site: $($site.Key)" }
        $mapped = $instrumentedByKey[$site.Key]
        $coverageKey = "$relative|$($mapped.Line)|$($site.Hardfork)"
        $mainFalse = Format-Result $coverageKey 'MainNet' 'false'
        $mainTrue = Format-Result $coverageKey 'MainNet' 'true'
        $testFalse = Format-Result $coverageKey 'TestNet' 'false'
        $testTrue = Format-Result $coverageKey 'TestNet' 'true'
        $indent = [regex]::Match($cleanLines[$site.Line - 1], '^\s*').Value
        $commentsByLine[$site.Line] = "$indent$marker MainNet F:$mainFalse T:$mainTrue; TestNet F:$testFalse T:$testTrue."
        $annotatedSites++
    }

    $updatedLines = [System.Collections.Generic.List[string]]::new()
    for ($i = 0; $i -lt $cleanLines.Count; $i++) {
        if ($commentsByLine.ContainsKey($i + 1)) { $updatedLines.Add($commentsByLine[$i + 1]) }
        $updatedLines.Add($cleanLines[$i])
    }
    $updatedText = $updatedLines.ToArray() -join $newline
    if ($updatedText -ne $originalText) {
        $changedFiles++
        if (-not $Preview) {
            $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
            $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xef -and $bytes[1] -eq 0xbb -and $bytes[2] -eq 0xbf
            [System.IO.File]::WriteAllText($file.FullName, $updatedText, [System.Text.UTF8Encoding]::new($hasBom))
        }
    }
}

[pscustomobject]@{ AnnotatedSites = $annotatedSites; ChangedFiles = $changedFiles; Preview = [bool]$Preview } |
    ConvertTo-Json -Compress
