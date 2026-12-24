#Requires -Version 5.1

<#
.SYNOPSIS
    Installs Marqora for the current user.

.DESCRIPTION
    Copies the app out of the extracted release folder into %LOCALAPPDATA%\Programs\Marqora,
    then wires up the things that make it feel installed rather than merely copied: a Start
    menu shortcut, an optional desktop shortcut, the markdown file associations, and an entry
    in Settings > Apps with a working Uninstall button.

    Everything is per-user. Nothing is written outside HKCU and the user's own profile, so no
    elevation is needed and a locked-down machine is no obstacle. The app already keeps its
    state in %LOCALAPPDATA%\PaulTechGuy\Marqora and its associations in HKCU, so a per-user
    install is not a compromise here - it is the shape the app was already built for.

    Two details are worth knowing about, because both are invisible when they work:

    - Mark of the Web. Files extracted from a downloaded zip carry a zone marker, and an
      unsigned executable carrying one is exactly what SmartScreen blocks with the full-screen
      "Windows protected your PC" panel. Marqora has no code-signing certificate, so instead
      the marker is stripped from the installed copy (see Unblock-Payload). The user vets the
      download once, at the zip; they are not asked again every launch.

    - Stale files. An upgrade removes the old install directory rather than copying over it.
      Overlaying a new build on an old one leaves behind assemblies nothing references any
      more, and a self-contained .NET app that finds two versions of the same assembly fails
      in ways that look nothing like the actual cause. User data lives elsewhere and is never
      touched by this.

    The script is Windows PowerShell 5.1 compatible on purpose. pwsh 7 is not present on a
    stock Windows install, and requiring the user to install a shell before they can install
    the app defeats the point.

.PARAMETER InstallDir
    Where to install. Defaults to %LOCALAPPDATA%\Programs\Marqora. A path outside the user's
    profile will generally need elevation, which is not what this installer is for.

.PARAMETER NoStartMenuShortcut
    Skips the Start menu shortcut.

.PARAMETER NoDesktopShortcut
    Skips the desktop shortcut.

.PARAMETER NoFileAssociations
    Skips registering .md and its siblings. The app still opens files from its own File menu.

.PARAMETER AddToPath
    Adds the install's bin folder to your PATH, so marqora-cli runs from any terminal, without
    asking. Without it, an interactive install asks, and the answer is No unless you type yes;
    -Quiet never asks. Per user, no administrator. The uninstaller takes the entry out again, and
    only an entry this installer added: a folder already on PATH is left as yours. An upgrade over
    an install that added it keeps it, and moves an entry an older install made for the install
    folder itself over to bin.

.PARAMETER Force
    Proceeds when the target directory holds something that does not look like a previous
    Marqora install, and closes a running Marqora, or its theme manager, that has not
    responded to a polite request to shut down. Both are always asked to close first, with
    or without this.

.PARAMETER Quiet
    Suppresses progress output. Warnings and errors are still written and the exit code still
    reports them.

.EXAMPLE
    .\Install.cmd

    The normal path: double-click, or run from a prompt. Installs with every default.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\install\Install.ps1 -NoDesktopShortcut

    Installs without putting a shortcut on the desktop.

.NOTES
    Exit codes: 0 success, 1 failure.
#>

[CmdletBinding()]
param(
    [string] $InstallDir,

    [switch] $NoStartMenuShortcut,

    [switch] $NoDesktopShortcut,

    [switch] $NoFileAssociations,

    [switch] $AddToPath,

    [switch] $Force,

    [switch] $Quiet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Read-UserPath, Add-UserPathEntry and the rest: shared with Uninstall.ps1.
. (Join-Path $PSScriptRoot 'UserPath.ps1')

$appName = 'Marqora'
$exeName = 'Marqora.exe'
$cliExeName = 'marqora-cli.exe'

# The programs with a window, which are asked to close before their files are touched.
$processNames = @('Marqora', 'marqora-themes')
$publisher = 'PaulTechGuy'

# The ARP key name is the identity Windows Settings stores this install under. Like the
# ProgId, renaming it later would strand the entry already written on a user's machine.
$arpKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Marqora'

# Matches AppPaths.cs. Kept here as a literal rather than read from the app, because the
# uninstaller has to know it too and neither script can run the app to ask.
$dataDirectory = Join-Path $env:LOCALAPPDATA 'PaulTechGuy\Marqora'

$manifestName = 'install-manifest.json'
$uninstallFolder = 'uninstall'

# What goes on PATH: launchers for marqora-cli and nothing else. See New-CliLaunchers.
$binFolder = 'bin'

# The Evergreen WebView2 runtime's product code under EdgeUpdate. Stable, and the only
# reliable way to answer "is the runtime here" without trying to create one.
$webView2ProductId = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
$webView2Download = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'

$releasesPage = 'https://github.com/paultechguy/Marqora/releases/latest'

function Write-Step {
    param([string] $Message)

    if (-not $Quiet) {
        Write-Host $Message -ForegroundColor Cyan
    }
}

function Write-Detail {
    param([string] $Message)

    if (-not $Quiet) {
        Write-Host "  $Message" -ForegroundColor DarkGray
    }
}

function Write-Plain {
    param([string] $Message = '')

    if (-not $Quiet) {
        Write-Host $Message
    }
}

function Get-PayloadRoot {
    # Install.ps1 lives in install\ inside the extracted release; the app sits beside it
    # in app\. Deriving both from $PSScriptRoot means the release folder can be extracted
    # or renamed anywhere without the installer caring.
    $releaseRoot = Split-Path -Parent $PSScriptRoot
    $payload = Join-Path $releaseRoot 'app'
    $exe = Join-Path $payload $exeName

    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "This installer expects to find $exeName in '$payload'. Extract the whole release zip, keeping its folder structure, and run Install.cmd from the top of it."
    }

    return $payload
}

function Get-PayloadVersion {
    param([string] $Exe)

    $productVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).ProductVersion

    if (-not $productVersion) {
        return '0.0.0'
    }

    # A ProductVersion can carry build metadata after a '+'. Settings > Apps shows this
    # string verbatim, and a commit hash in the version column helps nobody.
    return $productVersion.Split('+')[0].Trim()
}

function Get-PayloadArchitecture {
    param([string] $Exe)

    # What this zip was built for, read from the executable rather than the zip's name, which a
    # renamed folder would lose. x64 or arm64, or $null for anything this cannot read. Marqora.exe
    # is always native, so the machine type in its header is the whole answer. The header's
    # offset sits at 0x3C, and the machine type follows the four-byte PE signature there.
    try {
        $stream = [System.IO.File]::OpenRead($Exe)

        try {
            $reader = New-Object System.IO.BinaryReader($stream)
            $stream.Position = 0x3C
            $stream.Position = $reader.ReadInt32() + 4
            $machine = $reader.ReadUInt16()
        }
        finally {
            $stream.Dispose()
        }
    }
    catch {
        return $null
    }

    switch ($machine) {
        0x8664 { return 'x64' }
        0xAA64 { return 'arm64' }
    }

    return $null
}

function Get-MachineArchitecture {
    # What this PC really is: x64 or arm64, or $null for anything else. Not $env:PROCESSOR_ARCHITECTURE:
    # under emulation that reports what this process is pretending to be. The value in the registry
    # is the machine-wide one, whatever the process reading it.
    try {
        $key = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        $value = (Get-ItemProperty -LiteralPath $key -Name 'PROCESSOR_ARCHITECTURE' -ErrorAction Stop).PROCESSOR_ARCHITECTURE
    }
    catch {
        return $null
    }

    switch ($value) {
        'AMD64' { return 'x64' }
        'ARM64' { return 'arm64' }
    }

    return $null
}

function Test-WebView2Runtime {
    # Marqora renders every preview through WebView2. Windows 11 ships the runtime and
    # Windows 10 gets it through Windows Update, so this is nearly always present - but
    # when it is missing the app fails at the first preview, and a warning here is far
    # cheaper than that diagnosis.
    $roots = @(
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$webView2ProductId",
        "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$webView2ProductId",
        "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$webView2ProductId"
    )

    foreach ($root in $roots) {
        try {
            $pv = (Get-ItemProperty -LiteralPath $root -Name 'pv' -ErrorAction Stop).pv
        }
        catch {
            continue
        }

        if ($pv -and $pv -ne '0.0.0.0') {
            return $true
        }
    }

    return $false
}

function Stop-RunningMarqora {
    $running = @(Get-Process -Name $processNames -ErrorAction SilentlyContinue)

    if ($running.Count -eq 0) {
        return
    }

    Write-Detail "asking $($running.Count) running instance(s) to close"

    # CloseMainWindow, not Stop-Process. This is the same request the window's close button
    # sends, so the app runs its own shutdown and gets to ask about unsaved documents.
    # Killing it outright would skip that, and an installer that throws away someone's
    # unsaved work to save them one click has made a bad trade on their behalf.
    foreach ($process in $running) {
        try {
            $process.CloseMainWindow() | Out-Null
        }
        catch {
            # No main window, or it exited between the enumeration and here. The wait
            # below settles either case.
        }
    }

    $deadline = (Get-Date).AddSeconds(15)

    while ((Get-Date) -lt $deadline -and @(Get-Process -Name $processNames -ErrorAction SilentlyContinue).Count -gt 0) {
        Start-Sleep -Milliseconds 250
    }

    $remaining = @(Get-Process -Name $processNames -ErrorAction SilentlyContinue)

    if ($remaining.Count -eq 0) {
        return
    }

    # Still up after fifteen seconds: either a save prompt is sitting there waiting for an
    # answer, or the process is wedged. Which of those it is, and what to do about it, is
    # the user's call - so only -Force makes it.
    if (-not $Force) {
        if (@($remaining | Where-Object { $_.ProcessName -eq $appName }).Count -eq 0) {
            throw "The $appName theme manager is still running. Close it and run this installer again, or pass -Force to close it regardless."
        }

        throw "$appName is still running, and may be asking about unsaved changes. Finish closing it and run this installer again, or pass -Force to close it regardless."
    }

    $remaining | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

function Resolve-InstallDirectory {
    param([string] $Candidate)

    if (-not $Candidate) {
        $Candidate = Join-Path $env:LOCALAPPDATA "Programs\$appName"
    }

    $full = [System.IO.Path]::GetFullPath($Candidate)

    if (-not (Test-Path -LiteralPath $full)) {
        return $full
    }

    # About to delete this directory, so be sure it is ours. An empty folder is fine, and
    # so is one holding a previous install. Anything else is a typo in -InstallDir, and
    # deleting it would be an unpleasant way to find that out.
    $hasExe = Test-Path -LiteralPath (Join-Path $full $exeName) -PathType Leaf
    $hasManifest = Test-Path -LiteralPath (Join-Path $full "$uninstallFolder\$manifestName") -PathType Leaf
    $isEmpty = -not (Get-ChildItem -LiteralPath $full -Force -ErrorAction SilentlyContinue | Select-Object -First 1)

    if ($hasExe -or $hasManifest -or $isEmpty) {
        return $full
    }

    if ($Force) {
        Write-Warning "'$full' does not look like a $appName install; -Force was given, so its contents will be replaced."
        return $full
    }

    throw "'$full' already exists and does not look like a $appName install. Choose another -InstallDir, or pass -Force to replace its contents."
}

function Copy-Payload {
    param(
        [string] $Source,
        [string] $Destination
    )

    if (Test-Path -LiteralPath $Destination) {
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null

    # robocopy rather than Copy-Item: the payload is several thousand files and robocopy
    # moves them several times faster with multiple threads. It ships in System32 on every
    # supported Windows, so this is not a new dependency.
    $roboArgs = @($Source, $Destination, '/E', '/MT:8', '/R:2', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    $output = & robocopy.exe @roboArgs 2>&1

    # robocopy speaks in a bit field: 0-7 are success, 8 and above are real failures.
    # $LASTEXITCODE is left non-zero on a perfectly good copy, which trips up anything
    # downstream that checks it, so normalize it here.
    $roboExit = $LASTEXITCODE
    $global:LASTEXITCODE = 0

    if ($roboExit -ge 8) {
        throw "Copying the app failed (robocopy exit code $roboExit).`n$($output -join [Environment]::NewLine)"
    }
}

function Unblock-Payload {
    param([string] $Directory)

    # Explorer stamps a Zone.Identifier stream on every file extracted from a downloaded
    # zip, and Copy-Item and robocopy both carry that stream to the destination. Left in
    # place on an unsigned executable it produces the SmartScreen panel on every launch,
    # and on the scripts it defeats the execution policy bypass.
    #
    # Removing it is the whole reason the download is vetted once instead of forever. It
    # is not a security bypass the user did not ask for: they chose to run this installer.
    Get-ChildItem -LiteralPath $Directory -Recurse -File -Force -ErrorAction SilentlyContinue |
        Unblock-File -ErrorAction SilentlyContinue
}

function New-Shortcut {
    param(
        [string] $Path,
        [string] $Target,
        [string] $Description
    )

    $shell = New-Object -ComObject WScript.Shell

    try {
        $shortcut = $shell.CreateShortcut($Path)
        $shortcut.TargetPath = $Target
        $shortcut.WorkingDirectory = Split-Path -Parent $Target
        $shortcut.Description = $Description
        $shortcut.IconLocation = "$Target,0"
        $shortcut.Save()
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null
    }
}

function Register-Associations {
    param([string] $Exe)

    $script = Join-Path $PSScriptRoot 'Register-FileAssociation.ps1'

    if (-not (Test-Path -LiteralPath $script -PathType Leaf)) {
        throw "Register-FileAssociation.ps1 is missing from '$PSScriptRoot'."
    }

    & $script -ExePath $Exe -Quiet

    # That script signals failure by exit code, which a script invoked with & does not
    # surface to its caller. Verifying the key it was supposed to write is both a better
    # check and a check of the thing actually wanted, rather than of the process that
    # was meant to produce it.
    $commandKey = 'HKCU:\Software\Classes\PaulTechGuy.Marqora.Markdown\shell\open\command'

    if (-not (Test-Path -LiteralPath $commandKey)) {
        throw 'Registering the file associations did not write the expected registry key.'
    }

    $command = (Get-ItemProperty -LiteralPath $commandKey).'(default)'

    if ($command -notlike "*$Exe*") {
        throw "The registered open command points somewhere unexpected: $command"
    }
}

function Write-ArpEntry {
    param(
        [string] $Directory,
        [string] $Version,
        [string] $Exe
    )

    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $uninstallScript = Join-Path $Directory "$uninstallFolder\Uninstall.ps1"
    $uninstallString = '"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}"' -f $psExe, $uninstallScript

    $sizeKb = [int](((Get-ChildItem -LiteralPath $Directory -Recurse -File -Force |
        Measure-Object -Property Length -Sum).Sum) / 1KB)

    if (-not (Test-Path -LiteralPath $arpKey)) {
        New-Item -Path $arpKey -Force | Out-Null
    }

    $strings = [ordered] @{
        DisplayName     = $appName
        DisplayVersion  = $Version
        DisplayIcon     = "$Exe,0"
        Publisher       = $publisher
        InstallLocation = $Directory
        InstallDate     = (Get-Date).ToString('yyyyMMdd')

        # QuietUninstallString is what Windows prefers when it can; without it, some paths
        # fall back to UninstallString and the user gets a console they did not ask for.
        UninstallString      = $uninstallString
        QuietUninstallString = "$uninstallString -Quiet"
    }

    foreach ($name in $strings.Keys) {
        New-ItemProperty -LiteralPath $arpKey -Name $name -Value $strings[$name] -PropertyType String -Force | Out-Null
    }

    # EstimatedSize is in KB and drives the size column in Settings > Apps. NoModify and
    # NoRepair remove the two buttons this installer does not implement, rather than
    # leaving them there to fail.
    $dwords = [ordered] @{
        EstimatedSize = $sizeKb
        NoModify      = 1
        NoRepair      = 1
    }

    foreach ($name in $dwords.Keys) {
        New-ItemProperty -LiteralPath $arpKey -Name $name -Value $dwords[$name] -PropertyType DWord -Force | Out-Null
    }
}

function Get-PreviousPathEntry {
    param([string] $Directory)

    # Read before the copy, which replaces the folder the old manifest is in. Only an entry the
    # previous install added counts, and only while PATH still has it: one the user has since
    # taken out by hand stays out.
    $path = Join-Path $Directory "$uninstallFolder\$manifestName"

    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        return $null
    }

    try {
        $previous = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json

        if ($previous.PSObject.Properties.Match('pathEntry').Count -gt 0 -and $previous.pathEntry -and (Test-UserPathEntry -Directory $previous.pathEntry)) {
            return [string] $previous.pathEntry
        }
    }
    catch {
        # An unreadable manifest is an install that never recorded a PATH entry.
    }

    return $null
}

function New-CliLaunchers {
    param([string] $Directory)

    # PATH gets this folder rather than the install folder, which once went on it whole. Windows
    # searches PATH, last, whenever any program loads a DLL by a bare name it does not ship, so
    # the install folder on PATH offered Marqora's few hundred DLLs to every program on the
    # machine. One took DWriteCore.dll (CorelDRAW, seen 2026-12-01), which then could not be
    # replaced, and the next install failed at "Copying files" for as long as it was open; a
    # program can also misbehave on a version of a DLL it never expected. A copy or a hard link of
    # marqora-cli.exe cannot stand in here: the app host looks for its runtime beside wherever it
    # was started from. So the folder holds launchers that start the real one.
    #
    # Two, because no one file is found by name in every shell. cmd and PowerShell find
    # marqora-cli.cmd through PATHEXT and never look at a file without an extension; Git Bash and
    # WSL find marqora-cli, a shell script, and never run a .cmd by its bare name. The script is
    # written with LF endings, which bash needs; WSL sees files on a Windows drive as executable.
    #
    # The .cmd costs one thing: Ctrl+C asks "Terminate batch job (Y/N)?" after marqora-cli has
    # stopped. Its exit code, standard input and output pass through unchanged.
    $bin = Join-Path $Directory $binFolder
    New-Item -ItemType Directory -Path $bin -Force | Out-Null

    $cmd = "@`"%~dp0..\$cliExeName`" %*`r`n"
    $sh = "#!/bin/sh`nexec `"`$(dirname `"`$0`")/../$cliExeName`" `"`$@`"`n"

    $ascii = New-Object System.Text.ASCIIEncoding
    [System.IO.File]::WriteAllText((Join-Path $bin 'marqora-cli.cmd'), $cmd, $ascii)
    [System.IO.File]::WriteAllText((Join-Path $bin 'marqora-cli'), $sh, $ascii)

    return $bin
}

function Test-WantsPath {
    if ($AddToPath) {
        return $true
    }

    # Off unless chosen (CLI-PKG-02): nobody to ask means no.
    if ($Quiet -or -not [Environment]::UserInteractive) {
        return $false
    }

    Write-Plain "$appName comes with marqora-cli, its document commands for a terminal."
    $answer = Read-Host 'Add it to your PATH, so any terminal can run marqora-cli? [y/N]'
    Write-Plain

    return $answer -match '^\s*(y|yes)\s*$'
}

function Write-Manifest {
    param(
        [string] $Directory,
        [string] $Version,
        [string[]] $Shortcuts,
        [bool] $Associations,
        [string] $PathEntry
    )

    # The uninstaller removes what this install actually created, not what a default
    # install would have created. Without the manifest, an install run with
    # -NoDesktopShortcut and uninstalled later would have the uninstaller hunting for a
    # desktop shortcut that was never there - and, worse, an install into a non-default
    # -InstallDir would leave the uninstaller looking in the wrong place entirely.
    $manifest = [ordered] @{
        schema            = 1
        product           = $appName
        version           = $Version
        installedUtc      = (Get-Date).ToUniversalTime().ToString('o')
        installDir        = $Directory
        shortcuts         = @($Shortcuts)
        fileAssociations  = $Associations

        # The folder this install added to the user's PATH, or null when it added none - the
        # marker the uninstaller goes by, so it never takes out an entry the user made.
        pathEntry         = $(if ($PathEntry) { $PathEntry } else { $null })
        arpKey            = $arpKey
        dataDirectory     = $dataDirectory
    }

    $path = Join-Path $Directory "$uninstallFolder\$manifestName"
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $path -Encoding UTF8
}

try {
    $payload = Get-PayloadRoot
    $sourceExe = Join-Path $payload $exeName
    $version = Get-PayloadVersion -Exe $sourceExe

    Write-Plain
    Write-Plain "$appName $version"
    Write-Plain

    # Ahead of everything that changes anything, because Copy-Payload deletes the old install
    # first: an ARM64 build that cannot run here must not cost someone the Marqora that can. It
    # exists to catch that one mistake, so any answer it does not recognize carries on. An x64
    # build runs on an ARM PC under emulation, so that one installs and says so at the end.
    $payloadArchitecture = Get-PayloadArchitecture -Exe $sourceExe
    $machineArchitecture = Get-MachineArchitecture

    if ($payloadArchitecture -eq 'arm64' -and $machineArchitecture -eq 'x64') {
        throw "This is the version of $appName for ARM PCs, and this PC is x64. Download the win-x64 zip from $releasesPage. Nothing has been changed."
    }

    $showArmNote = $payloadArchitecture -eq 'x64' -and $machineArchitecture -eq 'arm64'

    if (-not (Test-WebView2Runtime)) {
        Write-Warning @"
The WebView2 runtime was not found. $appName renders previews with it and will not work
without it. Install it from $webView2Download and then run this installer again, or
continue now and install it afterwards.
"@
    }

    $target = Resolve-InstallDirectory -Candidate $InstallDir
    $installedExe = Join-Path $target $exeName
    $upgrading = Test-Path -LiteralPath $installedExe -PathType Leaf

    # Asked once, before anything changes, so the question is not lost among the steps.
    $hasCli = Test-Path -LiteralPath (Join-Path $payload $cliExeName) -PathType Leaf
    $previousEntry = Get-PreviousPathEntry -Directory $target
    $wantsPath = $hasCli -and ($previousEntry -or (Test-WantsPath))
    $pathEntry = $null

    Write-Step $(if ($upgrading) { "[1/5] Replacing the previous install" } else { "[1/5] Preparing" })
    Write-Detail $target
    Stop-RunningMarqora

    Write-Step '[2/5] Copying files'
    Copy-Payload -Source $payload -Destination $target
    $fileCount = @(Get-ChildItem -LiteralPath $target -Recurse -File -Force).Count
    Write-Detail "$fileCount files"

    # Whether or not PATH gets it, so someone who adds it by hand later finds it there.
    $binDir = if ($hasCli) { New-CliLaunchers -Directory $target } else { $null }

    Write-Step '[3/5] Removing the download marker'
    Unblock-Payload -Directory $target
    Write-Detail 'the app will start without a SmartScreen prompt'

    # The uninstaller ships inside the install so Settings > Apps has something durable to
    # point at, long after the extracted release folder has been deleted.
    $uninstallDir = Join-Path $target $uninstallFolder
    New-Item -ItemType Directory -Path $uninstallDir -Force | Out-Null

    foreach ($file in @('Uninstall.ps1', 'Register-FileAssociation.ps1', 'UserPath.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $uninstallDir -Force
    }

    Write-Step '[4/5] Creating shortcuts and associations'
    $shortcuts = New-Object System.Collections.Generic.List[string]

    if (-not $NoStartMenuShortcut) {
        $startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) "$appName.lnk"
        New-Shortcut -Path $startMenu -Target $installedExe -Description 'Markdown viewer and editor'
        $shortcuts.Add($startMenu)
        Write-Detail 'Start menu'
    }

    if (-not $NoDesktopShortcut) {
        $desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) "$appName.lnk"
        New-Shortcut -Path $desktop -Target $installedExe -Description 'Markdown viewer and editor'
        $shortcuts.Add($desktop)
        Write-Detail 'Desktop'
    }

    $associationsRegistered = $false

    if (-not $NoFileAssociations) {
        Register-Associations -Exe $installedExe
        $associationsRegistered = $true
        Write-Detail 'markdown file types'
    }

    if ($wantsPath) {
        if ($previousEntry -and (Test-SamePathEntry -Entry $previousEntry -Directory $binDir)) {
            $pathEntry = $previousEntry
        }
        else {
            # False when PATH already had the folder: that entry is the user's, so it is not
            # recorded and the uninstaller leaves it alone.
            if (Add-UserPathEntry -Directory $binDir) {
                $pathEntry = $binDir
            }

            # An older install recorded the install folder itself. Out, now that bin stands in for
            # it: left in, it goes on offering the DLLs to every program. Only a recorded entry is
            # taken; the install folder put on PATH by hand is the user's.
            if ($previousEntry) {
                [void] (Remove-UserPathEntry -Directory $previousEntry)
            }
        }
    }

    if ($wantsPath) {
        Write-Detail 'marqora-cli on PATH'
    }

    Write-Step '[5/5] Registering with Windows'
    Write-ArpEntry -Directory $target -Version $version -Exe $installedExe
    Write-Manifest -Directory $target -Version $version -Shortcuts $shortcuts.ToArray() -Associations $associationsRegistered -PathEntry $pathEntry
    Write-Detail 'Settings > Apps > Marqora'

    Write-Plain
    Write-Plain "Installed to $target"
    Write-Plain

    # Here rather than before the install, where it would scroll away.
    if ($showArmNote) {
        Write-Plain "This PC has an ARM processor. A version of $appName built for ARM PCs is available:"
        Write-Plain "the win-arm64 zip at $releasesPage"
        Write-Plain
    }

    if ($associationsRegistered) {
        Write-Plain 'Windows does not let an app make itself the default for a file type, so to open'
        Write-Plain 'markdown files with Marqora by double-click, do this once:'
        Write-Plain '  right-click any .md file > Open with > Choose another app > Marqora > Always'
        Write-Plain
    }

    if ($wantsPath) {
        Write-Plain 'marqora-cli is on your PATH. Open a new terminal and run: marqora-cli --help'
        Write-Plain
    }

    Write-Plain "To remove Marqora later: Settings > Apps > Installed apps > Marqora > Uninstall,"
    Write-Plain "or run Uninstall.cmd from this folder."
    Write-Plain

    exit 0
}
catch {
    # See the note in Uninstall.ps1: a plain sentence in red, not an error record, because
    # the reader is someone installing an app rather than debugging a script.
    Write-Host ''
    Write-Host $_.Exception.Message -ForegroundColor Red
    Write-Host ''
    exit 1
}
