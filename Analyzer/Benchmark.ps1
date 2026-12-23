[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Project,

    [ValidateRange(3, 20)]
    [int]$Runs = 5
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$projectPath = (Resolve-Path -LiteralPath $Project).Path
$pipeline = Join-Path $root 'Analyze.ps1'
$report = Join-Path $root 'Reports\PIPELINE_REPORT.json'

$destination = Join-Path $root (
    'Benchmarks\' + (Get-Date -Format yyyyMMdd-HHmmss)
)

New-Item -ItemType Directory $destination -Force |
    Out-Null

function Get-Statistics {
    param([double[]]$Values)

    $sorted = @($Values | Sort-Object)
    $count = $sorted.Count

    if ($count % 2 -eq 0) {
        $median = (
            $sorted[($count / 2) - 1] +
            $sorted[$count / 2]
        ) / 2
    }
    else {
        $median = $sorted[[int][math]::Floor($count / 2)]
    }

    [pscustomobject]@{
        Minimum = [math]::Round($sorted[0], 2)
        Median  = [math]::Round($median, 2)
        Maximum = [math]::Round($sorted[-1], 2)
        Mean    = [math]::Round(
            ($sorted | Measure-Object -Average).Average, 2
        )
    }
}

Push-Location $root

try {
    Write-Host "`n=== WARM-UP ===" -ForegroundColor Cyan

    & $pipeline -Project $projectPath

    $baseline = Get-Content $report -Raw |
        ConvertFrom-Json

    if ($baseline.Status -ne 'PASS') {
        throw 'Warm-up pipeline failed.'
    }

    $results = @()

    for ($i = 1; $i -le $Runs; $i++) {
        Write-Host "`n=== BENCHMARK $i / $Runs ===" `
            -ForegroundColor Cyan

        & $pipeline -Project $projectPath -SkipBuild

        $result = Get-Content $report -Raw |
            ConvertFrom-Json

        if ($result.Status -ne 'PASS') {
            throw "Benchmark run $i failed."
        }

        foreach ($key in @(
            'Documents',
            'Declarations',
            'UniqueSymbols',
            'References',
            'InvocationSites',
            'CallRelationships',
            'VariableAccesses'
        )) {
            if ($result.Metrics.$key -ne
                $baseline.Metrics.$key) {
                throw "Semantic count changed: $key"
            }
        }

        Copy-Item $report (
            Join-Path $destination "run-$i.json"
        )

        $results += $result
    }

    $stages = @(
        $results[0].StageMilliseconds.PSObject.Properties.Name
    )

    $summary = @(
        foreach ($stage in $stages) {
            $values = @(
                foreach ($result in $results) {
                    [double]$result.StageMilliseconds.$stage
                }
            )

            $stats = Get-Statistics $values

            [pscustomobject]@{
                Stage = $stage
                Minimum = $stats.Minimum
                Median = $stats.Median
                Maximum = $stats.Maximum
                Mean = $stats.Mean
            }
        }

        $stats = Get-Statistics @(
            $results.TotalMilliseconds
        )

        [pscustomobject]@{
            Stage = 'TOTAL'
            Minimum = $stats.Minimum
            Median = $stats.Median
            Maximum = $stats.Maximum
            Mean = $stats.Mean
        }
    )

    $benchmark = [ordered]@{
        Version = '0.9.0'
        Project = $projectPath
        Timestamp = (Get-Date).ToString('o')
        Runs = $Runs
        WarmupExcluded = $true
        BuildExcluded = $true
        SemanticCountsStable = $true
        Metrics = $baseline.Metrics
        Timings = $summary
    }

    $benchmark |
        ConvertTo-Json -Depth 15 |
        Set-Content (
            Join-Path $destination 'BENCHMARK.json'
        ) -Encoding UTF8

    $summary |
        Export-Csv (
            Join-Path $destination 'TIMINGS.csv'
        ) -NoTypeInformation

    Write-Host "`n=== PERFORMANCE BASELINE (ms) ==="

    $summary | Format-Table -AutoSize

    Write-Host "`nSemantic count stability: PASS" `
        -ForegroundColor Green

    Write-Host "Benchmark reports: $destination"
    Write-Host "`nOVERALL: PASS" -ForegroundColor Green
}
finally {
    Pop-Location
}
