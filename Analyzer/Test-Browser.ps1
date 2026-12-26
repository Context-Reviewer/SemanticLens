[CmdletBinding()]
param(
    [string]$Browser,
    [string[]]$BrowserArguments = @(),
    [string]$WorkspacePage,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../tests/Completeness/Completeness.csproj'
$script = Join-Path $PSScriptRoot '../tests/Browser/explorer.tests.js'
$page = Join-Path $PSScriptRoot 'Reports/SOURCE_BROWSER.html'

if (!$Browser) {
    $candidates = @(
        "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe"
        "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe"
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
    )
    $Browser = $candidates |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1
}

if (!$Browser) { throw 'Chrome or Edge not found. Pass -Browser <path>.' }

if ($WorkspacePage) {
    $page = (Resolve-Path -LiteralPath $WorkspacePage).Path
    $script = Join-Path $PSScriptRoot '../tests/Browser/workspace.tests.js'
} else {
    dotnet restore $project
    if ($LASTEXITCODE -ne 0) { throw 'Fixture restore failed.' }
    & (Join-Path $PSScriptRoot 'Analyze.ps1') -Project $project -SkipBuild:$SkipBuild
}

$work = Join-Path ([IO.Path]::GetTempPath()) (
    'SemanticLens-browser-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null

try {
    # The report itself is not modified; the tests run in a copy.
    $capture = '<head><script>window.__errors=[];' +
        'addEventListener("error",e=>__errors.push(e.message));' +
        'addEventListener("unhandledrejection",e=>__errors.push(String(e.reason)));' +
        '</script>'
    $html = [IO.File]::ReadAllText($page)
    $start = $html.IndexOf('<head>')
    if ($start -lt 0) { throw 'Report has no head element.' }
    $html = $html.Remove($start, 6).Insert($start, $capture) +
        '<script>' + [IO.File]::ReadAllText($script) + '</script>'

    $copy = Join-Path $work 'page.html'
    $dom = Join-Path $work 'dom.html'
    [IO.File]::WriteAllText($copy, $html)

    $arguments = @(
        '--headless=new', '--disable-gpu', '--no-first-run',
        '--no-default-browser-check', '--window-size=1500,900',
        '--virtual-time-budget=60000',
        "--user-data-dir=`"$(Join-Path $work 'profile')`""
    ) + $BrowserArguments + @('--dump-dom', ([Uri]"file://$copy").AbsoluteUri)

    $process = Start-Process $Browser $arguments -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $dom `
        -RedirectStandardError (Join-Path $work 'errors.txt')

    if (!$process.WaitForExit(120000)) {
        $process.Kill($true)
        throw 'Browser timed out.'
    }

    $match = [regex]::Match(
        $( & {
            $deadline = [DateTime]::UtcNow.AddSeconds(15)

            while ($true) {
                try {
                    [IO.File]::ReadAllText($dom)
                    break
                }
                catch {
                    $cause = $_.Exception.GetBaseException()

                    if (
                        $cause -isnot [IO.IOException] -or
                        [DateTime]::UtcNow -ge $deadline
                    ) {
                        throw
                    }

                    Start-Sleep -Milliseconds 250
                }
            }
        } ),
        '<pre id="browser-test-results">([^<]+)</pre>')

    if (!$match.Success) { throw 'Browser tests did not finish.' }

    $results = @([Text.Encoding]::UTF8.GetString(
        [Convert]::FromBase64String($match.Groups[1].Value)) |
        ConvertFrom-Json)

    Write-Host "`n=== BROWSER ==="

    foreach ($result in $results) {
        if ($result.passed) {
            Write-Host "$($result.name) : PASS" -ForegroundColor Green
        }
        else {
            Write-Host "$($result.name) : FAIL ($($result.message))" -ForegroundColor Red
        }
    }

    $failed = @($results | Where-Object { !$_.passed }).Count
    Write-Host "`nTotal tests: $($results.Count)"
    Write-Host "Failed: $failed"

    if ($failed -gt 0) { throw "$failed browser checks failed." }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
