param(
    [Parameter(Mandatory = $true)][string]$RunRoot,
    [Parameter(Mandatory = $true)][string]$AnalyzerPath
)

$ErrorActionPreference = 'Stop'
$culture = [System.Globalization.CultureInfo]::InvariantCulture
$targets = @{ mainnet = 15543420L; testnet = 21567714L }

function Format-Integer([long]$value) {
    return $value.ToString('N0', $culture)
}

function Format-Percent([double]$value) {
    return $value.ToString('F2', $culture)
}

$networks = @(
    foreach ($network in 'mainnet', 'testnet') {
        $runDir = Join-Path $RunRoot $network
        $coveragePath = Join-Path $PSScriptRoot "$network-partial.csv"
        Copy-Item -LiteralPath (Join-Path $runDir 'hardfork-coverage.csv') -Destination $coveragePath

        $progress = Get-Content -LiteralPath (Join-Path $runDir 'import-progress.csv')
        $last = $progress[-1].Split(',')
        $lastTime = [DateTimeOffset]::Parse($last[0])
        $older = $progress | Where-Object {
            [DateTimeOffset]::Parse(($_ -split ',')[0]) -le $lastTime.AddMinutes(-15)
        } | Select-Object -Last 1
        if (-not $older) { $older = $progress[1] }
        $older = $older.Split(',')
        $height = [long]$last[1]
        $rate = ($height - [long]$older[1]) / ($lastTime - [DateTimeOffset]::Parse($older[0])).TotalSeconds
        $status = if ($height -ge $targets[$network]) {
            'Completed {0}' -f $lastTime.ToLocalTime().ToString('HH:mm')
        } else {
            '~{0} blocks/s' -f (Format-Integer ([math]::Round($rate)))
        }

        $configPath = Join-Path $RunRoot "node-build-progress\config.$network.json"
        $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        $crossed = @()
        $pending = @()
        foreach ($fork in $config.ProtocolConfiguration.Hardforks.PSObject.Properties) {
            $activation = [long]$fork.Value
            $name = $fork.Name -replace '^HF_', ''
            $suffix = if ($activation -gt $targets[$network]) { ', beyond package' } else { '' }
            $label = '`{0}` (block {1}{2})' -f $name, (Format-Integer $activation), $suffix
            if ($height -ge $activation) { $crossed += $label } else { $pending += $label }
        }

        [pscustomobject]@{
            Network = $network
            Height = $height
            Target = $targets[$network]
            Percent = [math]::Round($height / $targets[$network] * 100, 2)
            Rate = [math]::Round($rate)
            Status = $status
            CsvRows = (Get-Content -LiteralPath $coveragePath | Measure-Object -Line).Lines - 1
            Crossed = $crossed -join ', '
            Pending = $pending -join ', '
        }
    }
)

$report = & $AnalyzerPath -MainnetCsv (Join-Path $PSScriptRoot 'mainnet-partial.csv') -TestnetCsv (Join-Path $PSScriptRoot 'testnet-partial.csv')
$report = @($report | ForEach-Object {
    $_ -replace 'Cannot remove while retaining Mainnet history', 'Legacy branch observed; retain pending equivalence proof' -replace 'Candidate for removal; verify state equivalence', 'Candidate; verify state equivalence' -replace '([FT])@(\d+)', '$1:$2'
})
$rows = @($report | Where-Object { $_.StartsWith('| [src/') })
$falseMainnet = @($rows | Where-Object { ($_ -split '\|')[3] -match 'F:' }).Count
$falseTestnet = @($rows | Where-Object { ($_ -split '\|')[4] -match 'F:' }).Count
$unseen = @($rows | Where-Object { $_ -match 'Not exercised on either' }).Count
$onlyTestnet = @($rows | Where-Object { $_ -match 'No Mainnet observation' }).Count
$trueOnlyBoth = @($rows | Where-Object { $_ -match 'Candidate; verify' }).Count
$mainnet = $networks | Where-Object Network -eq 'mainnet'
$testnet = $networks | Where-Object Network -eq 'testnet'
$stamp = Get-Date -Format 'yyyy-MM-dd HH:mm'
$introduction = if ($mainnet.Height -ge $mainnet.Target -and $testnet.Height -ge $testnet.Target) {
    'Both verified offline package imports are complete. The nodes remain running and coverage CSVs may still gain observations from later blocks.'
} else {
    'The two verified imports continue from their original databases.'
}

$lines = @(
    '# Hardfork coverage progress for #4815',
    '',
    "Updated $stamp Europe/Madrid. $introduction",
    '',
    '## Import progress',
    '',
    ('**Last updated: {0} (Europe/Madrid)**' -f $stamp),
    '',
    '| Network | Imported height | Package target | Complete | Import status | Activation crossed | Still ahead | Raw CSV rows |',
    '| --- | ---: | ---: | ---: | ---: | --- | --- | ---: |',
    ('| Mainnet | {0} | {1} | {2}% | {3} | {4} | {5} | {6} |' -f (Format-Integer $mainnet.Height), (Format-Integer $mainnet.Target), (Format-Percent $mainnet.Percent), $mainnet.Status, $mainnet.Crossed, $mainnet.Pending, $mainnet.CsvRows),
    ('| Testnet | {0} | {1} | {2}% | {3} | {4} | {5} | {6} |' -f (Format-Integer $testnet.Height), (Format-Integer $testnet.Target), (Format-Percent $testnet.Percent), $testnet.Status, $testnet.Crossed, $testnet.Pending, $testnet.CsvRows),
    '',
    '"Activation crossed" means the imported height reached the configured activation height; it does not mean every conditional for that fork was executed. Huyao and later forks remain excluded from cleanup. Iara is policy-managed and has no activation height in these configuration files.',
    '',
    '## Coverage summary',
    '',
    ('Of {0} concrete pre-Huyao checks, {1} returned false on Mainnet and {2} on Testnet. {3} have not been observed on either network, {4} only on Testnet, and {5} have returned only true on both networks.' -f $rows.Count, $falseMainnet, $falseTestnet, $unseen, $onlyTestnet, $trueOnlyBoth),
    '',
    'Source comments in this PR annotate concrete hardfork call sites, including Huyao and Iara for visibility. MainNet/TestNet F and T give the first observed block height; pending means that result has not been observed in that network. Huyao and later forks remain excluded from removal decisions.',
    '',
    'A false result shows that the legacy path was exercised, but does not by itself prove a state conflict. Exact transaction attribution and HALT/FAULT results remain pending. A block can contain several transactions, and block-level checks may have no responsible transaction. No code removal is proposed solely from these branch observations.',
    '',
    'This table excludes Huyao and later forks, checks with an empty caller file, and generic delegate dispatch. The raw partial CSV snapshots are in this directory. The opt-in instrumentation and report generator are in the [coverage branch](https://github.com/neo-project/neo/tree/experiment/hardfork-coverage-4815).',
    '',
    '## Per-site observations',
    ''
) + @($report | Select-Object -Skip 4)

[System.IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'progress.md'), $lines, [System.Text.UTF8Encoding]::new($false))

[pscustomobject]@{
    Updated = $stamp
    Networks = $networks
    Checks = $rows.Count
    FalseMainnet = $falseMainnet
    FalseTestnet = $falseTestnet
    Unseen = $unseen
    OnlyTestnet = $onlyTestnet
    TrueOnlyBoth = $trueOnlyBoth
} | ConvertTo-Json -Depth 4 -Compress
