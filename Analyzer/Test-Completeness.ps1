[CmdletBinding()]
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../tests/Completeness/Completeness.csproj'
$source = Get-Content (Join-Path $PSScriptRoot '../tests/Completeness/Program.cs')
$reports = Join-Path $PSScriptRoot 'Reports'

dotnet restore $project
if ($LASTEXITCODE -ne 0) { throw 'Fixture restore failed.' }

& (Join-Path $PSScriptRoot 'Analyze.ps1') -Project $project -SkipBuild:$SkipBuild

function Read-Report([string]$Name) {
    Get-Content (Join-Path $reports $Name) -Raw | ConvertFrom-Json
}

$declarations = @((Read-Report 'analysis.json').Declarations)
$calls = @((Read-Report 'calls.json').Calls | Where-Object File -eq 'Program.cs')
$accesses = @((Read-Report 'accesses.json').Accesses | Where-Object File -eq 'Program.cs')
$script:failed = 0
$script:total = 0

# Line numbers are looked up from source text so fixture edits do not break tests.
function Find-Line([string]$Text) {
    $found = @(0..($source.Count - 1) | Where-Object { $source[$_].Contains($Text) })
    if ($found.Count -ne 1) { throw "Fixture text must occur once: $Text" }
    $found[0] + 1
}

function Test-Count([string]$Name, [int]$Expected, [object[]]$Actual) {
    $script:total++
    $count = @($Actual | Where-Object { $null -ne $_ }).Count
    if ($count -eq $Expected) {
        Write-Host "$Name : PASS" -ForegroundColor Green
    }
    else {
        $script:failed++
        Write-Host "$Name : FAIL (expected $Expected, found $count)" -ForegroundColor Red
    }
}

function Test-Call([string]$Name, [int]$Expected, [string]$Text, [string]$Dispatch) {
    $line = Find-Line $Text
    Test-Count $Name $Expected @($calls | Where-Object {
        $_.Line -eq $line -and $_.Dispatch -eq $Dispatch })
}

function Test-Access([string]$Name, [int]$Expected, [string]$Text, [string]$Symbol, [string]$Access) {
    $line = Find-Line $Text
    Test-Count $Name $Expected @($accesses | Where-Object {
        $_.Line -eq $line -and $_.Access -eq $Access -and
        ($_.Symbol -split '[. ]')[-1] -eq $Symbol })
}

Write-Host "`n=== COMPLETENESS ==="

# Declarations
Test-Count 'Method parameter declared' 1 @($declarations | Where-Object {
    $_.Kind -eq 'Parameter' -and $_.Name -eq 'input' })
Test-Count 'Type parameter declared' 1 @($declarations | Where-Object {
    $_.Kind -eq 'TypeParameter' -and $_.Name -eq 'T' })
Test-Count 'Positional record property declared' 1 @($declarations | Where-Object {
    $_.Kind -eq 'Property' -and $_.Name -eq 'Value' })
Test-Count 'Primary constructor declared' 1 @($declarations | Where-Object {
    $_.Kind -eq 'Method' -and $_.Name -eq '.ctor' -and
    $_.ContainingType -like '*.Number' })
$ids = @($declarations.SymbolId)
Test-Count 'Every accessed parameter has a declaration' 0 @($accesses | Where-Object {
    $_.SymbolKind -eq 'Parameter' -and $_.SymbolId -notin $ids })

# Calls
Test-Call 'User-defined operator' 1 'Number result = first + second;' 'Operator'
Test-Call 'Implicit conversion' 1 'Number first = input;' 'ImplicitConversion'
Test-Call 'Explicit conversion' 1 'int converted = (int)result;' 'ExplicitConversion'
Test-Call 'Chained operators stay distinct' 2 '=> a + b + c;' 'Operator'
Test-Call 'Compound assignment operator' 1 'total += 5;' 'Operator'
Test-Call 'Compound assignment operand conversion' 1 'total += 5;' 'ImplicitConversion'
Test-Call 'Field initializer conversion' 1 'Number Field = 7;' 'ImplicitConversion'
Test-Call 'Built-in operator is not a call' 0 'int BuiltIn(' 'Operator'
Test-Count 'No duplicate call sites' 0 @($calls |
    Group-Object TargetId,Line,Column,Dispatch | Where-Object Count -gt 1)

# Accesses
Test-Access 'Event subscription' 1 'Changed += handler;' 'Changed' 'EventSubscribe'
Test-Access 'Event removal' 1 'Changed -= handler;' 'Changed' 'EventUnsubscribe'
Test-Access 'Event raise reads the event' 1 'Changed?.Invoke();' 'Changed' 'Read'
Test-Access 'Array element write' 1 'values[0] = input;' 'values' 'ElementWrite'
Test-Access 'Array element increment' 1 'values[1]++;' 'values' 'ElementReadWrite'
Test-Access 'Array element is not a reference write' 0 'values[0] = input;' 'values' 'Write'
Test-Access 'Array element compound assignment' 1 'grid[0] += 1;' 'grid' 'ElementReadWrite'
Test-Access 'Jagged array element write' 1 'jagged[0][1] = 2;' 'jagged' 'ElementWrite'
Test-Access 'Array element passed by ref' 1 'ref grid[1]' 'grid' 'ElementRefArgument'
Test-Access 'Deconstruction into elements' 2 '(grid[0], grid[1]) =' 'grid' 'ElementWrite'
Test-Access 'Array reference write' 1 'grid = [];' 'grid' 'Write'

# Anonymous functions: lexical ownership is separate from calls.
$outer = @($declarations | Where-Object Name -eq 'Outer')
$sink = @($declarations | Where-Object Name -eq 'Sink')
$anonymous = @($declarations | Where-Object {
    $_.MethodKind -eq 'AnonymousFunction' -and $_.ContainingType -like '*AnonymousCases' })
Test-Count 'Anonymous declarations' 6 $anonymous
Test-Count 'Distinct anonymous identities' 6 @($anonymous.SymbolId | Sort-Object -Unique)
Test-Count 'Direct lexical children' 5 @($anonymous | Where-Object ContainingSymbolId -eq $outer[0].SymbolId)
Test-Count 'Nested lexical child' 1 @($anonymous | Where-Object ContainingSymbolId -in $anonymous.SymbolId)
Test-Count 'Sink calls attributed to anonymous functions' 5 @($calls | Where-Object {
    $_.TargetId -eq $sink[0].SymbolId -and $_.CallerId -in $anonymous.SymbolId })
Test-Count 'No false direct outer-to-sink call' 0 @($calls | Where-Object {
    $_.TargetId -eq $sink[0].SymbolId -and $_.CallerId -eq $outer[0].SymbolId })
Test-Count 'Same-line lambdas remain distinct' 2 @($anonymous | Where-Object StartLine -eq (Find-Line 'Action pairA ='))
Test-Count 'No synthetic containment calls' 0 @($calls | Where-Object TargetId -in $anonymous.SymbolId)

# Identities: only partial declarations may share one, and this fixture has none.
Test-Count 'No declarations share an identity' 0 @($declarations |
    Group-Object SymbolId | Where-Object Count -gt 1)
$properties = @($declarations | Where-Object Name -in 'Automatic', 'Computed')
Test-Count 'Property lambdas belong to their property' 2 @($declarations | Where-Object {
    $_.MethodKind -eq 'AnonymousFunction' -and $_.ContainingSymbolId -in $properties.SymbolId })
$same = @($declarations | Where-Object Name -eq 'Same')
Test-Count 'Same-named local functions keep separate callers' 2 @($calls |
    Where-Object TargetId -in $same.SymbolId | Group-Object TargetId)

# Implementations, overrides and possible dispatch targets.
$links = Read-Report 'relationships.json'

function Test-Link([string]$Name, [int]$Expected, [string]$Kind, [string]$Source, [string]$Target) {
    $matched = @($links.Relationships | Where-Object {
        $_.Kind -eq $Kind -and
        $_.Source.Replace('CompletenessAudit.', '') -like $Source -and
        $_.Target.Replace('CompletenessAudit.', '') -like $Target })
    Test-Count $Name $Expected $matched
}

function Test-Dispatch([string]$Name, [string]$Caller, [string[]]$Expected) {
    $script:total++
    $actual = @($links.PossibleTargets | Where-Object {
        $_.Caller -like "*Dispatch.$Caller*" } | ForEach-Object {
        $_.Target.Replace('CompletenessAudit.', '') } | Sort-Object) -join '; '
    $wanted = @($Expected | Sort-Object) -join '; '
    if ($actual -ceq $wanted) {
        Write-Host "$Name : PASS" -ForegroundColor Green
    }
    else {
        $script:failed++
        Write-Host "$Name : FAIL (expected '$wanted', found '$actual')" -ForegroundColor Red
    }
}

Test-Link 'Implicit method implementation' 1 'Implements' 'ImplicitWorker.Work()' 'IWorker.Work()'
Test-Link 'Explicit method implementation' 1 'Implements' 'ExplicitWorker.*Work()' 'IWorker.Work()'
Test-Link 'Property implementations' 2 'Implements' '*Worker.*Rate' 'IWorker.Rate'
Test-Link 'Indexer implementations' 2 'Implements' '*Worker.*this*' 'IWorker.this*'
Test-Link 'Event implementations' 2 'Implements' '*Worker.*Finished' 'IWorker.Finished'
Test-Link 'Inherited member implements two interfaces' 2 'Implements' 'StartBase.Start()' 'I*.Start()'
Test-Count 'Inherited implementation names the implementing type' 2 @($links.Relationships |
    Where-Object { $_.Source -like '*StartBase.Start()' -and $_.Through -like '*Starter' })
Test-Link 'Generic interface implementations' 3 'Implements' '*Handler*.Handle(*' 'IHandler<TMessage>.Handle(TMessage)'
Test-Link 'Record property implementation' 1 'Implements' 'Tagged.Tag' 'IHasTag.Tag'
Test-Link 'Default interface member override' 1 'Implements' 'LoudGreeter.Greet()' 'IGreeter.Greet()'
Test-Link 'Abstract override' 1 'Overrides' 'Square.Draw()' 'Shape.Draw()'
Test-Link 'Virtual override' 1 'Overrides' 'Square.Move()' 'Shape.Move()'
Test-Link 'Property override' 1 'Overrides' 'Square.Sides' 'Shape.Sides'
Test-Link 'Second-level override targets its direct base' 1 'Overrides' 'Tile.Move()' 'Square.Move()'
Test-Link 'Override chain is not flattened' 0 'Overrides' 'Tile.Move()' 'Shape.Move()'
Test-Link 'Hidden method is not an override' 0 '*' 'Tile.Draw()' '*'
Test-Count 'No duplicate relationships' 0 @($links.Relationships |
    Group-Object Kind,SourceId,TargetId | Where-Object Count -gt 1)
Test-Count 'Source relationship members are declared' 0 @($links.Relationships |
    Where-Object { $_.SourceId -notin $declarations.SymbolId })

Test-Dispatch 'Interface dispatch' 'ThroughInterface(' @('ImplicitWorker.Work()', 'ExplicitWorker.IWorker.Work()')
Test-Dispatch 'Inherited interface dispatch' 'ThroughInherited(' 'StartBase.Start()'
Test-Dispatch 'Closed generic dispatch excludes other arguments' 'ThroughClosed(' @('TextHandler.Handle(string)', 'AnyHandler<TMessage>.Handle(TMessage)')
Test-Dispatch 'Open generic dispatch keeps every handler' 'ThroughOpen<' @('TextHandler.Handle(string)', 'IntHandler.Handle(int)', 'AnyHandler<TMessage>.Handle(TMessage)')
Test-Dispatch 'Abstract dispatch excludes hidden method' 'ThroughAbstract(' 'Square.Draw()'
Test-Dispatch 'Virtual dispatch reaches every level' 'ThroughVirtual(' @('Square.Move()', 'Tile.Move()')
Test-Dispatch 'Receiver type narrows dispatch' 'ThroughNarrow(' 'Tile.Move()'
Test-Dispatch 'Sealed receiver has no other target' 'ThroughSealed(' @()
Test-Dispatch 'Default interface dispatch' 'ThroughDefault(' 'LoudGreeter.Greet()'
Test-Count 'Base call has no possible target' 0 @($links.PossibleTargets |
    Where-Object Caller -like '*Tile.Move()')
Test-Count 'Possible targets are not recorded as calls' 0 @($calls |
    Where-Object { $_.Target -like '*Worker.IWorker.Work()' -or $_.Target -like '*TextHandler.Handle*' })

# Entry-bound locals: declaration, initialization, references and ownership.
$entryReferences = @((Read-Report 'references.json').References)
foreach ($case in @(
    @{ Name = 'iteration'; Header = 'foreach (var iteration in items) // first scope'; Read = 'sum += iteration;'; Owner = 'Run' },
    @{ Name = 'iteration'; Header = '// second scope'; Read = 'sum -= iteration;'; Owner = 'Run' },
    @{ Name = 'leftEntry'; Header = 'foreach (var (leftEntry, rightEntry)'; Read = 'sum += leftEntry + rightEntry;'; Owner = 'Run' },
    @{ Name = 'rightEntry'; Header = 'foreach (var (leftEntry, rightEntry)'; Read = 'sum += leftEntry + rightEntry;'; Owner = 'Run' },
    @{ Name = 'caughtEntry'; Header = 'catch (InvalidOperationException caughtEntry)'; Read = 'sum += caughtEntry.Message.Length;'; Owner = 'Run' },
    @{ Name = 'asyncEntry'; Header = 'await foreach (var asyncEntry'; Read = 'sum += asyncEntry;'; Owner = 'AsyncRun' }
)) {
    $header = Find-Line $case.Header
    $read = Find-Line $case.Read
    $label = "$($case.Name) at line $header"
    $decl = @($declarations | Where-Object {
        $_.Kind -eq 'Local' -and $_.Name -eq $case.Name -and $_.StartLine -eq $header })
    Test-Count "$label declaration" 1 $decl
    $entryId = @($decl.SymbolId)
    Test-Count "$label initialization" 1 @($accesses | Where-Object {
        $_.SymbolId -in $entryId -and $_.Access -eq 'Initialization' -and $_.Line -eq $header })
    Test-Count "$label read" 1 @($accesses | Where-Object {
        $_.SymbolId -in $entryId -and $_.Access -eq 'Read' -and $_.Line -eq $read })
    Test-Count "$label reference" 1 @($entryReferences | Where-Object {
        $_.TargetSymbolId -in $entryId -and $_.Line -eq $read -and $_.File -eq 'Program.cs' })
    $owner = @($declarations | Where-Object {
        $_.ContainingType -like '*EntryLocals' -and $_.Name -eq $case.Owner })
    Test-Count "$label owner" 1 @($decl | Where-Object { $_.ContainingSymbolId -in $owner.SymbolId })
}
$iterationIds = @($declarations | Where-Object Name -eq 'iteration' | Select-Object -ExpandProperty SymbolId -Unique)
Test-Count 'Iteration scopes have distinct identities' 2 $iterationIds
Test-Access 'Exception filter reads exception variable' 1 'catch (InvalidOperationException caughtEntry)' 'caughtEntry' 'Read'

Write-Host "`nTotal tests: $script:total"
Write-Host "Failed: $script:failed"

if ($script:failed -gt 0) { throw "$script:failed completeness checks failed." }
