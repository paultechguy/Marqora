# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Copy a code block from the preview

Every code block in the preview carries a faint copy icon in its top right corner, which brightens when you point at it. Clicking it puts the block's code on the clipboard exactly as written, without the syntax coloring. The icon belongs to Marqora's preview pane alone: it never appears in a print, a PDF, an exported HTML file, a Folio or a rich-text copy, so a code block in an exported page is copied the usual way, by selecting it.

## New tabs open side by side

Every tab you open now comes up in Side by Side view: a new document from the + button, File > New or Ctrl+N, a file from File > Open, the recent list or the folder panel, a link you follow, a Find All result, the clipboard, or a tab you reopen. A new document puts the keyboard in the source, so you can start writing and watch it render. Switching to a tab that is already open leaves the view alone, and so do the tabs Marqora brings back when it starts. The view you chose is still the one Marqora starts in next time.

## Fixes

**Equals signs inside words are no longer a highlight.** A line such as `processing==0 && inFlightSubmits==0` came out with everything between the two comparisons highlighted in yellow. A `==highlight==` now has to open and close at the edge of a word, the same rule that keeps `snake_case_name` from turning italic, so comparisons and other in-word equals signs show as typed. The same change reaches Word and PDF exports and the Folio. A highlight written around whole words, punctuation included, is unchanged.

**A folder dropped on the folder panel opens there.** Dragging a folder from File Explorer onto the docked folder panel showed the no-drop sign. The panel now takes the drop, and the folder becomes its root just as Open Folder makes one. Files dropped there open in tabs, as they do anywhere else in the window.
