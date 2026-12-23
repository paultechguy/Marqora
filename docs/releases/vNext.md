# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## A Folio's document list stays open while you read

The list that opens from the button at the lower right of a Folio no longer closes when you click in
the page, so you can select and copy text and still have it there to go to the next document. Close
it with the new **X** in its corner, or with the button that opened it; Escape no longer does. It
now shows about ten documents and scrolls for the rest, and a little of the page shows through it.

## Select in Source from the preview

Select something in the preview, right-click and choose **Select in Source**: the same words are
selected in the source pane, ready to edit, and the pane opens beside the preview if it was hidden.
Bold, links and other markup are left out of the selection, so typing over a bold word keeps it
bold. With nothing selected the item reads **Go to Source** and puts the caret at the paragraph,
picture, table row or diagram you clicked. When the exact words cannot be matched - an equation, an
emoji written as a shortcode - the whole block is selected instead, and the status bar says so.

## Fixes

**Ctrl+A selects only the pane you are in.** Pressed in the preview, it also selected the source pane,
line numbers included, and that stayed on screen after switching to Split view or opening another
tab.

**Dragging a picture out of the preview no longer offers to open it.** The "Release to open" panel
came up over the window as if a file were being dropped on Marqora. Dragging a file in from Explorer
still shows it.

**Text selected in the preview stays selected in Split view.** Switching from Preview view to Split
view used to drop the selection. The keyboard now stays in the preview while something is selected
there; with nothing selected it goes to the source, as before.
