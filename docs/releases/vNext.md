# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Fixes

**A linked picture no longer has a line under it.** A picture wrapped in a link, such as a
screenshot that opens full size when clicked, showed a thin rule the width of the picture just
below it, in the preview and in a print, a PDF or an HTML export. The rule is gone; a link that has words
in it beside the picture is still underlined.

**A document whose folder was moved now shows that it is missing.** Moving or renaming the
folder an open document is in left its tab looking as if nothing had happened, and its
right-click menu still offered Open in File Explorer and Use This Document's Folder, which then
did nothing. Marqora now checks its open files when you come back to the window and when you
open a tab's menu. A file that has gone gets the same `!` marker and the same notice as a
deleted one, its text counts as unsaved so Ctrl+S can write it back, and the two folder items
are grayed. A file on a drive or share that is only out of reach is left alone, and a folder
moved back takes the marker down again.
