[CmdletBinding()]
param(
    [Alias('Open')][switch]$LaunchBrowser,
    [switch]$KeepFixture
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$pipeline = Join-Path $root 'Analyze.ps1'
$reports = Join-Path $root 'Reports'

$runId = (Get-Date -Format yyyyMMdd-HHmmss) +
    '-' + [guid]::NewGuid().ToString('N').Substring(0,8)

$destination = Join-Path $root "Tests\Results\$runId"
$fixture = Join-Path $env:TEMP "SourceAnalyzer-$runId"
$backup = Join-Path $destination 'PreviousReports'

$results = [System.Collections.Generic.List[object]]::new()
$timer = [Diagnostics.Stopwatch]::StartNew()

New-Item -ItemType Directory $destination -Force |
    Out-Null

function Test-Check {
    param(
        [string]$Category,
        [string]$Name,
        [bool]$Passed
    )

    $results.Add([pscustomobject]@{
        Category = $Category
        Test = $Name
        Passed = $Passed
    })

    if ($Passed) {
        Write-Host "$Name : PASS" -ForegroundColor Green
    }
    else {
        Write-Host "$Name : FAIL" -ForegroundColor Red
    }
}

function Read-Report {
    param([string]$Name)

    Get-Content (Join-Path $reports $Name) -Raw |
        ConvertFrom-Json
}

function Get-Hashes {
    param([string]$Directory)

    @(
        Get-ChildItem $Directory -File -Recurse |
            Where-Object {
                $_.Extension -in @('.cs', '.csproj') -and
                $_.FullName -notmatch '[\\/](bin|obj)[\\/]'
            } |
            Sort-Object FullName |
            ForEach-Object {
                "$($_.FullName):$((Get-FileHash $_.FullName).Hash)"
            }
    ) -join "`n"
}

$hadReports = Test-Path $reports
$backupReady = $false
$failure = $null

Push-Location $root

try {
    if ($hadReports) {
        Copy-Item $reports $backup -Recurse
    }

    $backupReady = $true

    Write-Host "`n=== CREATE REGRESSION FIXTURE ==="

    dotnet new console -o $fixture --no-restore

    if ($LASTEXITCODE -ne 0) {
        throw 'Fixture creation failed.'
    }

    @"
internal static partial class Program
{
    private static int counter = 0;

    private static void Main()
    {
        int x = 10;
        int y = x;

        x = 20;
        x += 5;
        x++;

        Consume(x);
        Modify(ref x);
        Produce(out x);
        Observe(in x);

        counter = x;
        counter++;
        Consume(counter);

        string? label = null;
        label ??= "example";

        Overload(1);
        Overload(2);
        Overload("text");

        Recurse(3);
        ScopeA();
        ScopeB();
    }

    private static void Consume(int value) { }

    private static void Modify(ref int value)
    {
        value++;
    }

    private static void Produce(out int value)
    {
        value = 42;
    }

    private static void Observe(in int value)
    {
        Consume(value);
    }

    private static void Overload(int value) { }
    private static void Overload(string value) { }

    private static void Recurse(int depth)
    {
        if (depth > 0)
            Recurse(depth - 1);
    }

    private static void ScopeA()
    {
        int duplicate = 1;
        Consume(duplicate);
    }

    private static void ScopeB()
    {
        int duplicate = 2;
        Consume(duplicate);
    }
}
"@ | Set-Content "$fixture\Program.cs" -Encoding UTF8

    @"
internal static partial class Program
{
    private static int AdditionalMethod()
    {
        return counter;
    }
}
"@ | Set-Content "$fixture\Partial.cs" -Encoding UTF8

    @'
internal enum CoverageMode { CoverageReady }
internal class CoverageBase
{
    public CoverageBase(int value) { }
}
internal sealed class CoverageBox<T> : CoverageBase
{
    public CoverageBox(int value) : base(value) { }
    public CoverageBox() : this(1) { }
    public int this[int index] { get => index; set { } }
    public static U CoverageId<U>(U value) => value;
    public static void Exercise()
    {
        CoverageBox<int> explicitBox = new CoverageBox<int>(1);
        CoverageBox<int> implicitBox = new();
        int coverageA = CoverageId<int>(3);
        int coverageB = 4;
        int coverageC = 5;
        (coverageA, coverageB) = (coverageB, coverageA);
        ((coverageA, coverageB), coverageC) = ((coverageC, coverageA), coverageB);
        var (coverageD, coverageE) = (coverageA, coverageB);
        explicitBox[0] = coverageD;
        implicitBox[0] = explicitBox[1] + coverageE + (int)CoverageMode.CoverageReady;
    }
}
'@ | Set-Content "$fixture\Coverage.cs" -Encoding UTF8

    $project = Get-ChildItem $fixture -Filter '*.csproj' |
        Select-Object -First 1

    dotnet restore $project.FullName

    if ($LASTEXITCODE -ne 0) {
        throw 'Fixture restore failed.'
    }

    $sourceBefore = Get-Hashes $fixture

    Write-Host "`n=== PIPELINE EXECUTION ==="

    & $pipeline -Project $project.FullName

    $analysis = Read-Report 'analysis.json'
    $references = Read-Report 'references.json'
    $calls = Read-Report 'calls.json'
    $accesses = Read-Report 'accesses.json'
    $pipelineResult = Read-Report 'PIPELINE_REPORT.json'

    $declarations = @($analysis.Declarations)

    Test-Check 'Pipeline' 'Pipeline status' (
        $pipelineResult.Status -eq 'PASS'
    )

    Test-Check 'Pipeline' 'Compiler errors absent' (
        @($analysis.Diagnostics |
            Where-Object Severity -eq 'Error').Count -eq 0
    )

    Test-Check 'Pipeline' 'Workspace diagnostics absent' (
        @($analysis.WorkspaceMessages).Count -eq 0
    )

    Write-Host "`n=== SEMANTIC IDENTITIES ==="

    Test-Check 'Identity' 'Declaration IDs populated' (
        @($declarations |
            Where-Object { !$_.SymbolId }).Count -eq 0
    )

    Test-Check 'Identity' 'Reference IDs populated' (
        @($references.References |
            Where-Object { !$_.TargetSymbolId }).Count -eq 0
    )

    $overloads = @(
        $declarations |
            Where-Object {
                $_.Kind -eq 'Method' -and
                $_.Name -eq 'Overload'
            }
    )

    Test-Check 'Identity' 'Two overload declarations' (
        $overloads.Count -eq 2
    )

    Test-Check 'Identity' 'Overload IDs distinct' (
        @($overloads.SymbolId |
            Sort-Object -Unique).Count -eq 2
    )

    $partials = @(
        $declarations |
            Where-Object {
                $_.Kind -eq 'NamedType' -and
                $_.Name -eq 'Program'
            }
    )

    Test-Check 'Identity' 'Partial declarations retained' (
        $partials.Count -eq 2
    )

    Test-Check 'Identity' 'Partial class shares identity' (
        @($partials.SymbolId |
            Sort-Object -Unique).Count -eq 1
    )

    $locals = @(
        $declarations |
            Where-Object {
                $_.Kind -eq 'Local' -and
                $_.Name -eq 'duplicate'
            }
    )

    Test-Check 'Identity' 'Same-name locals retained' (
        $locals.Count -eq 2
    )

    Test-Check 'Identity' 'Same-name locals have distinct IDs' (
        @($locals.SymbolId |
            Sort-Object -Unique).Count -eq 2
    )

    foreach ($local in $locals) {
        $linked = @(
            $references.References |
                Where-Object {
                    $_.TargetSymbolId -eq $local.SymbolId
                }
        )

        Test-Check 'References' (
            "Local reference resolution: line " +
            $local.StartLine
        ) ($linked.Count -eq 1)
    }

    Write-Host "`n=== CALL GRAPH ==="

    $callSites = @($calls.Calls)

    $overloadCalls = @(
        $callSites |
            Where-Object {
                $_.TargetId -in $overloads.SymbolId
            }
    )

    Test-Check 'Calls' 'Three overload invocation sites' (
        $overloadCalls.Count -eq 3
    )

    Test-Check 'Calls' 'Two distinct overload targets' (
        @($overloadCalls.TargetId |
            Sort-Object -Unique).Count -eq 2
    )

    $repeated = @(
        $overloadCalls |
            Group-Object TargetId |
            Where-Object Count -eq 2
    )

    Test-Check 'Calls' 'Repeated invocation sites retained' (
        $repeated.Count -eq 1
    )

    $recursive = @(
        $callSites |
            Where-Object {
                $_.CallerId -eq $_.TargetId
            }
    )

    Test-Check 'Calls' 'Recursive call detected' (
        $recursive.Count -eq 1
    )

    Test-Check 'Calls' 'No unresolved invocations' (
        $calls.UnresolvedInvocations -eq 0
    )

    Test-Check 'Calls' 'Invocation count consistent' (
        $calls.InvocationCount -eq $callSites.Count
    )

    Test-Check 'Calls' 'Relationship count consistent' (
        $calls.RelationshipCount -eq @(
            $callSites |
                Group-Object CallerId,TargetId
        ).Count
    )

    Write-Host "`n=== VARIABLE ACCESSES ==="

    $x = $declarations |
        Where-Object {
            $_.Name -eq 'x' -and
            $_.Kind -eq 'Local'
        } |
        Select-Object -First 1

    $xAccesses = @(
        $accesses.Accesses |
            Where-Object {
                $_.SymbolId -eq $x.SymbolId
            }
    )

    $expected = [ordered]@{
        Initialization = 1
        Read = 3
        Write = 1
        ReadWrite = 2
        RefArgument = 1
        OutArgument = 1
        InArgument = 1
    }

    foreach ($kind in $expected.Keys) {
        $actual = @(
            $xAccesses |
                Where-Object Access -eq $kind
        ).Count

        Test-Check 'Accesses' "$kind classification" (
            $actual -eq $expected[$kind]
        )
    }

    Test-Check 'Accesses' 'Ten total accesses to x' (
        $xAccesses.Count -eq 10
    )

    Test-Check 'Accesses' 'Conditional write detected' (
        @($accesses.Accesses |
            Where-Object { $_.Access -eq 'ReadConditionalWrite' }).Count -eq 1
    )

    Test-Check 'Accesses' 'Access IDs populated' (
        @($accesses.Accesses |
            Where-Object { !$_.SymbolId }).Count -eq 0
    )

    Write-Host "`n=== INDEX COMPLETENESS ==="

    $coverageLines = @(Get-Content "$fixture\Coverage.cs")
    function Coverage-Line([string]$text) {
        $matches = @(for ($i = 0; $i -lt $coverageLines.Count; $i++) {
            if ($coverageLines[$i].Contains($text)) { $i + 1 }
        })
        if ($matches.Count -ne 1) { throw "Ambiguous fixture marker: $text" }
        return $matches[0]
    }
    function Coverage-Symbol([string]$name, [string]$kind) {
        $found = @($declarations | Where-Object {
            $_.File -eq 'Coverage.cs' -and $_.Name -eq $name -and $_.Kind -eq $kind
        })
        if ($found.Count -ne 1) { return $null }
        return $found[0].SymbolId
    }
    $boxId = Coverage-Symbol 'CoverageBox' 'NamedType'
    $methodId = Coverage-Symbol 'CoverageId' 'Method'
    $enumId = Coverage-Symbol 'CoverageReady' 'Field'
    $genericLine = Coverage-Line 'explicitBox = new'
    $methodLine = Coverage-Line 'coverageA = CoverageId'
    Test-Check 'Completeness' 'Generic type references' (
        $boxId -and @($references.References | Where-Object {
            $_.File -eq 'Coverage.cs' -and $_.Line -eq $genericLine -and $_.TargetSymbolId -eq $boxId
        }).Count -eq 2
    )
    Test-Check 'Completeness' 'Generic method reference' (
        $methodId -and @($references.References | Where-Object {
            $_.File -eq 'Coverage.cs' -and $_.Line -eq $methodLine -and $_.TargetSymbolId -eq $methodId
        }).Count -eq 1
    )
    Test-Check 'Completeness' 'Generic method call' (
        $methodId -and @($callSites | Where-Object {
            $_.File -eq 'Coverage.cs' -and $_.Line -eq $methodLine -and $_.TargetId -eq $methodId
        }).Count -eq 1
    )
    foreach ($case in @(
        @{ Site = 'explicitBox = new'; Target = 'public CoverageBox(int value)'; Name = 'Explicit constructor' },
        @{ Site = 'implicitBox = new'; Target = 'public CoverageBox()'; Name = 'Target-typed constructor' },
        @{ Site = ': base(value)'; Target = 'public CoverageBase(int value)'; Name = 'Base initializer' },
        @{ Site = ': this(1)'; Target = 'public CoverageBox(int value)'; Name = 'This initializer' }
    )) {
        $line = Coverage-Line $case.Site
        $targetLine = Coverage-Line $case.Target
        $targets = @($declarations | Where-Object {
            $_.File -eq 'Coverage.cs' -and $_.Kind -eq 'Method' -and $_.StartLine -eq $targetLine
        })
        Test-Check 'Completeness' $case.Name (
            $targets.Count -eq 1 -and @($callSites | Where-Object {
                $_.File -eq 'Coverage.cs' -and $_.Line -eq $line -and
                $_.Dispatch -eq 'Constructor' -and $_.TargetId -eq $targets[0].SymbolId
            }).Count -eq 1
        )
    }
    foreach ($case in @(
        @{ Site = '(coverageA, coverageB) ='; Names = @('coverageA','coverageB') },
        @{ Site = '((coverageA, coverageB), coverageC) ='; Names = @('coverageA','coverageB','coverageC') }
    )) {
        $line = Coverage-Line $case.Site
        foreach ($name in $case.Names) {
            $id = Coverage-Symbol $name 'Local'
            $sites = @($accesses.Accesses | Where-Object {
                $_.File -eq 'Coverage.cs' -and $_.Line -eq $line -and $_.SymbolId -eq $id
            })
            Test-Check 'Completeness' "Deconstruction $line $name read/write" (
                $id -and $sites.Count -eq 2 -and
                @($sites | Where-Object Access -eq 'Write').Count -eq 1 -and
                @($sites | Where-Object Access -eq 'Read').Count -eq 1
            )
        }
    }
    $declLine = Coverage-Line 'var (coverageD, coverageE)'
    foreach ($name in @('coverageD','coverageE')) {
        $id = Coverage-Symbol $name 'Local'
        Test-Check 'Completeness' "Deconstruction declaration $name" ([bool]$id)
        Test-Check 'Completeness' "Deconstruction initialization $name" (
            $id -and @($accesses.Accesses | Where-Object {
                $_.File -eq 'Coverage.cs' -and $_.Line -eq $declLine -and
                $_.SymbolId -eq $id -and $_.Access -eq 'Initialization'
            }).Count -eq 1
        )
    }
    Test-Check 'Completeness' 'Enum member declaration and reference' (
        $enumId -and @($references.References | Where-Object TargetSymbolId -eq $enumId).Count -eq 1
    )
    $indexers = @($declarations | Where-Object { $_.File -eq 'Coverage.cs' -and $_.Kind -eq 'Property' })
    Test-Check 'Completeness' 'Indexer declaration' ($indexers.Count -eq 1)
    foreach ($case in @(@{ Kind = 'Read'; Count = 1 }, @{ Kind = 'Write'; Count = 2 })) {
        Test-Check 'Completeness' "Indexer $($case.Kind) accesses" (
            $indexers.Count -eq 1 -and @($accesses.Accesses | Where-Object {
                $_.SymbolId -eq $indexers[0].SymbolId -and $_.Access -eq $case.Kind
            }).Count -eq $case.Count
        )
    }

    Write-Host "`n=== BROWSER ARTIFACT ==="

    $html = [IO.File]::ReadAllText(
        (Join-Path $reports 'SOURCE_BROWSER.html')
    )

    foreach ($module in @(
        'dependency-graph-v07',
        'dependency-usability-v071',
        'variable-access-v06',
        'performance-v091',
        'performance-indexes-v091'
    )) {
        Test-Check 'Browser' "Module present: $module" (
            $html.Contains("id=`"$module`"")
        )
    }

    $match = [regex]::Match(
        $html,
        '(?s)<script id="dataset" type="application/json">(.*?)</script>'
    )

    Test-Check 'Browser' 'Embedded dataset exists' (
        $match.Success
    )

    if (!$match.Success) {
        throw 'Browser dataset missing.'
    }

    $embedded = $match.Groups[1].Value |
        ConvertFrom-Json

    foreach ($pair in @(
        @{ Name = 'declarations'; Expected = $declarations.Count },
        @{ Name = 'references'; Expected = @($references.References).Count },
        @{ Name = 'calls'; Expected = $callSites.Count },
        @{ Name = 'accesses'; Expected = @($accesses.Accesses).Count }
    )) {
        $name = $pair.Name

        Test-Check 'Browser' "Embedded $name count" (
            @($embedded.$name).Count -eq $pair.Expected
        )
    }

    Write-Host "`n=== REPRODUCIBILITY ==="

    $reportNames = @(
        'analysis.json',
        'references.json',
        'calls.json',
        'accesses.json',
        'relationships.json'
    )

    $firstRun = @{}

    foreach ($name in $reportNames) {
        $firstRun[$name] = (
            Get-FileHash (Join-Path $reports $name)
        ).Hash
    }

    & $pipeline -Project $project.FullName -SkipBuild

    foreach ($name in $reportNames) {
        $secondHash = (
            Get-FileHash (Join-Path $reports $name)
        ).Hash

        Test-Check 'Reproducibility' "$name reproducible" (
            $firstRun[$name] -eq $secondHash
        )
    }

    Write-Host "`n=== SOURCE INTEGRITY ==="

    Test-Check 'Integrity' 'Fixture source unchanged' (
        $sourceBefore -ceq (Get-Hashes $fixture)
    )

    Copy-Item $reports (
        Join-Path $destination 'FixtureReports'
    ) -Recurse

    if ($LaunchBrowser) {
        Start-Process (
            Join-Path $destination `
                'FixtureReports\SOURCE_BROWSER.html'
        )
    }
}
catch {
    $failure = $_.Exception.Message

    Test-Check 'Execution' $failure $false
}
finally {
    if ($backupReady) {
        if (Test-Path $reports) {
            Remove-Item $reports -Recurse -Force
        }

        if ($hadReports) {
            Copy-Item $backup $reports -Recurse
        }
    }

    if (!$KeepFixture -and !$failure -and
        @($results | Where-Object { !$_.Passed }).Count -eq 0) {

        if (Test-Path $fixture) {
            Remove-Item $fixture -Recurse -Force
        }
    }

    $timer.Stop()

    $passed = @($results |
        Where-Object Passed -eq $true).Count

    $failed = @($results |
        Where-Object Passed -eq $false).Count

    $summary = [ordered]@{
        Version = '1.0.0-rc4'
        Status = $(if ($failed -eq 0) {'PASS'} else {'FAIL'})
        Total = $results.Count
        Passed = $passed
        Failed = $failed
        ElapsedMilliseconds = $timer.ElapsedMilliseconds
        Fixture = $fixture
        Results = @($results.ToArray())
    }

    $summary |
        ConvertTo-Json -Depth 10 |
        Set-Content (
            Join-Path $destination 'REGRESSION_REPORT.json'
        ) -Encoding UTF8

    $results |
        Export-Csv (
            Join-Path $destination 'REGRESSION_RESULTS.csv'
        ) -NoTypeInformation

    Write-Host "`n=== REGRESSION SUMMARY ==="

    $results |
        Group-Object Category |
        ForEach-Object {
            [pscustomobject]@{
                Category = $_.Name
                Total = $_.Count
                Passed = @($_.Group |
                    Where-Object Passed -eq $true).Count
                Failed = @($_.Group |
                    Where-Object Passed -eq $false).Count
            }
        } | Format-Table -AutoSize

    Write-Host "Total tests: $($results.Count)"
    Write-Host "Passed: $passed"
    Write-Host "Failed: $failed"
    Write-Host "Elapsed: $($timer.ElapsedMilliseconds) ms"
    Write-Host "Results: $destination"
    Write-Host "Previous reports restored: $backupReady"

    Pop-Location

    if ($failed -gt 0) {
        throw 'REGRESSION SUITE: FAIL'
    }

    Write-Host "`nOVERALL: PASS" -ForegroundColor Green
}
