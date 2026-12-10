<#
.SYNOPSIS
    Checks that the source pane's table keys read tables the way the editor's table model does.
.DESCRIPTION
    Tooling, not part of the app. Nothing is written and nothing ships.

    The table keys find cells with webshell/table-cells.js, because they cannot wait for a round
    trip to the host; every edit that changes a table's text is computed by MarkdownTable in C#.
    The two readings have to agree, and neither can call the other. So both are held to one
    fixture, tests/PaulTechGuy.MQ.Markdown.Tests/table-cells-fixture.json: TableCellsFixtureTests
    checks the model against it, and this runs the script against it under node.

    A disagreement costs a caret in the wrong cell rather than a wrong edit, which is why this is
    a developer check and not a release gate.
.PARAMETER Check
    Exit non-zero when the two disagree.
.EXAMPLE
    pwsh ./build/Test-TableCells.ps1 -Check
#>
[CmdletBinding()]
param(
    [switch]$Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

$node = Get-Command node -ErrorAction SilentlyContinue

if (-not $node) {
    Write-Host "node was not found, so the table keys cannot be checked." -ForegroundColor Yellow
    Write-Host "Install Node.js, or skip this check - nothing in the app depends on it."

    # Not a failure: a machine without node has not broken anything.
    exit 0
}

$script = Join-Path $repoRoot 'webshell/table-cells.js'
$fixture = Join-Path $repoRoot 'tests/PaulTechGuy.MQ.Markdown.Tests/table-cells-fixture.json'
$runner = Join-Path $PSScriptRoot 'test-table-cells.js'

& $node.Source $runner $script $fixture
$failed = $LASTEXITCODE -ne 0

if ($Check -and $failed) {
    exit 1
}

exit 0
