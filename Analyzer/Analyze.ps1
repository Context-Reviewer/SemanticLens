[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Project,

    [switch]$Open,

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$projectPath = (Resolve-Path -LiteralPath $Project).Path
$sourceRoot = Split-Path $projectPath -Parent

$reports = Join-Path $root 'Reports'
$generator = Join-Path $root 'GenerateBrowser.ps1'
$template = Join-Path $root 'Templates\SourceBrowser.html'
$analyzerProject = Join-Path $root 'SemanticLens.Analyzer.csproj'

$started = Get-Date
$totalTimer = [Diagnostics.Stopwatch]::StartNew()

$timings = [ordered]@{}
$metrics = [ordered]@{}
$checks = [ordered]@{}

$backup = $null
$reportsTouched = $false

function Write-Stage {
    param([string]$Name)

    Write-Host "`n=== $Name ===" -ForegroundColor Cyan
}

function Invoke-Stage {
    param(
        [string]$Name,
        [scriptblock]$Action
    )

    Write-Stage $Name

    $timer = [Diagnostics.Stopwatch]::StartNew()

    try {
        & $Action
    }
    finally {
        $timer.Stop()

        $timings[$Name] = [math]::Round(
            $timer.Elapsed.TotalMilliseconds, 2
        )

        Write-Host (
            "Elapsed: {0:N2} ms" -f
            $timer.Elapsed.TotalMilliseconds
        )
    }
}

function Get-SourceSnapshot {
    param([string]$Directory)

    $snapshot = @{}

    Get-ChildItem -LiteralPath $Directory `
        -Recurse -File -Force |
        Where-Object {
            $_.Extension -in @(
                '.cs',
                '.csproj',
                '.props',
                '.targets',
                '.sln',
                '.slnx'
            ) -and
            $_.FullName -notmatch
                '[\\/](bin|obj|\.git|Backups|Reports)[\\/]'
        } |
        ForEach-Object {
            $snapshot[$_.FullName] = (
                Get-FileHash -LiteralPath $_.FullName `
                    -Algorithm SHA256
            ).Hash
        }

    return $snapshot
}

function Assert-Check {
    param(
        [string]$Name,
        [bool]$Passed
    )

    $checks[$Name] = $Passed

    if ($Passed) {
        Write-Host "$Name : PASS" -ForegroundColor Green
    }
    else {
        Write-Host "$Name : FAIL" -ForegroundColor Red
        throw "Validation failed: $Name"
    }
}

Push-Location $root

try {
    Invoke-Stage 'PREFLIGHT' {
        foreach ($file in @(
            $projectPath,
            $analyzerProject,
            $generator,
            $template
        )) {
            if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
                throw "Required file missing: $file"
            }
        }

        if ([IO.Path]::GetExtension($projectPath) -ne '.csproj') {
            throw 'Target must be a C# project file.'
        }

        if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) {
            throw 'dotnet SDK not found.'
        }

        Write-Host "Project: $projectPath"
        Write-Host "Analyzer: $root"
        Write-Host "Skip build: $SkipBuild"
    }

    Write-Stage 'SOURCE SNAPSHOT'

    $snapshotTimer = [Diagnostics.Stopwatch]::StartNew()
    $before = Get-SourceSnapshot $sourceRoot
    $snapshotTimer.Stop()

    $timings['SOURCE SNAPSHOT'] = [math]::Round(
        $snapshotTimer.Elapsed.TotalMilliseconds, 2
    )

    $metrics.SourceFilesHashed = $before.Count

    Write-Host "Files hashed: $($before.Count)"

    $backup = Join-Path $root (
        'Backups\pipeline-' +
        (Get-Date -Format yyyyMMdd-HHmmss) +
        '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
    )

    New-Item -ItemType Directory $backup -Force |
        Out-Null

    if (Test-Path $reports) {
        Copy-Item $reports "$backup\Reports" -Recurse
    }

    if (!$SkipBuild) {
        Invoke-Stage 'BUILD ANALYZER' {
            dotnet build $analyzerProject -c Release

            if ($LASTEXITCODE -ne 0) {
                throw 'Analyzer build failed.'
            }
        }
    }

    $dll = Join-Path $root `
        'bin\Release\net10.0\SemanticLens.Analyzer.dll'

    if (!(Test-Path -LiteralPath $dll)) {
        throw "Compiled analyzer missing: $dll"
    }

    $reportsTouched = $true

    Invoke-Stage 'SEMANTIC ANALYSIS' {
        New-Item -ItemType Directory $reports -Force |
            Out-Null

        foreach ($name in @(
            'analysis.json',
            'references.json',
            'calls.json',
            'relationships.json',
            'accesses.json',
            'SOURCE_BROWSER.html',
            'SOURCE_INDEX.md',
            'REFERENCE_INDEX.md',
            'CALL_GRAPH.md',
            'RELATIONSHIPS.md',
            'VARIABLE_ACCESS.md',
            'DIAGNOSTICS.md',
            'PIPELINE_REPORT.json'
        )) {
            $file = Join-Path $reports $name

            if (Test-Path -LiteralPath $file) {
                Remove-Item -LiteralPath $file -Force
            }
        }

        dotnet $dll $projectPath

        if ($LASTEXITCODE -ne 0) {
            throw 'Semantic analysis failed.'
        }
    }

    Invoke-Stage 'REPORT VALIDATION' {
        foreach ($name in @(
            'analysis.json',
            'references.json',
            'calls.json',
            'relationships.json',
            'accesses.json'
        )) {
            $file = Join-Path $reports $name

            Assert-Check "Report exists: $name" (
                Test-Path -LiteralPath $file -PathType Leaf
            )
        }

        $analysis = Get-Content (
            Join-Path $reports 'analysis.json'
        ) -Raw | ConvertFrom-Json

        $references = Get-Content (
            Join-Path $reports 'references.json'
        ) -Raw | ConvertFrom-Json

        $calls = Get-Content (
            Join-Path $reports 'calls.json'
        ) -Raw | ConvertFrom-Json

        $accesses = Get-Content (
            Join-Path $reports 'accesses.json'
        ) -Raw | ConvertFrom-Json

        $links = Get-Content (
            Join-Path $reports 'relationships.json'
        ) -Raw | ConvertFrom-Json

        $declarations = @($analysis.Declarations)
        $referenceSites = @($references.References)
        $callSites = @($calls.Calls)
        $accessSites = @($accesses.Accesses)

        Assert-Check 'Project identity' (
            [IO.Path]::GetFullPath($analysis.Project) -eq
            $projectPath
        )

        $errors = @(
            $analysis.Diagnostics |
                Where-Object Severity -eq 'Error'
        ).Count

        $warnings = @(
            $analysis.Diagnostics |
                Where-Object Severity -eq 'Warning'
        ).Count

        Assert-Check 'Zero compiler errors' ($errors -eq 0)

        Assert-Check 'Zero workspace messages' (
            @($analysis.WorkspaceMessages).Count -eq 0
        )

        Assert-Check 'Declaration identities populated' (
            @(
                $declarations |
                    Where-Object { !$_.SymbolId }
            ).Count -eq 0
        )

        Assert-Check 'Reference identities populated' (
            @(
                $referenceSites |
                    Where-Object { !$_.TargetSymbolId }
            ).Count -eq 0
        )

        Assert-Check 'Call identities populated' (
            @(
                $callSites |
                    Where-Object {
                        !$_.CallerId -or !$_.TargetId
                    }
            ).Count -eq 0
        )

        Assert-Check 'Access identities populated' (
            @(
                $accessSites |
                    Where-Object { !$_.SymbolId }
            ).Count -eq 0
        )

        Assert-Check 'Reference count consistent' (
            $references.ResolvedReferences -eq
            $referenceSites.Count
        )

        Assert-Check 'Invocation count consistent' (
            $calls.InvocationCount -eq
            $callSites.Count
        )

        Assert-Check 'Access count consistent' (
            $accesses.AccessCount -eq
            $accessSites.Count
        )

        $relationshipCount = @(
            $callSites |
                Group-Object CallerId,TargetId
        ).Count

        Assert-Check 'Relationship count consistent' (
            $calls.RelationshipCount -eq
            $relationshipCount
        )

        Assert-Check 'Semantic relationship counts consistent' (
            $links.RelationshipCount -eq
                @($links.Relationships).Count -and
            $links.PossibleTargetCount -eq
                @($links.PossibleTargets).Count
        )

        $classifiedCount = 0

        foreach ($property in
            $accesses.Counts.PSObject.Properties) {
            $classifiedCount += [int]$property.Value
        }

        Assert-Check 'Access classification totals consistent' (
            $classifiedCount -eq $accessSites.Count
        )

        $metrics.Documents = $analysis.Documents
        $metrics.Declarations = $declarations.Count

        $metrics.UniqueSymbols = @(
            $declarations.SymbolId |
                Sort-Object -Unique
        ).Count

        $metrics.References = $referenceSites.Count
        $metrics.UnresolvedIdentifiers =
            $references.UnresolvedIdentifiers

        $metrics.InvocationSites = $callSites.Count
        $metrics.CallRelationships =
            $calls.RelationshipCount

        $metrics.UnresolvedInvocations =
            $calls.UnresolvedInvocations

        $metrics.SemanticRelationships = $links.RelationshipCount
        $metrics.PossibleTargets = $links.PossibleTargetCount
        $metrics.VariableAccesses = $accessSites.Count
        $metrics.CompilerErrors = $errors
        $metrics.CompilerWarnings = $warnings

        $metrics.AccessClassifications = $accesses.Counts
    }

    Invoke-Stage 'BROWSER GENERATION' {
        & $generator

        $browser = Join-Path $reports 'SOURCE_BROWSER.html'

        Assert-Check 'Browser generated' (
            Test-Path -LiteralPath $browser -PathType Leaf
        )

        $html = [IO.File]::ReadAllText($browser)

        $match = [regex]::Match(
            $html,
            '(?s)<script id="dataset" type="application/json">(.*?)</script>'
        )

        Assert-Check 'Embedded dataset exists' (
            $match.Success
        )

        $embedded = $match.Groups[1].Value |
            ConvertFrom-Json

        Assert-Check 'Embedded project identity' (
            $embedded.project -eq $projectPath
        )

        Assert-Check 'Embedded declaration count' (
            @($embedded.declarations).Count -eq
            $metrics.Declarations
        )

        Assert-Check 'Embedded reference count' (
            @($embedded.references).Count -eq
            $metrics.References
        )

        Assert-Check 'Embedded call count' (
            @($embedded.calls).Count -eq
            $metrics.InvocationSites
        )

        Assert-Check 'Embedded relationship counts' (
            @($embedded.relationships).Count -eq
                $metrics.SemanticRelationships -and
            @($embedded.possibleTargets).Count -eq
                $metrics.PossibleTargets
        )

        Assert-Check 'Embedded access count' (
            @($embedded.accesses).Count -eq
            $metrics.VariableAccesses
        )

        Assert-Check 'Dependency explorer present' (
            $html.Contains('id="dependency-graph-v07"')
        )

        Assert-Check 'Graph usability revision present' (
            $html.Contains('id="dependency-usability-v071"')
        )

        Assert-Check 'Template placeholders replaced' (
            !$html.Contains('__ANALYSIS_DATA__') -and
            !$html.Contains('__SOURCE_DATA__')
        )

        $metrics.BrowserBytes = (
            Get-Item -LiteralPath $browser
        ).Length
    }

    Invoke-Stage 'SOURCE INTEGRITY' {
        $after = Get-SourceSnapshot $sourceRoot

        $beforeNames = @($before.Keys | Sort-Object)
        $afterNames = @($after.Keys | Sort-Object)

        Assert-Check 'Source inventory unchanged' (
            ($beforeNames -join "`n") -ceq
            ($afterNames -join "`n")
        )

        $changed = @(
            foreach ($file in $before.Keys) {
                if ($before[$file] -ne $after[$file]) {
                    $file
                }
            }
        )

        if ($changed.Count -gt 0) {
            $changed | ForEach-Object {
                Write-Host "Changed: $_" -ForegroundColor Red
            }
        }

        Assert-Check 'Source hashes unchanged' (
            $changed.Count -eq 0
        )
    }

    $totalTimer.Stop()

    $result = [ordered]@{
        PipelineVersion = '0.8.0'
        Status = 'PASS'
        Project = $projectPath
        Started = $started.ToString('o')
        Finished = (Get-Date).ToString('o')
        TotalMilliseconds = [math]::Round(
            $totalTimer.Elapsed.TotalMilliseconds, 2
        )
        Metrics = $metrics
        Checks = $checks
        StageMilliseconds = $timings
        Backup = $backup
    }

    $result |
        ConvertTo-Json -Depth 15 |
        Set-Content (
            Join-Path $reports 'PIPELINE_REPORT.json'
        ) -Encoding UTF8

    Write-Stage 'PIPELINE SUMMARY'

    foreach ($key in $metrics.Keys) {
        if ($key -ne 'AccessClassifications') {
            Write-Host "${key}: $($metrics[$key])"
        }
    }

    Write-Host "`n=== STAGE TIMINGS ==="

    foreach ($key in $timings.Keys) {
        Write-Host (
            "{0,-24} {1,10:N2} ms" -f
            $key, $timings[$key]
        )
    }

    Write-Host "`nValidation checks: $($checks.Count)"
    Write-Host "Total elapsed: $($result.TotalMilliseconds) ms"
    Write-Host "Reports: $reports"
    Write-Host "Backup: $backup"

    Write-Host "`nOVERALL: PASS" -ForegroundColor Green

    if ($Open) {
        try {
            Start-Process (
                Join-Path $reports 'SOURCE_BROWSER.html'
            )
        }
        catch {
            Write-Warning (
                'Analysis succeeded, but browser launch failed: ' +
                $_.Exception.Message
            )
        }
    }
}
catch {
    $failure = $_.Exception.Message

    $totalTimer.Stop()

    if ($reportsTouched) {
        if (Test-Path $reports) {
            Remove-Item -LiteralPath $reports -Recurse -Force
        }

        if ($backup -and
            (Test-Path "$backup\Reports")) {
            Copy-Item "$backup\Reports" $reports -Recurse

            Write-Host 'Previous reports restored.'
        }
    }

    $failureReport = [ordered]@{
        PipelineVersion = '0.8.0'
        Status = 'FAIL'
        Project = $projectPath
        Error = $failure
        Checks = $checks
        Metrics = $metrics
        StageMilliseconds = $timings
        Backup = $backup
    }

    $failureReport |
        ConvertTo-Json -Depth 15 |
        Set-Content (
            Join-Path $root 'PIPELINE_FAILURE.json'
        ) -Encoding UTF8

    Write-Host "`nOVERALL: FAIL" -ForegroundColor Red

    throw
}
finally {
    Pop-Location
}
