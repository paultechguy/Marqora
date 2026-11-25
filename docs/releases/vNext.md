# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Fixes

**The preview's right-click menu says what it exports.** Right-clicking a diagram offered Export to
PDF, HTML and Word, and Print, which read as being about that diagram. They have always meant the
whole document, and now say so: Export Document to PDF, and Print Document.
