<#
.SYNOPSIS
    Finds planning documents in the repository, and references to them.

.DESCRIPTION
    The repository describes what Marqora is and how it works. Plans for what it will become
    are kept outside it: feature explorations, implementation plans, requirements, feasibility
    studies, handoffs and hand-check checklists. A plan that lands in the tree by mistake gets
    published with the next push, so this looks for two things:

      * A file named like a plan, by its suffix: -Plan.md, -Exploration.md, -Handoff.md,
        -Requirements.md, -Feasibility.md or -Checklist.md. KEEP lists the ones that are not
        plans, such as the checklist run on an ARM PC at every release.

      * A line naming such a file. A code comment that sends the reader to a plan sends them
        to a file that is not there, and says that a plan exists.

    Only files git would publish are read: tracked, staged, or new and not ignored. So the
    ignored folder the plans live in is never reported, and neither is a stale worktree.

    There is no CI in this repository, so nothing runs this on its own. It is a release gate
    (docs/Releasing.md), and worth running before a commit that adds a document.

.PARAMETER Check
    Report only, and exit non-zero if anything is found. The form a gate would use.

.EXAMPLE
    pwsh ./build/Test-NoPlans.ps1
    pwsh ./build/Test-NoPlans.ps1 -Check
#>

[CmdletBinding()]
param(
    [switch]$Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot

# A plan's file name, by suffix. Matched against a path's last segment, and inside a line.
$planName = '[A-Za-z0-9_.-]+-(?:Plan|Exploration|Handoff|Requirements|Feasibility|Checklist)\.md'

# Named like a plan and not one. Each entry says why it stays.
$keep = @(
    # The short check on an ARM PC before every release; New-Release.ps1 points at it.
    'ARM-Release-Checklist.md'
)

# This file names the pattern it looks for.
$skipFiles = @('build/Test-NoPlans.ps1')

$listed = & git -C $repo ls-files --cached --others --exclude-standard

if ($LASTEXITCODE -ne 0) {
    throw 'git ls-files failed; run this from inside the repository.'
}

$findings = [System.Collections.Generic.List[object]]::new()

foreach ($relative in $listed | Sort-Object -Unique) {
    $name = Split-Path -Leaf $relative

    if ($name -match "^$planName$" -and $keep -notcontains $name) {
        $findings.Add([pscustomobject]@{ Path = $relative; Line = 0; Text = 'a plan file in the tree' })
        continue
    }

    if ($skipFiles -contains $relative) {
        continue
    }

    $full = Join-Path $repo $relative

    # Deleted in the working tree but still in the index: git still lists it, nothing to read.
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        continue
    }

    # Text only. A NUL in the first few kilobytes is as good a binary test as any here.
    $bytes = [IO.File]::ReadAllBytes($full)
    $probe = [Math]::Min($bytes.Length, 8000)

    if ([Array]::IndexOf($bytes, [byte]0, 0, $probe) -ge 0) {
        continue
    }

    $number = 0

    foreach ($line in [IO.File]::ReadAllLines($full)) {
        $number++

        foreach ($match in [regex]::Matches($line, $planName)) {
            if ($keep -notcontains $match.Value) {
                $findings.Add([pscustomobject]@{ Path = $relative; Line = $number; Text = $line.Trim() })
                break
            }
        }
    }
}

if ($findings.Count -eq 0) {
    Write-Host 'No plans in the repository, and nothing pointing at one.' -ForegroundColor Green
    exit 0
}

foreach ($finding in $findings) {
    $where = if ($finding.Line -gt 0) { "$($finding.Path):$($finding.Line)" } else { $finding.Path }
    Write-Host $where -ForegroundColor Yellow
    Write-Host "    $($finding.Text)"
}

Write-Host ''
Write-Host "$($findings.Count) finding(s). Plans are kept outside the repository; describe what was built instead." -ForegroundColor Yellow

if ($Check) {
    exit 1
}

exit 0
