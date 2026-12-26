[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$work = Join-Path ([IO.Path]::GetTempPath()) ('SemanticLens-contracts-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $PSScriptRoot '../tests/ProviderContracts'
try {
    dotnet run --project $project -c Release -- $work
    if ($LASTEXITCODE) { throw 'Provider contract tests failed.' }
    foreach ($report in 'Workspace.html','legacy/Workspace.html') {
        & (Join-Path $PSScriptRoot 'Test-Browser.ps1') -WorkspacePage (Join-Path $work $report)
    }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
