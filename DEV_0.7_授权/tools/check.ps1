param(
    [switch]$SkipDocLinks,
    [switch]$SkipServerTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

Write-Host '[1/5] repo-lint.py'
$lintArgs = @(Join-Path $PSScriptRoot 'repo-lint.py')
if (-not $SkipDocLinks) { $lintArgs += '--check-docs' }
& python @lintArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$tag = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$devDir = Join-Path $env:TEMP ('tg-check-dev-' + $tag)
$relDir = Join-Path $env:TEMP ('tg-check-rel-' + $tag)

try {
    Write-Host '[2/5] DevBuild compile (C# 5 / .NET 4.x csc)'
    & (Join-Path $PSScriptRoot 'build.ps1') -DevBuild -OutputDirectory $devDir
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host '[3/5] Release compile & artifact isolation check'
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $relDir
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    foreach ($forbidden in 'PanelTests.exe', 'TrainingExportRunner.exe', 'license-test.tgkey') {
        if (Test-Path -LiteralPath (Join-Path $relDir $forbidden)) {
            throw ('Release build leaked dev artifact: ' + $forbidden)
        }
    }

    Write-Host '[4/5] PanelTests (Core + RepoInvariants + UX + AutoHole UI)'
    $pt = Join-Path $devDir 'PanelTests.exe'
    & $pt | Select-Object -Last 8
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $pt --ux-only | Select-Object -Last 5
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $pt --autohole-ui | Select-Object -Last 5
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if (-not $SkipServerTests) {
        Write-Host '[5/5] License server unittest'
        Push-Location (Join-Path $root 'server')
        try {
            & python -m unittest test_server.py
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        } finally {
            Pop-Location
        }
    }
    Write-Host 'ALL CHECKS PASSED'
} finally {
    Remove-Item -LiteralPath $devDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $relDir -Recurse -Force -ErrorAction SilentlyContinue
}
