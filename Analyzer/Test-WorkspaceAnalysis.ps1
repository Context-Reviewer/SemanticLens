param([switch]$SkipBuild, [switch]$Explore)
$ErrorActionPreference = 'Stop'
$analyzer = Join-Path $PSScriptRoot 'SemanticLens.Analyzer.csproj'
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/SemanticLens.Analyzer.dll'
if (!$SkipBuild) {
    & dotnet build $analyzer -c Release | Out-Host
    if ($LASTEXITCODE) { throw 'Analyzer build failed.' }
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('SemanticLens-workspace-' + [guid]::NewGuid())
$work = Join-Path $root 'work'
$script:count = 0

function Assert-Check($condition, $name) {
    $script:count++
    if (!$condition) { throw "FAIL: $name" }
    Write-Host "$name : PASS"
}
function Set-Project($name, $framework, $references, $source, $properties = '') {
    $directory = Join-Path $work $name
    New-Item -ItemType Directory $directory -Force | Out-Null
    $target = $framework.Contains(';') ? "<TargetFrameworks>$framework</TargetFrameworks>" : "<TargetFramework>$framework</TargetFramework>"
    $items = ($references | ForEach-Object { "<ProjectReference Include=`"../$($_.Split('|')[0])/$($_.Split('|')[0]).csproj`" $($_.Split('|')[1]) />" }) -join ''
    Set-Content (Join-Path $directory "$name.csproj") "<Project Sdk=`"Microsoft.NET.Sdk`"><PropertyGroup>$target$properties</PropertyGroup><ItemGroup>$items</ItemGroup></Project>"
    Set-Content (Join-Path $directory 'Code.cs') $source
}
function Set-Solution($name, $projects) {
    Set-Content (Join-Path $work "$name.slnx") ('<Solution>' + (($projects | ForEach-Object { "<Project Path=`"$_/$_.csproj`" />" }) -join '') + '</Solution>')
}
function Invoke-Analysis($directory, $solution, $name, $expected) {
    $path = Join-Path $directory "$solution.slnx"
    & dotnet restore $path | Out-Null
    if ($LASTEXITCODE) { throw "Restore failed: $solution" }
    & dotnet $dll analyze-workspace $path (Join-Path $root $name) Release | Out-Host
    Assert-Check ($LASTEXITCODE -eq $expected) "$name exit code"
    Get-Content (Join-Path $root "$name/semantics.json") -Raw | ConvertFrom-Json
}
# Finds workspace entities by project folder and signature.
function Get-Entities($model, $project, $signature) {
    $id = ($model.Projects | Where-Object Path -eq "$project/$project.csproj").Id
    @(for ($i = 0; $i -lt $model.Entities.Count; $i++) {
        if ($model.Entities[$i].ProjectId -eq $id -and $model.Entities[$i].Signature -eq $signature) { $i }
    })
}
function Get-Relations($model, $kind, $source, $target) {
    @($model.Relations | Where-Object { $_.Kind -eq $kind -and $_.Source -in $source -and $_.Target -in $target })
}
function Get-VariantNames($model, $positions) {
    @($positions | ForEach-Object {
        $variant = $model.Variants[$_]
        $path = ($model.Projects | Where-Object Id -eq $variant.ProjectId).Path
        "$($path.Split('/')[0]) $($variant.TargetFramework)"
    }) -join ','
}
# "Signature=evidence" for each possible destination of the calls from one method.
function Get-Candidates($model, $relations) {
    @($relations | Where-Object { $null -ne $_.DispatchSet } | ForEach-Object { $model.DispatchSets[$_.DispatchSet].Candidates } |
        ForEach-Object { "$($model.Entities[$_.Target].Signature)=$($_.Evidence)" } | Sort-Object -Unique) -join ','
}

try {
    New-Item -ItemType Directory $work -Force | Out-Null
    # net10.0-windows is a second framework that needs no extra packages.
    Set-Content (Join-Path $work 'Directory.Build.props') ('<Project><PropertyGroup><EnableWindowsTargeting>true</EnableWindowsTargeting>' +
        '<DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads><UseAppHost>false</UseAppHost></PropertyGroup></Project>')

    Set-Project 'Core' 'net10.0;net10.0-windows' @() @'
namespace Core;
public interface IExtra { int Value { get; } }
public partial class Chain { public Chain Next() => this; }
public partial class Chain { public int Count => 0; }
public static class Ambiguity
{
    public static void Choose(string x) { }
    public static void Choose(System.Uri x) { }
}
public interface IService { void Go(); }
public interface IHandler<T> { void Handle(T message); }
public class Widget { public virtual void Draw() { } public void Plain() { } }
public static class Runner
{
    public static void Run(IService service) => service.Go();
    public static void Paint(Widget widget) => widget.Draw();
    public static void Send<T>(IHandler<T> handler, T message) => handler.Handle(message);
#if WINDOWS
    public static void OnlyWindows() { }
#endif
}
'@
    Set-Project 'Modes' 'net10.0' @() @'
namespace Modes;
public static class Mode
{
    public static void Always() { }
#if DEBUG
    public static void OnlyDebug() { }
#endif
}
'@
    Set-Project 'Plugin' 'net10.0' @('Core', 'Modes|AdditionalProperties="Configuration=Debug"') @'
namespace Plugin;
public class Child : Service { }
public class Explicit : Core.IExtra { int Core.IExtra.Value => 42; }
public class Service : Core.IService { public void Go() => Modes.Mode.OnlyDebug(); }
public static class Caller { public static void Use(Core.IService service) => service.Go(); }
public class Round : Core.Widget { public override void Draw() => Plain(); }
public class TextHandler : Core.IHandler<string> { public void Handle(string message) { } }
public class AnyHandler<T> : Core.IHandler<T> { public void Handle(T message) { } }
'@
    Set-Project 'WinPlugin' 'net10.0-windows' @('Core') @'
namespace WinPlugin;
public class Service : Core.IService { public void Go() { } }
'@
    # Implements a contract, but no project references it.
    Set-Project 'Loose' 'net10.0' @('Core') @'
namespace Loose;
public class Service : Core.IService { public void Go() { } }
'@
    Set-Project 'App' 'net10.0-windows' @('Plugin', 'WinPlugin', 'Modes') @'
namespace App;
public class Message { }
public static class Entry
{
    public static void Main()
    {
        Core.Runner.Run(new Plugin.Service());
        Core.Runner.OnlyWindows();
        Modes.Mode.Always();
        System.Console.WriteLine();
        var chain = new Core.Chain().Next().Next();
        _ = chain.Count;
        _ = nameof(Core.Chain);
        _ = nameof(Core.Chain.Next);
    }
    public static void Closed(Core.IHandler<string> handler) => handler.Handle("x");
    public static void Private(Core.IHandler<Message> handler) => handler.Handle(new Message());
}
'@
    foreach ($twin in @('TwinA', 'TwinB')) {
        Set-Project $twin 'net10.0' @() 'namespace Twin; public class Thing { public void Do() { Do(); } }' '<AssemblyName>Twin</AssemblyName>'
    }
    foreach ($file in 'First', 'Second') {
        Set-Content (Join-Path $work "Plugin/$file.cs") 'file class Local { public void Run() { Run(); } }'
    }
    Set-Solution 'Main' @('App', 'Core', 'Loose', 'Modes', 'Plugin', 'WinPlugin', 'TwinA', 'TwinB')
    $model = Invoke-Analysis $work 'Main' 'main' 0

    Assert-Check ($model.Status -eq 'complete' -and @($model.Variants | Where-Object Errors -ne 0).Count -eq 0) 'Every variant compiles'
    Assert-Check (@($model.Entities.Id | Select-Object -Unique).Count -eq $model.Entities.Count) 'Entity identities are unique'

    # Calls and origins
    $main = Get-Entities $model 'App' 'App.Entry.Main()'
    $run = Get-Entities $model 'Core' 'Core.Runner.Run(Core.IService)'
    Assert-Check ((Get-Relations $model 'Calls' $main $run).Count -eq 1) 'Call resolves to the declaring project'
    Assert-Check ($run.Count -eq 1 -and $model.Entities[$run[0]].Declarations.Count -eq 1) 'One entity for a project with two frameworks'
    Assert-Check ((Get-VariantNames $model $model.Entities[$run[0]].Declarations[0].Variants) -eq 'Core net10.0,Core net10.0-windows') 'Declaration lists its frameworks'
    $console = @($model.Relations | Where-Object { $_.Kind -eq 'Calls' -and $_.Source -in $main -and $model.Entities[$_.Target].Origin -eq 'external' })
    Assert-Check ($console.Count -eq 1 -and $model.Entities[$console[0].Target].Assembly -eq 'System.Console') 'External call is distinguished'

    # Frameworks and configurations
    $windows = Get-Entities $model 'Core' 'Core.Runner.OnlyWindows()'
    Assert-Check ((Get-VariantNames $model $model.Entities[$windows[0]].Declarations[0].Variants) -eq 'Core net10.0-windows') 'Framework-specific member'
    Assert-Check ((Get-Relations $model 'Calls' $main $windows).Count -eq 1) 'Call binds to the consumer''s framework'
    $debug = Get-Entities $model 'Modes' 'Modes.Mode.OnlyDebug()'
    $service = Get-Entities $model 'Plugin' 'Plugin.Service.Go()'
    Assert-Check ((Get-Relations $model 'Calls' $service $debug).Count -eq 1) 'Call binds to the referenced configuration'
    Assert-Check ($model.Entities[$debug[0]].Declarations[0].Variants.Count -eq 1 -and
        $model.Entities[(Get-Entities $model 'Modes' 'Modes.Mode.Always()')[0]].Declarations[0].Variants.Count -eq 2) 'Configurations share entities without merging differences'

    # Implementations, overrides and dispatch
    $go = Get-Entities $model 'Core' 'Core.IService.Go()'
    $draw = Get-Entities $model 'Core' 'Core.Widget.Draw()'
    $round = Get-Entities $model 'Plugin' 'Plugin.Round.Draw()'
    Assert-Check ((Get-Relations $model 'Implements' $service $go).Count -eq 1) 'Implementation across projects'
    Assert-Check ((Get-Relations $model 'Overrides' $round $draw).Count -eq 1) 'Override across projects'
    $calls = Get-Relations $model 'Calls' $run $go
    $onWindows = @($calls | Where-Object { (Get-VariantNames $model $_.Variants) -eq 'Core net10.0-windows' })
    $elsewhere = @($calls | Where-Object { (Get-VariantNames $model $_.Variants) -eq 'Core net10.0' })
    Assert-Check ((Get-Candidates $model $onWindows) -eq 'Plugin.Service.Go()=shared-host,WinPlugin.Service.Go()=shared-host') 'Dispatch through a shared host'
    Assert-Check ((Get-Candidates $model $elsewhere) -eq 'Loose.Service.Go()=shared-host,Plugin.Service.Go()=shared-host') 'Frameworks that cannot run together are excluded'
    $use = Get-Entities $model 'Plugin' 'Plugin.Caller.Use(Core.IService)'
    Assert-Check ((Get-Candidates $model (Get-Relations $model 'Calls' $use $go)) -eq
        'Loose.Service.Go()=no-shared-host,Plugin.Service.Go()=shared-host,WinPlugin.Service.Go()=shared-host') 'Dispatch without a host is labeled'
    $paint = Get-Entities $model 'Core' 'Core.Runner.Paint(Core.Widget)'
    Assert-Check ((Get-Candidates $model (Get-Relations $model 'Calls' $paint $draw)) -eq 'Plugin.Round.Draw()=shared-host') 'Virtual dispatch across projects'
    $handle = Get-Entities $model 'Core' 'Core.IHandler<T>.Handle(T)'
    $closed = Get-Entities $model 'App' 'App.Entry.Closed(Core.IHandler<string>)'
    $private = Get-Entities $model 'App' 'App.Entry.Private(Core.IHandler<App.Message>)'
    $send = Get-Entities $model 'Core' 'Core.Runner.Send<T>(Core.IHandler<T>, T)'
    $both = 'Plugin.AnyHandler<T>.Handle(T)=shared-host,Plugin.TextHandler.Handle(string)=shared-host'
    Assert-Check ((Get-Candidates $model (Get-Relations $model 'Calls' $closed $handle)) -eq $both) 'Closed generic dispatch'
    Assert-Check ((Get-Candidates $model (Get-Relations $model 'Calls' $private $handle)) -eq 'Plugin.AnyHandler<T>.Handle(T)=shared-host') 'Type unknown to the candidate excludes closed handlers'
    Assert-Check ((Get-Candidates $model (Get-Relations $model 'Calls' $send $handle)) -eq $both) 'Open generic dispatch'

    Assert-Check ($model.Provider -eq 'roslyn' -and $model.BindingIssues.Count -eq 0) 'No spurious failures including nameof'
    Assert-Check ($model.Entities[$console[0].Target].ExternalIdentity -like 'System.Console, Version=*PublicKeyToken=*') 'Full external assembly identity'
    $chain = Get-Entities $model 'Core' 'Core.Chain'
    $next = Get-Entities $model 'Core' 'Core.Chain.Next()'
    $prop = Get-Entities $model 'Core' 'Core.Chain.Count'
    Assert-Check ($chain.Count -eq 1 -and $model.Entities[$chain[0]].Declarations.Count -eq 2) 'Partial type retains both locations'
    Assert-Check ((Get-Relations $model 'Calls' $main $next).Count -eq 2) 'Chained calls retain both sites'
    Assert-Check ((Get-Relations $model 'References' $main $next).Count -eq 3) 'Cross-project method references including nameof'
    Assert-Check ((Get-Relations $model 'Accesses' $main $prop).Count -eq 1) 'Cross-project property read'
    $seen = [Collections.Generic.HashSet[string]]::new()
    foreach ($r in $model.Relations) {
        $key = $r.Kind,$r.Source,$r.Target,$r.Detail,$r.File,$r.Line,$r.Column,$r.DispatchSet -join '|'
        if (!$seen.Add($key)) { throw "Repeated relation: $key" }
        if (!$r.File -or $r.Line -lt 1 -or $r.Column -lt 1 -or
            ($r.Evidence.Variant -join ',') -ne ($r.Variants -join ',')) { throw "Missing evidence: $key" }
        foreach ($proof in $r.Evidence) {
            $owner = $model.Entities[$r.Target].ProjectId
            if ($proof.Status -ne 'confirmed' -or !$proof.Basis -or
                ($owner -and ($null -eq $proof.TargetVariant -or $model.Variants[$proof.TargetVariant].ProjectId -ne $owner))) {
                throw "Invalid evidence: $key"
            }
        }
    }
    Assert-Check ($seen.Count -eq $model.Summary.Relations) 'Distinct relationships with variant-specific evidence'
    $extra = Get-Entities $model 'Core' 'Core.IExtra.Value'
    Assert-Check (@($model.Relations | Where-Object { $_.Kind -eq 'Implements' -and $_.Target -in $extra }).Count -eq 1) 'Explicit interface property implementation'
    $candidates = $model.DispatchSets[$onWindows[0].DispatchSet].Candidates
    Assert-Check (@($candidates | Where-Object { $_.Status -eq 'inferred' -and $_.Witnesses[0].HostVariants.Count -gt 0 }).Count -eq 2) 'Dispatch witnesses identify hosts'

    # Same assembly name and same type names, different projects
    $a = Get-Entities $model 'TwinA' 'Twin.Thing.Do()'
    $b = Get-Entities $model 'TwinB' 'Twin.Thing.Do()'
    Assert-Check ($a.Count -eq 1 -and $b.Count -eq 1 -and $a[0] -ne $b[0]) 'Same-named assemblies stay separate'
    Assert-Check ((Get-Relations $model 'Calls' $a $a).Count -eq 1 -and (Get-Relations $model 'Calls' $a $b).Count -eq 0) 'Same-named members do not cross'

    Assert-Check ((Get-Entities $model 'Plugin' 'Local.Run()').Count -eq 2) 'Same-named file-local symbols are distinct'
    foreach ($local in (Get-Entities $model 'Plugin' 'Local.Run()')) {
        Assert-Check ((Get-Relations $model 'Calls' $local $local).Count -eq 1) 'File-local method binds to its own declaration'
    }

    # App reaches Core only through Plugin, which uses Core's other framework.
    Set-Project 'Indirect' 'net10.0-windows' @('Plugin') 'public static class Start { public static void Go() => Core.Runner.OnlyWindows(); }'
    Set-Solution 'Indirect' @('Indirect')
    $indirect = Invoke-Analysis $work 'Indirect' 'indirect' 0
    Assert-Check (@($indirect.Variants | Where-Object { $_.Reason -eq 'transitive' -and $_.TargetFramework -eq 'net10.0-windows' }).Count -eq 1) 'Indirect reference uses its own nearest framework'

    # Results do not depend on the run or the location.
    $moved = Join-Path $root 'moved-work'
    New-Item -ItemType Directory $moved | Out-Null
    Get-ChildItem $work | Copy-Item -Destination $moved -Recurse
    Get-ChildItem $moved -Directory -Recurse -Include obj, bin | Remove-Item -Recurse -Force
    $null = Invoke-Analysis $moved 'Main' 'moved' 0
    Assert-Check ((Get-FileHash (Join-Path $root 'main/semantics.json')).Hash -eq (Get-FileHash (Join-Path $root 'moved/semantics.json')).Hash) 'Output is independent of location'

    Set-Project 'Broken' 'net10.0' @('Core') @'
class Broken {
    Missing value;
    void Run() {
        Core.Ambiguity.Choose(null);
        Core.Ambiguity.Choose(42);
        Core.Runner.MissingCall();
    }
}
'@
    Set-Solution 'Broken' @('Broken', 'TwinA')
    $broken = Invoke-Analysis $work 'Broken' 'broken' 2
    Assert-Check ($broken.Status -eq 'incomplete' -and ($broken.Variants.Status -join ',') -eq 'incomplete,analyzed,analyzed') 'Compile errors are reported per project'

    $ambiguous = @($broken.BindingIssues | Where-Object { $_.Kind -eq 'Calls' -and $_.Status -eq 'ambiguous' })
    Assert-Check ($ambiguous.Count -eq 1 -and $ambiguous[0].Candidates.Count -eq 2 -and $ambiguous[0].Line -eq 4) 'Ambiguous call includes both overloads and location'
    Assert-Check (@($broken.BindingIssues | Where-Object { $_.Kind -eq 'Calls' -and $_.Status -eq 'unresolved' -and $_.Line -eq 5 }).Count -eq 1) 'Inapplicable overloads are not ambiguous'
    Assert-Check (@($broken.BindingIssues | Where-Object { $_.Kind -eq 'References' -and $_.Text -eq 'Missing' -and $_.File -eq 'Broken/Code.cs' }).Count -eq 1) 'Unresolved type records source evidence'
    Assert-Check (@($broken.Relations | Where-Object { $_.Kind -eq 'Calls' -and $_.File -eq 'Broken/Code.cs' }).Count -eq 0) 'Failed bindings never become confirmed calls'
    Assert-Check ($broken.BindingIssues.Count -eq $broken.Summary.UnresolvedNames + $broken.Summary.UnresolvedCalls) 'Binding failure totals reconcile'

    Set-Project 'Mapped' 'net10.0' @('Modes') 'class User { void Run() => Modes.Mode.OnlyDebug(); }'
    Set-Content (Join-Path $work 'Mapped.slnx') @'
<Solution>
  <Configurations><BuildType Name="Debug" /><BuildType Name="Release" /><Platform Name="Any CPU" /></Configurations>
  <Project Path="Mapped/Mapped.csproj" />
  <Project Path="Modes/Modes.csproj"><BuildType Solution="Release|*" Project="Debug" /></Project>
</Solution>
'@
    $mapped = Invoke-Analysis $work 'Mapped' 'mapped' 0
    $binding = Get-Relations $mapped 'Calls' (Get-Entities $mapped 'Mapped' 'User.Run()') (Get-Entities $mapped 'Modes' 'Modes.Mode.OnlyDebug()')
    Assert-Check ($binding.Count -eq 1 -and $mapped.Variants[$binding[0].Evidence[0].TargetVariant].AssemblyIdentity -like 'Modes,*') 'Solution mapping binds Release caller to Debug library'

    Set-Project 'Conflict' 'net10.0' @('Modes', 'Modes|AdditionalProperties="Configuration=Debug"') 'class User { void Run() => Modes.Mode.Always(); }'
    Set-Solution 'Conflict' @('Conflict', 'Modes')
    $conflict = Invoke-Analysis $work 'Conflict' 'conflict' 2
    Assert-Check ($conflict.Variants[0].Status -eq 'not-loaded' -and $conflict.Variants[0].Problems[0] -like 'Ambiguous reference*') 'Conflicting evaluations are never chosen arbitrarily'
    Assert-Check (@($conflict.Relations | Where-Object File -eq 'Conflict/Code.cs').Count -eq 0) 'Ambiguous project contributes no speculative bindings'

    # Compare every schema 1 field, including array order, from the accepted
    # 4C fixture. Extra schema 2 fields are allowed, missing fields are not.
    function Compare-LegacyValue($expected, $actual, $path) {
        if ($expected -is [Collections.IDictionary]) {
            foreach ($key in $expected.Keys) {
                if (!$actual.Contains($key)) { throw "Missing field $path.$key" }
                Compare-LegacyValue $expected[$key] $actual[$key] "$path.$key"
            }
        } elseif ($expected -is [array]) {
            if ($actual -isnot [array] -or $expected.Length -ne $actual.Length) { throw "Array changed at $path" }
            for ($i = 0; $i -lt $expected.Length; $i++) {
                Compare-LegacyValue $expected[$i] $actual[$i] "$path[$i]"
            }
        } elseif (![object]::Equals($expected, $actual)) { throw "Value changed at $path" }
    }

    $classic = New-Item -ItemType Directory (Join-Path $root 'classic')
    $inputFile = Join-Path $classic 'Legacy.csproj'
    Set-Content $inputFile '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><GenerateAssemblyInfo>false</GenerateAssemblyInfo><GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute></PropertyGroup></Project>'
    Set-Content (Join-Path $classic 'Classic.cs') 'class Classic { void Start() => Stop(); void Stop() { } }'
    & dotnet restore $inputFile | Out-Null
    if ($LASTEXITCODE) { throw 'Legacy fixture restore failed.' }
    & dotnet $dll analyze-workspace $inputFile (Join-Path $root 'upgraded') Release | Out-Host
    if ($LASTEXITCODE) { throw 'Legacy fixture analysis failed.' }
    $prior = Get-Content (Join-Path $PSScriptRoot '../tests/ProviderContracts/Legacy/semantics.json') -Raw | ConvertFrom-Json -AsHashtable
    $next = Get-Content (Join-Path $root 'upgraded/semantics.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($prior.SchemaVersion -ne 1 -or $next.SchemaVersion -ne 2) { throw 'Unexpected schema versions' }
    $prior.Remove('SchemaVersion')
    Compare-LegacyValue $prior $next 'workspace'
    Assert-Check ($next.Contributions[0].Provider.Id -eq 'roslyn') 'Schema 2 retains all Phase 4C semantic fields'

    if ($Explore) {
        foreach ($name in 'main', 'broken') {
            & (Join-Path $PSScriptRoot 'Test-Browser.ps1') -WorkspacePage (Join-Path $root "$name/Workspace.html")
        }
    }
    Write-Host "Total checks: $script:count; OVERALL: PASS"
}
finally {
    if (Test-Path $root) { Remove-Item $root -Recurse -Force }
}
exit 0
