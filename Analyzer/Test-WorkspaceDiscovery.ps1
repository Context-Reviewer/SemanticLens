param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('SemanticLens-discovery-' + [guid]::NewGuid())
$project = Join-Path $PSScriptRoot 'SemanticLens.Analyzer.csproj'
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/SemanticLens.Analyzer.dll'
$count = 0
function Assert-Check($condition, $name) {
    if (-not $condition) { throw "FAIL: $name" }
    $script:count++
    Write-Host "$name : PASS"
}
function Invoke-Discovery($inputPath, $name, $configuration, $expected, $framework = '') {
    $out = Join-Path $root "$name.json"
    $arguments = @('discover', $inputPath, $out, $configuration, 'AnyCPU')
    if ($framework) { $arguments += $framework }
    & dotnet $dll @arguments | Out-Host
    Assert-Check ($LASTEXITCODE -eq $expected) "$name exit code"
    Get-Content $out -Raw | ConvertFrom-Json
}
try {
    if (-not $SkipBuild) { & dotnet build $project -c Release; if ($LASTEXITCODE) { throw 'Build failed' } }
    New-Item -ItemType Directory -Path $root | Out-Null
    Set-Content (Join-Path $root 'Directory.Build.props') '<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    foreach ($name in @('App','Lib','Leaf')) { New-Item -ItemType Directory (Join-Path $root $name) | Out-Null }
    Set-Content (Join-Path $root 'App/App.csproj') '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Lib/Lib.csproj" Condition="''$(Configuration)'' == ''Release''" /></ItemGroup></Project>'
    Set-Content (Join-Path $root 'Lib/Lib.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework></TargetFramework><TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks></PropertyGroup><ItemGroup><ProjectReference Include="../Leaf/Leaf.csproj" /></ItemGroup></Project>'
    Set-Content (Join-Path $root 'Leaf/Leaf.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>'
    $app = Join-Path $root 'App/App.csproj'
    $lib = Join-Path $root 'Lib/Lib.csproj'
    $before = @(Get-ChildItem $root -Recurse -File | Get-FileHash | Sort-Object Path)
    $release = Invoke-Discovery $app release Release 0
    Assert-Check ($release.SchemaVersion -eq 3) 'Schema version'
    Assert-Check ($release.Projects.Count -eq 3) 'Transitive discovery'
    Assert-Check ($release.RootSelections[0].TargetFramework -eq 'net10.0') 'Imported framework'
    Assert-Check (@($release.ReferenceResolutions | Where-Object { $_.SourceProject -eq 'App.csproj' -and $_.TargetFramework -eq 'net8.0' }).Count -eq 1) 'Nearest compatible framework'
    $debug = Invoke-Discovery $app debug Debug 0
    Assert-Check ($debug.Projects.Count -eq 1) 'Conditional reference excluded'
    $repeat = Invoke-Discovery $app repeat Release 0
    Assert-Check ((Get-FileHash (Join-Path $root 'release.json')).Hash -eq (Get-FileHash (Join-Path $root 'repeat.json')).Hash) 'Deterministic manifest'
    $multi = Invoke-Discovery $lib multi Release 0
    Assert-Check ($multi.RootSelections[0].TargetFramework -eq 'net8.0' -and $multi.RootSelections[0].Reason -eq 'newest-supported') 'Automatic framework is recorded'
    $explicit = Invoke-Discovery $lib explicit Release 0 'net8.0'
    Assert-Check ($explicit.RootSelections[0].TargetFramework -eq 'net8.0' -and $explicit.RootSelections[0].Reason -eq 'requested') 'Explicit framework'
    foreach ($format in @('sln','slnx')) {
        & dotnet new sln --format $format -n "Fixture-$format" -o $root | Out-Host
        if ($LASTEXITCODE) { throw 'Solution creation failed' }
        $solution = Join-Path $root "Fixture-$format.$format"
        & dotnet sln $solution add $app | Out-Host
        if ($LASTEXITCODE) { throw 'Solution add failed' }
        $result = Invoke-Discovery $solution "solution-$format" Release 0
        Assert-Check ($result.Projects.Count -eq 3) "$format recursive discovery"
    }
    foreach ($file in $before) { Assert-Check ((Get-FileHash $file.Path).Hash -eq $file.Hash) "Source unchanged: $($file.Path)" }
    Remove-Item (Join-Path $root 'Leaf/Leaf.csproj')
    $missing = Invoke-Discovery $app missing Release 2
    Assert-Check (@($missing.Projects | Where-Object Status -eq 'missing').Count -eq 1) 'Missing dependency reported'
    Set-Content (Join-Path $root 'Leaf/Leaf.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>'
    Set-Content $app '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Lib/Lib.csproj" SetTargetFramework="TargetFramework=netstandard2.0" /></ItemGroup></Project>'
    $override = Invoke-Discovery $app override Release 0
    Assert-Check (@($override.ReferenceResolutions | Where-Object { $_.SourceProject -eq 'App.csproj' -and $_.Status -eq 'metadata-framework-selected' -and $_.TargetFramework -eq 'netstandard2.0' }).Count -eq 1) 'Explicit reference framework'
    Set-Content $app '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../Leaf/Leaf.csproj" /></ItemGroup></Project>'
    Set-Content (Join-Path $root 'Leaf/Leaf.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    $incompatible = Invoke-Discovery $app incompatible Release 2
    Assert-Check (@($incompatible.ReferenceResolutions | Where-Object Status -eq 'incompatible').Count -eq 1) 'Incompatible framework reported'
    Set-Content (Join-Path $root 'Leaf/Leaf.csproj') '<Project><Broken>'
    $failed = Invoke-Discovery $app failed Release 2
    Assert-Check (@($failed.Projects | Where-Object Status -eq 'failed').Count -eq 1) 'Failed evaluation reported'
    Set-Content (Join-Path $root 'Leaf/Leaf.fsproj') '<Project />'
    Set-Content $app '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Leaf/Leaf.fsproj" /></ItemGroup></Project>'
    $unsupported = Invoke-Discovery $app unsupported Release 2
    Assert-Check (@($unsupported.Projects | Where-Object Status -eq 'unsupported').Count -eq 1) 'Unsupported project reported'
    Set-Content $app '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><AssemblyName>Shared</AssemblyName></PropertyGroup><ItemGroup><ProjectReference Include="../Leaf/Leaf.csproj" /></ItemGroup></Project>'
    Set-Content (Join-Path $root 'Leaf/Leaf.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><AssemblyName>Shared</AssemblyName></PropertyGroup><ItemGroup><ProjectReference Include="../App/App.csproj" /></ItemGroup></Project>'
    $cycle = Invoke-Discovery $app cycle Release 2
    Assert-Check (@($cycle.DependencyCycles).Count -eq 1) 'Dependency cycle detected'
    Assert-Check ($cycle.DependencyCycles[0][0] -eq $cycle.DependencyCycles[0][-1]) 'Cycle path closes'
    Assert-Check (@($cycle.AssemblyNameCollisions).Count -eq 1) 'Assembly name collision reported'
    Assert-Check (@($cycle.AssemblyNameCollisions[0].Projects.Id | Select-Object -Unique).Count -eq 2) 'Colliding projects retain distinct identities'

    # Shared by the two fixtures below. Library's dependency reveals which
    # configuration and platform it was really evaluated with.
    $work = Join-Path $root 'Contexts'
    function Set-Project($name, $content = '') {
        $directory = Join-Path $work $name
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        Set-Content (Join-Path $directory "$name.csproj") "<Project Sdk=`"Microsoft.NET.Sdk`">$content</Project>"
    }
    function Get-Evaluations($manifest, $name) {
        @(($manifest.Projects | Where-Object Path -like "*$name.csproj").Evaluations)
    }
    function Get-Dependencies($manifest, $evaluation) {
        @($manifest.ReferenceResolutions | Where-Object SourceEvaluationId -eq $evaluation.Id |
            ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.TargetProject) } | Sort-Object) -join ','
    }
    foreach ($name in @('WhenDebug','WhenRelease','WhenX64','WhenSolution','Unlisted')) { Set-Project $name }
    Set-Project 'Library' ('<ItemGroup>' +
        '<ProjectReference Include="../WhenDebug/WhenDebug.csproj" Condition="''$(Configuration)'' == ''Debug''" />' +
        '<ProjectReference Include="../WhenRelease/WhenRelease.csproj" Condition="''$(Configuration)'' == ''Release''" />' +
        '<ProjectReference Include="../WhenX64/WhenX64.csproj" Condition="''$(Platform)'' == ''x64''" />' +
        '<ProjectReference Include="../WhenSolution/WhenSolution.csproj" Condition="''$(SolutionDir)'' != '''' and Exists(''$(SolutionDir)$(SolutionFileName)'')" /></ItemGroup>')

    # Solution mapping: Release|Any CPU builds Library as Debug|x64.
    Set-Project 'Main' ('<ItemGroup><ProjectReference Include="../Library/Library.csproj" />' +
        '<ProjectReference Include="../Unlisted/Unlisted.csproj" /></ItemGroup>')
    Set-Content (Join-Path $work 'Mapped.slnx') @'
<Solution>
  <Configurations><BuildType Name="Debug" /><BuildType Name="Release" /><Platform Name="Any CPU" /></Configurations>
  <Project Path="Main/Main.csproj" />
  <Project Path="Library/Library.csproj">
    <BuildType Solution="Release|*" Project="Debug" />
    <Platform Solution="*|Any CPU" Project="x64" />
  </Project>
</Solution>
'@
    $mainId = '{11111111-1111-1111-1111-111111111111}'
    $libraryId = '{22222222-2222-2222-2222-222222222222}'
    $type = '{9A19103F-16F7-4668-BE54-9A1E7A4F7556}'
    Set-Content (Join-Path $work 'Mapped.sln') @"
Microsoft Visual Studio Solution File, Format Version 12.00
Project("$type") = "Main", "Main\Main.csproj", "$mainId"
EndProject
Project("$type") = "Library", "Library\Library.csproj", "$libraryId"
EndProject
Global
	GlobalSection(SolutionConfigurationPlatforms) = preSolution
		Release|Any CPU = Release|Any CPU
	EndGlobalSection
	GlobalSection(ProjectConfigurationPlatforms) = postSolution
		$mainId.Release|Any CPU.ActiveCfg = Release|Any CPU
		$mainId.Release|Any CPU.Build.0 = Release|Any CPU
		$libraryId.Release|Any CPU.ActiveCfg = Debug|x64
		$libraryId.Release|Any CPU.Build.0 = Debug|x64
	EndGlobalSection
EndGlobal
"@
    foreach ($format in @('sln','slnx')) {
        $mapped = Invoke-Discovery (Join-Path $work "Mapped.$format") "mapped-$format" Release 0
        $library = Get-Evaluations $mapped 'Library'
        Assert-Check ((Get-Evaluations $mapped 'Main')[0].GlobalProperties.Configuration -eq 'Release') "$format default mapping"
        Assert-Check ($library.Count -eq 1) "$format root and reference share one evaluation"
        Assert-Check ($library[0].GlobalProperties.Configuration -eq 'Debug' -and $library[0].GlobalProperties.Platform -eq 'x64') "$format project-specific mapping"
        Assert-Check ((Get-Dependencies $mapped $library[0]) -eq 'WhenDebug,WhenSolution,WhenX64') "$format mapping and solution properties select dependencies"
        # MSBuild removes both properties for projects outside the solution.
        $outside = Get-Evaluations $mapped 'Unlisted'
        Assert-Check (@($outside[0].GlobalProperties.PSObject.Properties).Count -eq 0) "$format unlisted project uses its own defaults"
    }

    # Solution paths must not leak into the manifest or its identities.
    $moved = Join-Path $root 'Moved'
    Copy-Item $work $moved -Recurse
    $null = Invoke-Discovery (Join-Path $moved 'Mapped.slnx') moved Release 0
    Assert-Check ((Get-FileHash (Join-Path $root 'moved.json')).Hash -eq (Get-FileHash (Join-Path $root 'mapped-slnx.json')).Hash) 'Manifest is independent of location'

    # Automatic framework selection across a solution.
    function Get-Targets($frameworks) { "<PropertyGroup><TargetFramework></TargetFramework><TargetFrameworks>$frameworks</TargetFrameworks></PropertyGroup>" }
    Set-Project 'Host' ('<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>' +
        '<ItemGroup><ProjectReference Include="../Common/Common.csproj" /></ItemGroup>')
    Set-Project 'Common' (Get-Targets 'net10.0;net8.0;netstandard2.0')
    Set-Project 'Mixed' (Get-Targets 'net48;netstandard2.0;net8.0;net99.0')
    Set-Project 'Future' '<PropertyGroup><TargetFramework>net99.0</TargetFramework></PropertyGroup>'
    Set-Content (Join-Path $work 'Select.slnx') ('<Solution><Project Path="Common/Common.csproj" />' +
        '<Project Path="Host/Host.csproj" /><Project Path="Mixed/Mixed.csproj" /></Solution>')
    $select = Invoke-Discovery (Join-Path $work 'Select.slnx') select Release 0
    $common = $select.RootSelections | Where-Object Path -like 'Common*'
    $mixed = $select.RootSelections | Where-Object Path -like 'Mixed*'
    Assert-Check ($common.TargetFramework -eq 'net8.0' -and $common.Reason -eq 'referenced-by-selected') 'Library follows its consumer'
    Assert-Check ($mixed.TargetFramework -eq 'net8.0' -and $mixed.Reason -eq 'newest-supported') 'Newest framework the SDK supports'
    Assert-Check ((@($select.SelectedVariants | ForEach-Object { "$($_.Path) $($_.TargetFramework)" }) -join ';') -eq
        'Common/Common.csproj net8.0;Host/Host.csproj net8.0;Mixed/Mixed.csproj net8.0') 'Selected variants are closed and unmixed'
    $future = Invoke-Discovery (Join-Path $work 'Future/Future.csproj') future Release 2
    Assert-Check ($future.RootSelections[0].Status -eq 'unsupported-by-sdk') 'Unsupported framework reported'

    # One project referenced with different properties.
    Set-Project 'Main' ('<ItemGroup>' +
        '<ProjectReference Include="../Library/Library.csproj" AdditionalProperties="Configuration=Release" />' +
        '<ProjectReference Include="../Library/Library.csproj" AdditionalProperties="Configuration=Debug;Flavor=A%3BB" />' +
        '<ProjectReference Include="../Library/Library.csproj" UndefineProperties="Configuration" AdditionalProperties="Configuration=Release;Platform=x64" /></ItemGroup>')
    $main = Join-Path $work 'Main/Main.csproj'
    $contexts = Invoke-Discovery $main contexts Release 0
    $library = Get-Evaluations $contexts 'Library'
    $release = @($library | Where-Object { $_.GlobalProperties.Configuration -eq 'Release' })
    $debug = @($library | Where-Object { $_.GlobalProperties.Configuration -eq 'Debug' })
    $undefined = @($library | Where-Object { $null -eq $_.GlobalProperties.Configuration })
    Assert-Check (@($contexts.Projects | Where-Object Path -like '*Library.csproj').Count -eq 1) 'One project identity'
    Assert-Check (@($library.Id | Select-Object -Unique).Count -eq 3) 'Three evaluation identities'
    Assert-Check (@($library.Variants.Id | Select-Object -Unique).Count -eq 3) 'Three variant identities'
    Assert-Check ((Get-Dependencies $contexts $release[0]) -eq 'WhenRelease') 'Release context dependencies'
    Assert-Check ((Get-Dependencies $contexts $debug[0]) -eq 'WhenDebug') 'Debug context dependencies'
    Assert-Check ((Get-Dependencies $contexts $undefined[0]) -eq 'WhenDebug,WhenX64') 'Removed property beats assignment'
    Assert-Check (@(Get-Evaluations $contexts 'WhenDebug' | Where-Object { $_.GlobalProperties.Flavor -eq 'A;B' }).Count -eq 1) 'Properties flow to transitive references'
    Assert-Check (@($contexts.AssemblyNameCollisions).Count -eq 0) 'Evaluations are not assembly collisions'

    # Properties that grow around a reference loop must terminate.
    Set-Project 'Main' '<ItemGroup><ProjectReference Include="../Main/Main.csproj" AdditionalProperties="Depth=$(Depth)x" /></ItemGroup>'
    $endless = Invoke-Discovery $main endless Release 2
    Assert-Check (@($endless.WorkspaceDiagnostics | Where-Object { $_ -like 'Evaluation limit*' }).Count -eq 1) 'Growing properties are bounded'
    & dotnet $dll discover $main (Join-Path $root 'limit.json') Release '--max-evaluations=5' | Out-Host
    $limited = Get-Content (Join-Path $root 'limit.json') -Raw | ConvertFrom-Json
    Assert-Check ((Get-Evaluations $limited 'Main').Count -eq 5) 'Evaluation limit is configurable'

    Write-Host "Total checks: $count; OVERALL: PASS"
} finally {
    if (Test-Path $root) { Remove-Item $root -Recurse -Force }
}

exit 0
