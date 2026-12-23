param([string]$AnalyzerRoot = (Join-Path $PSScriptRoot '..\Analyzer'))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $AnalyzerRoot).Path
foreach ($name in @('Analyze.ps1','Benchmark.ps1','Test-Analyzer.ps1')) {
    if (!(Test-Path -LiteralPath (Join-Path $root $name))) { throw "Missing $name" }
}
Get-Command pwsh.exe,dotnet -ErrorAction Stop | Out-Null
$target = Join-Path $root 'Launcher\app'
$stage = Join-Path $env:TEMP ('SemanticLens.Launcher-' + [guid]::NewGuid().ToString('N'))
try {
    dotnet publish (Join-Path $PSScriptRoot 'SemanticLens.Launcher.csproj') -c Release -o $stage --self-contained false
    if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
    if (!(Test-Path (Join-Path $stage 'SemanticLens.Launcher.exe'))) { throw 'Executable missing.' }
    if (Get-Process SemanticLens.Launcher -ErrorAction SilentlyContinue) { throw 'Close the launcher before installing.' }
    if (Test-Path $target) { Move-Item $target ($target + '.backup-' + (Get-Date -Format yyyyMMdd-HHmmss)) }
    New-Item -ItemType Directory $target -Force | Out-Null
    Copy-Item (Join-Path $stage '*') $target -Recurse -Force
    $exe = Join-Path $target 'SemanticLens.Launcher.exe'
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut((Join-Path $desktop 'SemanticLens.lnk'))
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $root
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Save()
    Write-Host "Installed: $exe" -ForegroundColor Green
    Start-Process $exe
} finally { if (Test-Path $stage) { Remove-Item $stage -Recurse -Force } }
