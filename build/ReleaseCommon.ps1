#Requires -Version 7.0

<#
.SYNOPSIS
    Helpers shared by New-Release.ps1, New-ReleaseNotes.ps1 and Publish-Release.ps1.

.DESCRIPTION
    Dot-source it. It defines functions and does nothing on its own:

        . (Join-Path $PSScriptRoot 'ReleaseCommon.ps1')

    Three scripts print the same kind of progress, run the same external tools and check the
    same facts about the repository. Keeping one copy here means a fix to the git handling or
    the step formatting lands everywhere at once, rather than in whichever script someone
    happened to be looking at.

    Nothing here writes to the network or to the repository except Set-RepoVersion. The
    pre-flight gates are all read-only, which is what makes it safe to run them before
    deciding whether a release should happen at all.

.NOTES
    Callers are expected to have set 'Set-StrictMode -Version Latest' and
    '$ErrorActionPreference = Stop'. Functions throw on failure rather than returning a code,
    so a caller's try/catch is what turns a broken gate into a tidy exit.
#>

# ---------------------------------------------------------------------------------------------
#  Progress output
#
#  Two shapes. Numbered tasks - "[2/5] tag ... ok" - for steps that change something, so the
#  reader can see how much is left. Unnumbered checks - "  tag and release ... free" - for
#  pre-flight, where the count is uninteresting and the answer is what matters.
# ---------------------------------------------------------------------------------------------

# Both shapes pad to the same column so a pre-flight block and the numbered steps under it
# line up as one list. 36 is what New-Release.ps1 has always used.
$MqLineWidth = 36

function Initialize-TaskList {
    param([Parameter(Mandatory)][int] $Total)

    $script:MqTaskTotal = $Total
    $script:MqTaskStep = 0
}

function Write-Task {
    param([Parameter(Mandatory)][string] $Label)

    $script:MqTaskStep++
    $text = '  [{0}/{1}] {2} ' -f $script:MqTaskStep, $script:MqTaskTotal, $Label
    Write-Host $text.PadRight($MqLineWidth, '.') -NoNewline
}

function Write-Check {
    param([Parameter(Mandatory)][string] $Label)

    Write-Host ('    {0} ' -f $Label).PadRight($MqLineWidth, '.') -NoNewline
}

function Write-Done {
    param([string] $Note)

    if ($Note) {
        Write-Host ' ok' -ForegroundColor Green -NoNewline
        Write-Host " ($Note)" -ForegroundColor DarkGray
    }
    else {
        Write-Host ' ok' -ForegroundColor Green
    }
}

function Write-Failed {
    param([string] $Note)

    if ($Note) {
        Write-Host ' failed' -ForegroundColor Red -NoNewline
        Write-Host " ($Note)" -ForegroundColor DarkGray
    }
    else {
        Write-Host ' failed' -ForegroundColor Red
    }
}

function Write-Skipped {
    param([string] $Note)

    Write-Host ' skipped' -ForegroundColor DarkGray -NoNewline
    Write-Host " ($Note)" -ForegroundColor DarkGray
}

# The message a script dies with. Write-Error would frame this with a caret pointing at the
# catch block, which says where the throw was rethrown rather than what the reader did wrong,
# and it mangles the multi-line explanations the gates use. Exit codes carry the failure for
# anything reading this from a script.
function Write-Failure {
    param([Parameter(Mandatory)][string] $Message)

    Write-Host ''

    foreach ($line in ($Message -split '\r?\n')) {
        Write-Host "  $line" -ForegroundColor Red
    }

    Write-Host ''
}

# An indented aside under a step: something worth saying that is not worth failing over.
function Write-Note {
    param([Parameter(Mandatory)][string] $Message)

    Write-Host "        $Message" -ForegroundColor Yellow
}

function Write-Hint {
    param([Parameter(Mandatory)][string] $Message)

    Write-Host "        $Message" -ForegroundColor DarkGray
}

# ---------------------------------------------------------------------------------------------
#  Sizes
# ---------------------------------------------------------------------------------------------

function Format-Size {
    param([Parameter(Mandatory)][long] $Bytes)

    if ($Bytes -ge 1GB) {
        return '{0:N1} GB' -f ($Bytes / 1GB)
    }

    return '{0:N0} MB' -f ($Bytes / 1MB)
}

function Get-DirectorySize {
    param([Parameter(Mandatory)][string] $Path)

    $measured = Get-ChildItem -LiteralPath $Path -Recurse -File -Force | Measure-Object -Property Length -Sum

    if ($measured.Sum) {
        return [long] $measured.Sum
    }

    return [long] 0
}

# ---------------------------------------------------------------------------------------------
#  External tools
#
#  All three capture rather than stream, so the step lines stay one line each. The whole log
#  is printed when something fails, which is the only time anyone wants to read it.
# ---------------------------------------------------------------------------------------------

function Write-CapturedOutput {
    param($Output)

    if (-not $Output) {
        return
    }

    Write-Host ''
    $Output | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray }
    Write-Host ''
}

function Invoke-Dotnet {
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [Parameter(Mandatory)][string] $FailureMessage,
        [switch] $Stream
    )

    if ($Stream) {
        Write-Host ''
        & dotnet @Arguments
        $streamed = $LASTEXITCODE

        if ($streamed -ne 0) {
            throw "$FailureMessage (dotnet exit code $streamed)"
        }

        return
    }

    $output = & dotnet @Arguments 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0) {
        Write-Failed
        Write-CapturedOutput $output
        throw "$FailureMessage (dotnet exit code $code)"
    }
}

function Invoke-Git {
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [string] $FailureMessage,
        [switch] $AllowFailure
    )

    $output = & git @Arguments 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0 -and -not $AllowFailure) {
        Write-Failed
        Write-CapturedOutput $output
        throw "$FailureMessage (git exit code $code)"
    }

    return [pscustomobject]@{
        ExitCode = $code
        Output   = if ($output) { ($output | Out-String).TrimEnd() } else { '' }
    }
}

function Invoke-Gh {
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [string] $FailureMessage,
        [switch] $AllowFailure
    )

    $output = & gh @Arguments 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0 -and -not $AllowFailure) {
        Write-Failed
        Write-CapturedOutput $output
        throw "$FailureMessage (gh exit code $code)"
    }

    return [pscustomobject]@{
        ExitCode = $code
        Output   = if ($output) { ($output | Out-String).TrimEnd() } else { '' }
    }
}

# ---------------------------------------------------------------------------------------------
#  Versions
# ---------------------------------------------------------------------------------------------

# Matches the single <Version> element in Directory.Build.props and not <LangVersion> above it,
# because the '<' in the pattern anchors to the start of the tag name.
$MqVersionPattern = '(?m)^(\s*)<Version>([^<]*)</Version>'

function Test-VersionString {
    param([Parameter(Mandatory)][string] $Version)

    return $Version -match '^\d+\.\d+\.\d+$'
}

function Assert-VersionString {
    param([Parameter(Mandatory)][string] $Version)

    if (-not (Test-VersionString $Version)) {
        throw "'$Version' is not a version. Expected three numbers, as in 0.3.0."
    }
}

function Get-RepoVersion {
    param([Parameter(Mandatory)][string] $PropsPath)

    $text = [System.IO.File]::ReadAllText($PropsPath)
    $match = [regex]::Match($text, $MqVersionPattern)

    if (-not $match.Success) {
        throw "No <Version> element in '$PropsPath'."
    }

    return $match.Groups[2].Value.Trim()
}

function Set-RepoVersion {
    param(
        [Parameter(Mandatory)][string] $PropsPath,
        [Parameter(Mandatory)][string] $Version
    )

    Assert-VersionString $Version

    $text = [System.IO.File]::ReadAllText($PropsPath)

    if (-not [regex]::IsMatch($text, $MqVersionPattern)) {
        throw "No <Version> element in '$PropsPath'."
    }

    # ${1} keeps the file's own indentation rather than imposing four spaces.
    $replacement = '${1}<Version>' + $Version + '</Version>'
    $updated = [regex]::Replace($text, $MqVersionPattern, $replacement)

    if ($updated -ceq $text) {
        return $false
    }

    # No BOM, and ReadAllText/WriteAllText round-trips the file's existing line endings.
    [System.IO.File]::WriteAllText($PropsPath, $updated, [System.Text.UTF8Encoding]::new($false))

    return $true
}

# The newest tag by version order, or $null when nothing is tagged yet. Tags that are not
# v<major>.<minor>.<patch> are ignored rather than guessed at.
#
# -Exclude leaves one tag out of the reckoning, which is what a republish needs: the version
# being replaced is itself the newest tag, and without this it would fail its own "releases
# only move forward" check.
function Get-LatestVersionTag {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [string] $Exclude
    )

    $tags = (Invoke-Git -Arguments @('-C', $RepoRoot, 'tag', '--list', 'v*')).Output

    if (-not $tags) {
        return $null
    }

    $parsed = $tags -split '\r?\n' |
        Where-Object { $_ -match '^v(\d+\.\d+\.\d+)$' -and $_ -ne $Exclude } |
        ForEach-Object { [pscustomobject]@{ Tag = $_; Version = [version] $Matches[1] } } |
        Sort-Object -Property Version

    if (-not $parsed) {
        return $null
    }

    return @($parsed)[-1]
}

# ---------------------------------------------------------------------------------------------
#  Templates
#
#  {{TOKEN}} substitution, the same idiom build\installer\README.txt already uses for its
#  version. A plain string replace; there is no templating engine here and no need for one.
# ---------------------------------------------------------------------------------------------

function Expand-Template {
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][hashtable] $Token,
        [switch] $AllowUnresolved
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Template not found: '$Path'."
    }

    $text = [System.IO.File]::ReadAllText($Path)

    foreach ($key in $Token.Keys) {
        $text = $text.Replace('{{' + $key + '}}', [string] $Token[$key])
    }

    if (-not $AllowUnresolved) {
        $left = [regex]::Matches($text, '\{\{[A-Z0-9_]+\}\}') | ForEach-Object { $_.Value } | Sort-Object -Unique

        if ($left) {
            throw "Template '$([System.IO.Path]::GetFileName($Path))' has tokens nothing filled in: $($left -join ', ')"
        }
    }

    return $text
}

function Save-Text {
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][string] $Text
    )

    $directory = Split-Path -Parent $Path

    if ($directory -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }

    [System.IO.File]::WriteAllText($Path, $Text, [System.Text.UTF8Encoding]::new($false))
}

# ---------------------------------------------------------------------------------------------
#  Pre-flight gates
#
#  Every one is read-only. Each prints its own line and throws on the first failure, so the
#  output reads as a checklist that stops where the problem is. The caller picks which gates
#  apply: scaffolding release notes has no business running the test suite.
# ---------------------------------------------------------------------------------------------

function Test-GateTooling {
    Write-Check 'tooling'

    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        Write-Failed
        throw "The GitHub CLI (gh) is not on PATH. Install it from https://cli.github.com and run 'gh auth login'."
    }

    $status = Invoke-Gh -Arguments @('auth', 'status') -AllowFailure

    if ($status.ExitCode -ne 0) {
        Write-Failed
        Write-CapturedOutput $status.Output
        throw "gh is installed but not signed in. Run 'gh auth login'."
    }

    $account = if ($status.Output -match 'account (\S+)') { $Matches[1] } else { 'signed in' }
    Write-Done $account
}

function Test-GateTree {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [Parameter(Mandatory)][string] $Branch,
        [string[]] $AllowDirty = @()
    )

    Write-Check 'branch and tree'

    # Without this the sync check below compares against a stale remote ref and passes when it
    # should not. It is the only gate that touches the network. --tags matters as well: the
    # tag gate reads local tags to work out which version came last, and a local tag list that
    # is missing what origin already has would let a released version look free.
    Invoke-Git -Arguments @('-C', $RepoRoot, 'fetch', 'origin', '--tags', '--quiet') -FailureMessage 'Could not reach origin.' | Out-Null

    $current = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-parse', '--abbrev-ref', 'HEAD')).Output

    if ($current -ne $Branch) {
        Write-Failed
        throw "A release runs from '$Branch'; HEAD is on '$current'. Land your work on '$Branch' first."
    }

    # --untracked-files=all matters: without it git collapses a wholly untracked directory to
    # 'docs/', which never matches the specific file an AllowDirty caller is expecting.
    $dirty = (Invoke-Git -Arguments @('-C', $RepoRoot, 'status', '--porcelain', '--untracked-files=all')).Output

    if ($dirty) {
        $unexpected = $dirty -split '\r?\n' | Where-Object {
            $path = $_.Substring(3).Trim('"')
            $path -notin $AllowDirty
        }

        if ($unexpected) {
            Write-Failed
            Write-CapturedOutput $unexpected
            $allowed = if ($AllowDirty) { " Only $($AllowDirty -join ' and ') may be uncommitted here." } else { '' }
            throw "The working tree has changes that are not part of this release.$allowed"
        }
    }

    $local = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-parse', $Branch)).Output
    $remote = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-parse', "origin/$Branch")).Output

    if ($local -ne $remote) {
        Write-Failed
        $ahead = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-list', '--count', "origin/$Branch..$Branch")).Output
        $behind = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-list', '--count', "$Branch..origin/$Branch")).Output
        throw "'$Branch' and 'origin/$Branch' disagree: $ahead commit(s) ahead, $behind behind. Push or pull before releasing."
    }

    Write-Done "$Branch, clean, in sync"
}

function Test-GateAncestor {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [string] $Released = 'master',
        [string] $Development = 'dev'
    )

    Write-Check "$Released ancestor of $Development"

    $result = Invoke-Git `
        -Arguments @('-C', $RepoRoot, 'merge-base', '--is-ancestor', "origin/$Released", "origin/$Development") `
        -AllowFailure

    if ($result.ExitCode -ne 0) {
        Write-Failed
        throw @"
'origin/$Released' is not an ancestor of 'origin/$Development', so the fast-forward would fail.

Something has been committed to '$Released' that is not on '$Development'. The repository ruleset
blocks force-pushing and cannot be bypassed, so the fix is to merge '$Released' into
'$Development' first and release from the result.
"@
    }

    $behind = (Invoke-Git -Arguments @('-C', $RepoRoot, 'rev-list', '--count', "origin/$Released..origin/$Development")).Output
    Write-Done "$behind commit(s) to promote"
}

# What already exists for a version: the tag here, the tag on origin, and the GitHub release.
# Read-only, like every other gate helper, and the one place that knows how to ask. The tag
# gate reads it to decide, and a republish tears down exactly what it reported, so the two
# cannot disagree about what is there.
function Get-ReleaseState {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [Parameter(Mandatory)][string] $Version
    )

    $tag = "v$Version"

    $local = [bool] (Invoke-Git -Arguments @('-C', $RepoRoot, 'tag', '--list', $tag)).Output
    $remote = [bool] (Invoke-Git -Arguments @('-C', $RepoRoot, 'ls-remote', '--tags', 'origin', "refs/tags/$tag")).Output

    $hasRelease = $false
    $isDraft = $false
    $url = ''

    # gh is a hard requirement of the publish path and merely useful in the notes path, so an
    # absent gh means "cannot say" rather than "there is no release".
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        $view = Invoke-Gh -Arguments @(
            'release', 'view', $tag,
            '--repo', (Get-RepoSlug -RepoRoot $RepoRoot),
            '--json', 'isDraft,url'
        ) -AllowFailure

        if ($view.ExitCode -eq 0) {
            $json = $view.Output | ConvertFrom-Json
            $hasRelease = $true
            $isDraft = [bool] $json.isDraft
            $url = [string] $json.url
        }
    }

    return [pscustomobject]@{
        Tag        = $tag
        LocalTag   = $local
        RemoteTag  = $remote
        HasRelease = $hasRelease
        IsDraft    = $isDraft
        Url        = $url
        Anything   = ($local -or $remote -or $hasRelease)
    }
}

# What a republish is about to delete, in the order it deletes it. The gate says it in one
# line, and the confirmation says it again beside everything else that is about to happen.
function Get-ReleaseStateSummary {
    param([Parameter(Mandatory)] $State)

    $parts = @()

    if ($State.HasRelease) { $parts += 'draft' }
    if ($State.RemoteTag) { $parts += 'tag on origin' }
    if ($State.LocalTag) { $parts += 'local tag' }

    if (-not $parts) {
        return 'nothing'
    }

    return ($parts -join ', ')
}

function Test-GateTagFree {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [Parameter(Mandatory)][string] $Version,
        [switch] $Republish
    )

    Write-Check 'tag and release'

    $tag = "v$Version"
    $state = Get-ReleaseState -RepoRoot $RepoRoot -Version $Version

    # Where the line is, with or without -Republish. A draft is private and yours to redo; a
    # published release has been announced to whoever watches the repository, and its asset
    # may already be on somebody's disk. Replacing one would change what a version means
    # after people had it, so the answer to a bad published release is the next version.
    if ($state.HasRelease -and -not $state.IsDraft) {
        Write-Failed
        throw @"
The release '$tag' is published, so it cannot be replaced.

A draft can be deleted and built again because nobody has seen it. A published release has
been announced and may already have been downloaded. Bump the version and release that.
"@
    }

    if (-not $Republish) {
        # Origin first, local last. The branch gate fetches tags, so a tag on origin is always
        # here too by the time this runs; leading with the local copy would send the reader
        # after a tag that comes straight back on the next run.
        if ($state.HasRelease) {
            Write-Failed
            throw @"
A draft release for '$tag' already exists.

  $($state.Url)

Re-run with -Republish to delete that draft and its tag and build $Version again, or pick
another version.
"@
        }

        if ($state.RemoteTag) {
            Write-Failed
            throw @"
The tag '$tag' is already on origin, so $Version has been released.

Deleting it here will not help: the branch gate fetches tags, so it returns on the next run.
Re-run with -Republish to replace it, or pick a newer version.
"@
        }

        if ($state.LocalTag) {
            Write-Failed
            throw "The tag '$tag' exists here but not on origin. Delete it with 'git tag -d $tag' or pick another version."
        }
    }

    # The version being replaced is itself the newest tag, so it sits out its own comparison.
    $exclude = if ($Republish) { $tag } else { '' }
    $latest = Get-LatestVersionTag -RepoRoot $RepoRoot -Exclude $exclude

    if ($latest -and [version] $Version -le $latest.Version) {
        Write-Failed
        throw "Version $Version does not come after the newest tag, $($latest.Tag). Releases only move forward."
    }

    $note = if ($Republish -and $state.Anything) {
        "replacing $tag - $(Get-ReleaseStateSummary $state)"
    }
    elseif ($latest) {
        "$tag is free, after $($latest.Tag)"
    }
    else {
        "$tag is free, first release"
    }

    Write-Done $note
}

function Test-GateVersionMatch {
    param(
        [Parameter(Mandatory)][string] $PropsPath,
        [Parameter(Mandatory)][string] $Version
    )

    Write-Check 'version'

    $actual = Get-RepoVersion -PropsPath $PropsPath

    if ($actual -ne $Version) {
        Write-Failed
        throw @"
Directory.Build.props says $actual but you asked to release $Version.

Either the version bump has not been committed and pushed to dev yet, or the wrong number was
passed. Run 'pwsh .\build\New-ReleaseNotes.ps1 -Version $Version' if the bump is still to do.
"@
    }

    Write-Done $actual
}

function Test-GateNotesAbsent {
    param(
        [Parameter(Mandatory)][string] $NotesPath,
        [switch] $Force
    )

    Write-Check 'release notes'

    if ((Test-Path -LiteralPath $NotesPath -PathType Leaf) -and -not $Force) {
        Write-Failed
        $relative = Split-Path -Leaf $NotesPath
        throw "'$relative' already exists. Edit it, or pass -Force to start again from the template."
    }

    Write-Done 'ready to scaffold'
}

# Whether a vNext file says anything yet. Headings, blank lines and HTML comments are the stub's
# whole content, so a file made only of those has nothing to release.
function Test-NotesHaveContent {
    param([Parameter(Mandatory)][AllowEmptyString()][string] $Text)

    $withoutComments = [regex]::Replace($Text, '(?s)<!--.*?-->', '')

    $content = $withoutComments -split '\r?\n' |
        Where-Object { $_.Trim() -and $_ -notmatch '^\s{0,3}#{1,6}(\s|$)' }

    return [bool] $content
}

# The committed copy of a file, read as UTF-8 whatever the console's code page is - the notes
# are full of dashes that a default decode turns into mojibake. $null when HEAD has no such file.
function Get-CommittedText {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [Parameter(Mandatory)][string] $RelativePath
    )

    $previous = [Console]::OutputEncoding

    try {
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $lines = & git -C $RepoRoot show "HEAD:$RelativePath" 2>$null
        $code = $LASTEXITCODE
    }
    finally {
        [Console]::OutputEncoding = $previous
    }

    if ($code -ne 0) {
        return $null
    }

    return (@($lines) -join "`n") + "`n"
}

# Where this release's notes come from: vNext as it stands in the working tree, or, when that
# is already back to the stub, vNext as it was last committed. The second is what makes a
# re-run with -Force produce the same notes as the first run rather than an empty file - the
# first run reset vNext, but did not commit, so HEAD still has the notes it moved.
function Test-GateVNext {
    param(
        [Parameter(Mandatory)][string] $RepoRoot,
        [Parameter(Mandatory)][string] $VNextRelative
    )

    Write-Check 'vNext notes'

    $path = Join-Path $RepoRoot ($VNextRelative -replace '/', [System.IO.Path]::DirectorySeparatorChar)

    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $text = [System.IO.File]::ReadAllText($path)

        if (Test-NotesHaveContent $text) {
            Write-Done 'working tree'
            return [pscustomobject]@{ Text = $text; Source = 'working tree' }
        }
    }

    $committed = Get-CommittedText -RepoRoot $RepoRoot -RelativePath $VNextRelative

    if ($null -ne $committed -and (Test-NotesHaveContent $committed)) {
        Write-Done 'HEAD; working tree is the stub'
        return [pscustomobject]@{ Text = $committed; Source = 'HEAD' }
    }

    Write-Failed
    throw "'$VNextRelative' has nothing in it beyond headings, here or in HEAD. Write the release's notes there first."
}

# vNext's text as this version's notes: the title names the version, the stub's guidance
# comment is gone, and a heading with nothing under it - the stub's empty Fixes, most often -
# is dropped, because an empty section reads worse than no section.
function ConvertTo-ReleaseNotes {
    param(
        [Parameter(Mandatory)][string] $Text,
        [Parameter(Mandatory)][string] $Version
    )

    $newline = if ($Text -match '\r\n') { "`r`n" } else { "`n" }

    # Only the stub's own comment, recognized by naming this script. Any other comment someone
    # wrote into vNext was put there on purpose and travels with the notes.
    $body = [regex]::Replace($Text.TrimStart([char] 0xFEFF), '(?s)<!--(?:(?!-->).)*?New-ReleaseNotes\.ps1.*?-->[ \t]*\r?\n?', '')

    $lines = [System.Collections.Generic.List[string]]::new([string[]] ($body -split '\r?\n'))

    # A heading is empty when the next thing under it is a heading of the same or a higher
    # level, or the end of the file. Removing one can empty its parent, so go until nothing moves.
    do {
        $removed = $false
        $inFence = $false
        $headings = @()

        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match '^\s{0,3}(```|~~~)') {
                $inFence = -not $inFence
            }
            elseif (-not $inFence -and $lines[$i] -match '^\s{0,3}(#{1,6})(\s|$)') {
                $headings += [pscustomobject]@{ Index = $i; Level = $Matches[1].Length }
            }
        }

        for ($h = $headings.Count - 1; $h -ge 0 -and -not $removed; $h--) {
            $heading = $headings[$h]

            if ($heading.Level -eq 1) {
                continue
            }

            $next = $heading.Index + 1
            while ($next -lt $lines.Count -and -not $lines[$next].Trim()) {
                $next++
            }

            $following = if ($h + 1 -lt $headings.Count) { $headings[$h + 1] } else { $null }
            $atEnd = $next -ge $lines.Count
            $atSibling = $following -and $following.Index -eq $next -and $following.Level -le $heading.Level

            if ($atEnd -or $atSibling) {
                $lines.RemoveRange($heading.Index, $next - $heading.Index)
                $removed = $true
            }
        }
    } while ($removed)

    $title = "# Marqora v$Version - What's New"
    $h1 = -1

    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^#\s') {
            $h1 = $i
            break
        }
    }

    if ($h1 -lt 0) {
        $lines.InsertRange(0, [string[]] @($title, ''))
    }
    elseif ($lines[$h1] -match '\bvNext\b') {
        $lines[$h1] = $lines[$h1] -replace '\bvNext\b', "v$Version"
    }
    else {
        $lines[$h1] = $title
    }

    # Collapse the blank runs a removed comment or section leaves behind, and end on one newline.
    $joined = ($lines -join $newline).Trim()
    $joined = [regex]::Replace($joined, '(\r?\n){3,}', $newline + $newline)

    return $joined + $newline
}

# What a notes file actually says, with the scaffolding stripped out: no HTML comments, no
# placeholder lines, no blank runs. Comparing two files this way asks whether they differ in
# substance rather than in whitespace.
function Get-NotesSubstance {
    param([Parameter(Mandatory)][AllowEmptyString()][string] $Text)

    $withoutComments = [regex]::Replace($Text, '(?s)<!--.*?-->', '')

    $lines = $withoutComments -split '\r?\n' |
        Where-Object { $_ -notmatch 'TODO' } |
        ForEach-Object { $_.TrimEnd() } |
        Where-Object { $_ }

    return ($lines -join "`n").Trim()
}

function Test-GateNotesReady {
    param(
        [Parameter(Mandatory)][string] $NotesPath,
        [Parameter(Mandatory)][string] $TemplatePath,
        [Parameter(Mandatory)][string] $Version
    )

    Write-Check 'release notes'

    if (-not (Test-Path -LiteralPath $NotesPath -PathType Leaf)) {
        Write-Failed
        throw @"
No release notes at '$NotesPath'.

Run 'pwsh .\build\New-ReleaseNotes.ps1 -Version $Version', fill them in, and commit them to dev.
"@
    }

    $text = [System.IO.File]::ReadAllText($NotesPath)
    $lines = $text -split '\r?\n'
    $todos = for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match 'TODO') {
            '{0,6}: {1}' -f ($i + 1), $lines[$i].Trim()
        }
    }

    if ($todos) {
        Write-Failed
        Write-CapturedOutput $todos
        throw 'The release notes still carry template placeholders. Fill them in and commit before releasing.'
    }

    # The placeholder check above already catches a scaffold nobody opened. This catches the
    # other half of the same mistake: placeholders deleted, nothing written in their place.
    # Both sides are reduced to their real content first - no guidance comment, no placeholder
    # lines, no blank runs - so that deleting the comment does not read as having written
    # something.
    $pristine = Expand-Template -Path $TemplatePath -Token @{ VERSION = $Version }

    if ((Get-NotesSubstance $text) -ceq (Get-NotesSubstance $pristine)) {
        Write-Failed
        throw 'The release notes say nothing the template did not. Write them before releasing.'
    }

    $words = ($text -split '\s+' | Where-Object { $_ }).Count
    Write-Done "$words words"
}

function Test-GateTests {
    param(
        [Parameter(Mandatory)][string] $Solution,
        [Parameter(Mandatory)][string] $Configuration,
        [switch] $Stream
    )

    Write-Check 'tests'
    Invoke-Dotnet `
        -Arguments @('test', $Solution, '-c', $Configuration, '--nologo') `
        -FailureMessage 'Tests failed.' `
        -Stream:$Stream
    Write-Done 'passed'
}

function Test-GateHeaders {
    param([Parameter(Mandatory)][string] $ScriptPath)

    Write-Check 'licence headers'

    $output = & pwsh -NoProfile -File $ScriptPath -Check 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0) {
        Write-Failed
        Write-CapturedOutput $output
        throw 'Some files are missing the licence header. Run: pwsh .\build\Add-FileHeaders.ps1'
    }

    Write-Done
}

function Test-GateNetworkClaim {
    param([Parameter(Mandatory)][string] $ScriptPath)

    Write-Check 'network claim'

    $output = & pwsh -NoProfile -File $ScriptPath -Check 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0) {
        Write-Failed
        Write-CapturedOutput $output
        throw 'The retired network claim is still somewhere it should not be. Run: pwsh .\build\Test-NetworkClaim.ps1'
    }

    Write-Done
}

function Test-GateNoPlans {
    param([Parameter(Mandatory)][string] $ScriptPath)

    Write-Check 'no plans'

    $output = & pwsh -NoProfile -File $ScriptPath -Check 2>&1
    $code = $LASTEXITCODE

    if ($code -ne 0) {
        Write-Failed
        Write-CapturedOutput $output
        throw 'A plan, or a pointer to one, is in the tree. Run: pwsh .\build\Test-NoPlans.ps1'
    }

    Write-Done
}

# Runs after the test gate, whose `dotnet test` has already compiled everything with warnings
# left as warnings. An incremental build here would recompile nothing and so see no warning;
# --no-incremental makes every project compile again under -warnaserror.
#
# The solution builds for x64 alone, because the test projects name x64 and reference WebRender:
# an ARM64 option across the solution would pull WebRender to ARM64 underneath them. Every other
# architecture compiles the two executables by name, which reaches everything that ships.
function Test-GateBuild {
    param(
        [Parameter(Mandatory)][string] $Solution,
        [Parameter(Mandatory)][string[]] $Executables,
        [Parameter(Mandatory)][string] $Configuration,
        [switch] $Stream
    )

    Write-Check 'build, no warnings'
    Invoke-Dotnet `
        -Arguments @('build', $Solution, '-c', $Configuration, '-warnaserror', '--no-incremental', '--nologo') `
        -FailureMessage 'The build produced errors or warnings.' `
        -Stream:$Stream
    Write-Done 'clean'

    foreach ($architecture in $MqReleaseArchitectures | Where-Object { $_ -ne 'x64' }) {
        Write-Check "build $architecture, no warnings"

        foreach ($project in $Executables) {
            Invoke-Dotnet `
                -Arguments @('build', $project, '-c', $Configuration, "-p:MarqoraArch=$architecture", '-warnaserror', '--no-incremental', '--nologo') `
                -FailureMessage "The $architecture build produced errors or warnings." `
                -Stream:$Stream
        }

        Write-Done 'clean'
    }
}

# ---------------------------------------------------------------------------------------------
#  Repository identity
# ---------------------------------------------------------------------------------------------

# owner/name, read from the origin remote rather than hard-coded, so a fork behaves sensibly.
function Get-RepoSlug {
    param([Parameter(Mandatory)][string] $RepoRoot)

    $url = (Invoke-Git -Arguments @('-C', $RepoRoot, 'remote', 'get-url', 'origin')).Output

    if ($url -match '[:/]([^/:]+)/([^/]+?)(\.git)?$') {
        return "$($Matches[1])/$($Matches[2])"
    }

    throw "Could not work out the GitHub repository from the origin remote: '$url'"
}

# ---------------------------------------------------------------------------------------------
#  Packaging
#
#  Shared by New-Release.ps1 and New-DevBuild.ps1. Both produce the same shape of zip, and
#  differ only in where the version comes from and whether anything downstream is entitled to
#  trust it. Everything a caller might want to vary is a parameter, so neither script reaches
#  into the other's variables.
# ---------------------------------------------------------------------------------------------

# What a release contains: one zip per entry, in this order. The one list, so the build, the
# gates and the upload cannot disagree about it. Each word is the value of MarqoraArch in
# Directory.Build.props and the end of the runtime identifier, so nothing translates between them.
$MqReleaseArchitectures = @('x64', 'arm64')

function Get-ReleaseBaseName {
    param(
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $Architecture
    )

    return "Marqora-$Version-win-$Architecture"
}

function Get-ReleaseZipName {
    param(
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $Architecture
    )

    return (Get-ReleaseBaseName -Version $Version -Architecture $Architecture) + '.zip'
}

# The requirements section of README.txt. ARM64 states Windows 11 alone because that is what the
# laptop check proves: Windows 10 on ARM is not blocked, it is just not promised.
function Get-ReleaseRequirement {
    param([Parameter(Mandatory)][string] $Architecture)

    switch ($Architecture) {
        'x64' { return "  * Windows 10 1809 (build 17763) or later. Windows 11 recommended.`n  * 64-bit (x64)." }
        'arm64' { return '  * Windows 11 on ARM.' }
        default { throw "No requirement is written for the architecture '$Architecture'." }
    }
}

# Whether this PC can start an executable built for that architecture, which decides whether a
# check may run it. Windows 11 on ARM runs x64 under emulation; nothing runs ARM64 on an x64 PC.
function Test-CanRunArchitecture {
    param([Parameter(Mandatory)][string] $Architecture)

    $machine = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()

    return $machine -eq $Architecture -or $machine -eq 'arm64'
}

# Proof that a publish is the architecture its zip will claim. An x64 PC cannot start an ARM64
# build, so this reads what it cannot run: the header of every .exe and .dll.
#
# A file passes if its machine type is the architecture's, or if it is CPU-neutral .NET, which
# runs on either. CPU-neutral means the x86 machine type AND the IL-only flag AND no request for
# 32 bits: a real x86 DLL has the same machine type, so the machine type alone would pass one. A
# file that cannot be read fails rather than being skipped, because every file in a good publish
# can be.
#
# Throws, after Write-Failed, naming every file that does not belong; returns the summary for
# Write-Done.
function Assert-PublishArchitecture {
    param(
        [Parameter(Mandatory)][string] $PublishDir,
        [Parameter(Mandatory)][string] $Architecture
    )

    $expected = switch ($Architecture) {
        'x64' { [System.Reflection.PortableExecutable.Machine]::Amd64 }
        'arm64' { [System.Reflection.PortableExecutable.Machine]::Arm64 }
        default { throw "No machine type is known for the architecture '$Architecture'." }
    }

    $native = 0
    $neutral = 0
    $wrong = New-Object System.Collections.Generic.List[string]

    $files = Get-ChildItem -LiteralPath $PublishDir -Recurse -File |
        Where-Object { $_.Extension -in @('.exe', '.dll') }

    foreach ($file in $files) {
        $relative = [System.IO.Path]::GetRelativePath($PublishDir, $file.FullName)
        $stream = [System.IO.File]::OpenRead($file.FullName)
        $reader = [System.Reflection.PortableExecutable.PEReader]::new($stream)

        try {
            # PowerShell swallows what a property getter throws, so a file that is not a PE image
            # arrives here as $null rather than as an exception.
            $headers = $reader.PEHeaders

            if (-not $headers) {
                $wrong.Add("$relative (cannot be read)")
                continue
            }

            $machine = $headers.CoffHeader.Machine

            if ($machine -eq $expected) {
                $native++
                continue
            }

            $flags = if ($headers.CorHeader) { $headers.CorHeader.Flags } else { [System.Reflection.PortableExecutable.CorFlags] 0 }
            $ilOnly = $flags.HasFlag([System.Reflection.PortableExecutable.CorFlags]::ILOnly)
            $wants32Bit = $flags.HasFlag([System.Reflection.PortableExecutable.CorFlags]::Requires32Bit)

            if ($machine -eq [System.Reflection.PortableExecutable.Machine]::I386 -and $ilOnly -and -not $wants32Bit) {
                $neutral++
            }
            else {
                $wrong.Add("$relative ($machine)")
            }
        }
        catch {
            $wrong.Add("$relative (cannot be read)")
        }
        finally {
            $reader.Dispose()
            $stream.Dispose()
        }
    }

    if ($wrong.Count -gt 0) {
        Write-Failed
        throw "$($wrong.Count) file(s) in the $Architecture publish are not built for $($Architecture):`n  $($wrong -join "`n  ")"
    }

    if ($native -eq 0) {
        Write-Failed
        throw "No native file for $Architecture in '$PublishDir'."
    }

    return "$native $Architecture, $neutral CPU-neutral"
}

# The version to name the archive after. The executable is the ground truth for what was
# actually built; PropsPath is a second opinion for the case where it carries no version at all.
function Get-PublishedVersion {
    param(
        [Parameter(Mandatory)][string] $Exe,
        [string] $PropsPath
    )

    $productVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).ProductVersion

    if ($productVersion) {
        # Build metadata after a '+' is for diagnostics, not for a file name.
        $clean = $productVersion.Split('+')[0].Trim()

        if ($clean) {
            return $clean
        }
    }

    if ($PropsPath -and (Test-Path -LiteralPath $PropsPath)) {
        $node = ([xml] (Get-Content -LiteralPath $PropsPath -Raw)).SelectSingleNode('//Version')

        if ($node -and $node.InnerText) {
            return $node.InnerText.Trim()
        }
    }

    throw 'Could not determine the version to name the release after.'
}

# Publishes a program that ships beside the app and merges it into the app's published folder,
# for the release and the dev build alike: a build that leaves one out would not notice it had
# stopped compiling against the libraries it shares with the app, and a dev zip would ship
# without it.
#
# marqora-cli and the theme manager ship in the same app\ folder, sharing the runtime, the web
# shell and the themes (CLI-PKG-01). Each is published on its own and merged in, rather than by
# pointing every publish at one folder, so that a file two of them would both write is compared
# instead of quietly won by whichever came second. build\Publish.props is what makes them equal;
# this is what notices if they stop being.
#
# Throws, after Write-Failed, on anything wrong. Returns the version its executable carries and
# the summary for Write-Done.
function Merge-ProgramIntoPublish {
    param(
        [Parameter(Mandatory)][string] $Project,
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $PublishDir,
        [Parameter(Mandatory)][string] $StagingRoot,
        [Parameter(Mandatory)][string] $Configuration,
        [Parameter(Mandatory)][string] $Architecture,
        [string[]] $ExtraArguments = @(),
        [switch] $ShowBuildOutput
    )

    $ownPublishDir = Join-Path $StagingRoot $Name

    Invoke-Dotnet `
        -Arguments (@('publish', $Project, '-c', $Configuration, '-o', $ownPublishDir, "-p:MarqoraArch=$Architecture") + $ExtraArguments + @('--nologo')) `
        -FailureMessage "The $Name publish failed." `
        -Stream:$ShowBuildOutput

    $differing = New-Object System.Collections.Generic.List[string]
    $own = New-Object System.Collections.Generic.List[string]
    $shared = 0

    foreach ($file in Get-ChildItem -LiteralPath $ownPublishDir -Recurse -File) {
        $relative = [System.IO.Path]::GetRelativePath($ownPublishDir, $file.FullName)
        $inApp = Join-Path $PublishDir $relative

        if (-not (Test-Path -LiteralPath $inApp -PathType Leaf)) {
            $own.Add($relative)
        }
        elseif ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $inApp).Hash) {
            $differing.Add($relative)
        }
        else {
            $shared++
        }
    }

    if ($differing.Count -gt 0) {
        Write-Failed
        throw "$Name and the app publish different copies of $($differing.Count) shared file(s), and only one copy can ship:`n  $($differing -join "`n  ")`nCheck that both projects import build\Publish.props and reference the same package versions."
    }

    foreach ($relative in $own) {
        $destination = Join-Path $PublishDir $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $ownPublishDir $relative) -Destination $destination
    }

    Remove-Item -LiteralPath $ownPublishDir -Recurse -Force

    $exe = Join-Path $PublishDir "$Name.exe"

    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        Write-Failed
        throw "The $Name publish completed but no $Name.exe reached '$PublishDir'."
    }

    $version = Get-PublishedVersion -Exe $exe

    return [pscustomobject]@{
        Exe     = $exe
        Version = $version
        Summary = "v$version, $($own.Count) files of its own, $shared shared"
    }
}

# marqora-cli, merged in as above.
#
# One version for both (CLI-VB-VER-01): read from the executable as the installer reads the
# app's, and asked of the CLI itself, which answers from the same ProductVersion About shows.
# The asking needs a PC that can run the build. Where it cannot, the file's properties are the
# whole check, and the summary says so.
#
# Throws, after Write-Failed, on anything wrong; returns the summary for Write-Done.
function Add-CliToPublish {
    param(
        [Parameter(Mandatory)][string] $CliProject,
        [Parameter(Mandatory)][string] $PublishDir,
        [Parameter(Mandatory)][string] $StagingRoot,
        [Parameter(Mandatory)][string] $Configuration,
        [Parameter(Mandatory)][string] $AppVersion,
        [Parameter(Mandatory)][string] $Architecture,
        [string[]] $ExtraArguments = @(),
        [switch] $ShowBuildOutput
    )

    $cli = Merge-ProgramIntoPublish `
        -Project $CliProject `
        -Name 'marqora-cli' `
        -PublishDir $PublishDir `
        -StagingRoot $StagingRoot `
        -Configuration $Configuration `
        -Architecture $Architecture `
        -ExtraArguments $ExtraArguments `
        -ShowBuildOutput:$ShowBuildOutput

    if (-not (Test-CanRunArchitecture -Architecture $Architecture)) {
        if ($cli.Version -ne $AppVersion) {
            Write-Failed
            throw "marqora-cli is not at the app's version: the app is $AppVersion and marqora-cli.exe is $($cli.Version). This PC cannot run the $Architecture build, so the file's properties are all that was read."
        }

        return "$($cli.Summary), version read from the file"
    }

    $cliAnswer = (& $cli.Exe version 2>&1 | Out-String).Trim()

    if ($LASTEXITCODE -ne 0 -or $cli.Version -ne $AppVersion -or $cliAnswer -notmatch [regex]::Escape($AppVersion)) {
        Write-Failed
        throw "marqora-cli is not at the app's version: the app is $AppVersion, marqora-cli.exe is $($cli.Version), and 'marqora-cli version' said '$cliAnswer'."
    }

    return $cli.Summary
}

# The theme manager, merged in the same way. It is a windowed program with nothing to ask its
# version of, so the file's properties are the whole check. Its two WinUI resources are looked
# for as the app's are: without either it starts, shows nothing and dies.
#
# Throws, after Write-Failed, on anything wrong; returns the summary for Write-Done.
function Add-ThemeManagerToPublish {
    param(
        [Parameter(Mandatory)][string] $ThemeManagerProject,
        [Parameter(Mandatory)][string] $PublishDir,
        [Parameter(Mandatory)][string] $StagingRoot,
        [Parameter(Mandatory)][string] $Configuration,
        [Parameter(Mandatory)][string] $AppVersion,
        [Parameter(Mandatory)][string] $Architecture,
        [string[]] $ExtraArguments = @(),
        [switch] $ShowBuildOutput
    )

    $manager = Merge-ProgramIntoPublish `
        -Project $ThemeManagerProject `
        -Name 'marqora-themes' `
        -PublishDir $PublishDir `
        -StagingRoot $StagingRoot `
        -Configuration $Configuration `
        -Architecture $Architecture `
        -ExtraArguments $ExtraArguments `
        -ShowBuildOutput:$ShowBuildOutput

    foreach ($required in @('marqora-themes.pri', 'ThemesApp.xbf')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PublishDir $required) -PathType Leaf)) {
            Write-Failed
            throw "The theme manager's publish is missing '$required'. It would install but not start."
        }
    }

    if ($manager.Version -ne $AppVersion) {
        Write-Failed
        throw "The theme manager is not at the app's version: the app is $AppVersion and marqora-themes.exe is $($manager.Version)."
    }

    return $manager.Summary
}

# Lays the published app out next to the installer scripts, in the shape the zip ships:
#
#     README.txt  Install.cmd  Uninstall.cmd  install\  app\
#
# Returns the staged root, which is what New-ReleaseArchive compresses.
function New-StagedRelease {
    param(
        [Parameter(Mandatory)][string] $PublishDir,
        [Parameter(Mandatory)][string] $Version,
        [Parameter(Mandatory)][string] $StagingRoot,
        [Parameter(Mandatory)][string] $InstallerSource,
        [Parameter(Mandatory)][string] $AssociationScript,
        [Parameter(Mandatory)][string] $Architecture
    )

    $root = Join-Path $StagingRoot (Get-ReleaseBaseName -Version $Version -Architecture $Architecture)

    New-Item -ItemType Directory -Path $root -Force | Out-Null

    # A move rather than a copy: same volume, so this is a rename, and copying 180 MB twice
    # to produce one zip is time spent for nothing.
    Move-Item -LiteralPath $PublishDir -Destination (Join-Path $root 'app')

    $installDir = Join-Path $root 'install'
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null

    foreach ($file in @('Install.ps1', 'Uninstall.ps1', 'UserPath.ps1')) {
        Copy-Item -LiteralPath (Join-Path $InstallerSource $file) -Destination $installDir -Force
    }

    # The association script lives in build\ because it is useful on its own during
    # development. The installer needs its own copy, so there is exactly one source for it
    # and no chance of the shipped copy drifting from the one that gets tested by hand.
    Copy-Item -LiteralPath $AssociationScript -Destination $installDir -Force

    foreach ($file in @('Install.cmd', 'Uninstall.cmd')) {
        Copy-Item -LiteralPath (Join-Path $InstallerSource $file) -Destination $root -Force
    }

    # The readme carries the version so a zip that has been sitting in a downloads folder
    # for six months still says which one it is, and which kind of PC it is for. Expand-Template
    # refuses a token nothing filled, so a forgotten one fails here rather than reaching a zip.
    $readme = Expand-Template -Path (Join-Path $InstallerSource 'README.txt') -Token @{
        VERSION     = $Version
        ZIP         = Get-ReleaseZipName -Version $Version -Architecture $Architecture
        REQUIREMENT = Get-ReleaseRequirement -Architecture $Architecture
    }

    Save-Text -Path (Join-Path $root 'README.txt') -Text $readme

    return $root
}

function New-ReleaseArchive {
    param(
        [Parameter(Mandatory)][string] $StagedRoot,
        [Parameter(Mandatory)][string] $ZipPath
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem

    if (Test-Path -LiteralPath $ZipPath) {
        Remove-Item -LiteralPath $ZipPath -Force
    }

    # No base directory: what comes out of the zip is the release itself, not a folder
    # containing it. Explorer's Extract All already proposes a destination named after the
    # zip, so the double-click path still lands in a folder of its own.
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $StagedRoot,
        $ZipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)
}
