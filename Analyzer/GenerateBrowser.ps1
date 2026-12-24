param(
    [switch]$Open
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$analysis = Get-Content 'Reports\analysis.json' -Raw |
    ConvertFrom-Json

$references = Get-Content 'Reports\references.json' -Raw |
    ConvertFrom-Json

$template = [IO.File]::ReadAllText(
    (Join-Path $PSScriptRoot 'Templates\SourceBrowser.html')
)

$data = @{
    declarations = $analysis.Declarations
    references = $references.References
    diagnostics = $analysis.Diagnostics
    project = $analysis.Project
}

$root = Split-Path $analysis.Project -Parent
$sources = @{}

foreach ($file in ($analysis.Declarations.File |
    Sort-Object -Unique)) {

    $full = Join-Path $root $file

    if (Test-Path -LiteralPath $full -PathType Leaf) {
        $sources[$file] = [IO.File]::ReadAllText($full)
    }
}

$callPath = Join-Path $PSScriptRoot 'Reports\calls.json'
if (Test-Path $callPath) {
    $callGraph = Get-Content $callPath -Raw | ConvertFrom-Json
    $data.calls = @($callGraph.Calls)
} else {
    $data.calls = @()
}
$accessPath = Join-Path $PSScriptRoot 'Reports\accesses.json'
if (Test-Path $accessPath) {
    $accessReport = Get-Content $accessPath -Raw | ConvertFrom-Json
    $data.accesses = @($accessReport.Accesses)
} else {
    $data.accesses = @()
}
$linkPath = Join-Path $PSScriptRoot 'Reports\relationships.json'
if (Test-Path $linkPath) {
    $links = Get-Content $linkPath -Raw | ConvertFrom-Json
    $data.relationships = @($links.Relationships)
    $data.possibleTargets = @($links.PossibleTargets)
} else {
    $data.relationships = @()
    $data.possibleTargets = @()
}
$dataJson = ($data |
    ConvertTo-Json -Depth 30 -Compress).Replace(
        '<', '\u003c'
    )

$sourceJson = ($sources |
    ConvertTo-Json -Depth 5 -Compress).Replace(
        '<', '\u003c'
    )

if (!$template.Contains('__ANALYSIS_DATA__') -or
    !$template.Contains('__SOURCE_DATA__') -or
    !$template.Contains('__FAVICON_DATA__')) {
    throw 'Required template placeholders missing.'
}

$faviconPath = Join-Path $PSScriptRoot '..\Assets\Branding\favicon.ico'
$faviconData = [Convert]::ToBase64String([IO.File]::ReadAllBytes($faviconPath))

$html = $template.Replace(
    '__FAVICON_DATA__', $faviconData
).Replace(
    '__SOURCE_DATA__', $sourceJson
).Replace(
    '__ANALYSIS_DATA__', $dataJson
)

$destination = Join-Path $PSScriptRoot `
    'Reports\SOURCE_BROWSER.html'

$temp = "$destination.tmp"

[IO.File]::WriteAllText($temp, $html)

Move-Item $temp $destination -Force

Write-Host "`n=== SOURCE BROWSER GENERATED ==="
Write-Host "Declarations: $($analysis.Declarations.Count)"
Write-Host "References: $($references.References.Count)"
Write-Host "Source files: $($sources.Count)"
Write-Host "Template: Templates\SourceBrowser.html"

Get-Item $destination |
    Format-Table Name,Length,LastWriteTime

if ($Open) {
    Start-Process $destination
}