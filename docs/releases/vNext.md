# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Fixes

**Putting marqora-cli on your PATH no longer affects other programs.** The installer used to add
the whole Marqora folder to your PATH, and Windows then offered Marqora's own libraries to every
other program on the PC. A program that picked one up kept it locked, so an update could fail
with "Access to the path 'DWriteCore.dll' is denied" until that program was closed. PATH now gets
a `bin` folder holding only two small launchers for marqora-cli, which run it in cmd, PowerShell,
Git Bash and WSL; in WSL it now works as `marqora-cli` without the link the recipes used to ask
for. Installing this version moves the old entry over by itself. In cmd and PowerShell, `Ctrl+C`
now also asks "Terminate batch job (Y/N)?" after marqora-cli stops.

**A list item after a sub-list no longer stands apart.** In the preview, print, PDF and HTML
export, the item that followed a nested list had a paragraph-sized gap above it, as if a blank
line had been written there. It now sits at the same spacing as the rest of the list.
