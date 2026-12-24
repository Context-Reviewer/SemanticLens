<#
Development check, not part of CI. Generates random project references and
compares the properties discovery predicts for the referenced project with
those a real MSBuild invocation passes to it. Use a seed to repeat a run.
#>
param([int]$Cases = 60, [int]$Seed = (Get-Random -Maximum 1000000), [switch]$KeepFixture)
$ErrorActionPreference = 'Stop'
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/SemanticLens.Analyzer.dll'
if (!(Test-Path $dll)) { throw 'Build the analyzer in Release first.' }
$random = [Random]::new($Seed)
$root = Join-Path ([IO.Path]::GetTempPath()) ('SemanticLens-compare-' + [guid]::NewGuid())
$names = @('Configuration','Platform','Flavor','Extra','SolutionDir','SolutionName')

function Write-File($path, $text) {
    $full = Join-Path $root $path
    New-Item -ItemType Directory (Split-Path $full) -Force | Out-Null
    [IO.File]::WriteAllText($full, $text)
}
function Get-Pick($items) { $items[$random.Next($items.Count)] }
function Get-Assignments {
    $pool = @('Configuration=Custom','Configuration=Debug','Platform=x64','Flavor=Red','flavor=blue',
        'Extra=1%3B2','Extra=','Flavor=a=b','Extra=q;tail',' Extra = z ','SolutionDir=other/','SolutionName=Changed')
    (1..$random.Next(1, 4) | ForEach-Object { Get-Pick $pool }) -join ';'
}
function Get-Metadata {
    $parts = @()
    if ($random.NextDouble() -lt 0.6) { $parts += "AdditionalProperties=`"$(Get-Assignments)`"" }
    if ($random.NextDouble() -lt 0.25) { $parts += "Properties=`"$(Get-Assignments)`"" }
    if ($random.NextDouble() -lt 0.3) { $parts += "SetConfiguration=`"Configuration=$(Get-Pick @('Custom','Debug'))`"" }
    if ($random.NextDouble() -lt 0.25) { $parts += 'SetPlatform="Platform=x86"' }
    if ($random.NextDouble() -lt 0.35) { $parts += "UndefineProperties=`"$(Get-Pick @('Configuration','Platform','Flavor;Extra','configuration','SolutionDir;SolutionName'))`"" }
    if ($random.NextDouble() -lt 0.2) { $parts += "GlobalPropertiesToRemove=`"$(Get-Pick @('Configuration','Extra'))`"" }
    $parts -join ' '
}
function Set-Reference($metadata) {
    Write-File 'App/App.csproj' "<Project Sdk=`"Microsoft.NET.Sdk`"><ItemGroup><ProjectReference Include=`"../Lib/Lib.csproj`" $metadata /></ItemGroup></Project>"
}

try {
    $show = ($names | ForEach-Object { "$_=`$($_)" }) -join '|'
    Write-File 'Directory.Build.props' '<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    Write-File 'Directory.Build.targets' "<Project><Target Name=`"Show`" BeforeTargets=`"GetTargetPath`"><Message Importance=`"high`" Text=`"@@`$(MSBuildProjectName)@$show@@`" /></Target></Project>"
    Write-File 'Lib/Lib.csproj' '<Project Sdk="Microsoft.NET.Sdk" />'
    Set-Reference ''
    $configurations = '<Configurations><BuildType Name="Debug" /><BuildType Name="Release" /><Platform Name="Any CPU" /></Configurations>'
    $mapped = '<Project Path="Lib/Lib.csproj"><BuildType Solution="Release|*" Project="Debug" /><Platform Solution="*|Any CPU" Project="x64" /></Project>'
    Write-File 'listed.slnx' "<Solution>$configurations<Project Path=`"App/App.csproj`" />$mapped</Solution>"
    Write-File 'unlisted.slnx' "<Solution>$configurations<Project Path=`"App/App.csproj`" /></Solution>"
    & dotnet restore (Join-Path $root 'App/App.csproj') | Out-Null
    if ($LASTEXITCODE) { throw 'Fixture restore failed.' }

    $mismatches = 0
    $outcomes = [Collections.Generic.HashSet[string]]::new()

    for ($i = 0; $i -lt $Cases; $i++) {
        $mode = @('project','listed','unlisted')[$i % 3]
        $metadata = Get-Metadata
        Set-Reference $metadata
        $inputPath = Join-Path $root ($mode -eq 'project' ? 'App/App.csproj' : "$mode.slnx")
        $target = $mode -eq 'project' ? 'ResolveProjectReferences' : 'App:ResolveProjectReferences'
        $platform = $mode -eq 'project' ? 'AnyCPU' : 'Any CPU'

        $log = (& dotnet msbuild $inputPath "-t:$target" -p:BuildProjectReferences=false -p:Configuration=Release "-p:Platform=$platform" -v:m -nologo) -join "`n"
        $actual = @([regex]::Matches($log, '@@Lib@(.*?)@@') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        if ($actual.Count -ne 1) { throw "MSBuild did not report case ${i}:`n$log" }

        $manifestPath = Join-Path $root "case-$i.json"
        & dotnet $dll discover $inputPath $manifestPath Release AnyCPU | Out-Null
        $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
        $reference = $manifest.ReferenceResolutions | Where-Object SourceProject -like '*App.csproj' | Select-Object -First 1
        $evaluation = $manifest.Projects.Evaluations | Where-Object Id -eq $reference.TargetEvaluationId

        # Start from what the project sees when nothing is passed to it.
        $values = [ordered]@{ Configuration = 'Debug'; Platform = 'AnyCPU'; Flavor = ''; Extra = ''; SolutionDir = '*Undefined*'; SolutionName = '*Undefined*' }
        if ($mode -ne 'project') {
            $values.SolutionDir = $root + [IO.Path]::DirectorySeparatorChar
            $values.SolutionName = $mode
        }
        foreach ($property in $evaluation.GlobalProperties.PSObject.Properties) {
            if ($null -eq $property.Value) { $values[$property.Name] = '*Undefined*' }
            else { $values[$property.Name] = $property.Value }
        }
        $predicted = ($names | ForEach-Object { "$_=$($values[$_])" }) -join '|'
        [void]$outcomes.Add($actual[0])

        if ($actual[0] -cne $predicted) {
            $mismatches++
            Write-Host "MISMATCH $i ($mode): $metadata`n  MSBuild:   $($actual[0])`n  Discovery: $predicted" -ForegroundColor Red
        }
    }

    Write-Host "Seed: $Seed; cases: $Cases; distinct outcomes: $($outcomes.Count); mismatches: $mismatches"
    if ($mismatches) { throw "$mismatches cases differ from MSBuild." }
}
finally {
    if (!$KeepFixture -and (Test-Path $root)) { Remove-Item $root -Recurse -Force }
}
