# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Split editing for source

The source pane can now show your document twice, one half above the other, each scrolling on its own: the outline of a long section in the top half while you write its end in the bottom, or a table you are filling in beside the notes it comes from. Drag the small grip at the top right of the source pane down to open the split, and let go where you want the bar; double-click the grip for two equal halves. View > Split Source and Ctrl+\ open and close it, and Ctrl+Shift+\ evens it out.

Both halves are the same document, so typing in one shows in the other at once, and undo takes back what either half did. The half you are working in has a light teal strip down its left edge and the current-line band, and the status bar names it beside the line and column. Everything you do acts on that half: the menus, the toolbar, Find, the right-click menu, bookmarks, and the outline, which follows its caret. In Split view the preview follows it too. A jump from the outline, a Find All result or a bookmark lands in the half you last worked in.

Drag the bar to resize; a half can go down to a single line. Drag it past that to either edge, or double-click it, to close the split - Shift+double-click it instead for two equal halves; dragging to an edge keeps the half you can still see, and double-clicking keeps the one you were working in. The split belongs to each tab and lasts while Marqora is open. The preview never splits.

F6 moves the keyboard to the next pane on screen - top half, bottom half, preview - and Shift+F6 goes back, so the preview can now be scrolled from the keyboard too.

## Go to Reference

Press F12, or right-click and choose Go to Reference, to go to what the caret is on: a footnote's definition, a reference link's target, the heading or anchor a `#link` names, or what an abbreviation stands for. Press F12 again and you are back exactly where you were, so reading a footnote and carrying on writing is two keypresses. From a definition or a heading, F12 goes to the first place that uses it, and back the same way.

To walk through every place that uses something, press Shift+F12, or choose Go to Next Use: from a definition or a heading it goes to the first use, from a use to the next one, wrapping around at the end. The status bar counts them: "Use 2 of 5".

Where it goes depends on the source pane. In one pane, the caret moves there, the way Find moves it to the next match, and the pane stays as it is. With the source split, the answer appears in the other half, and the half you are writing in, caret and all, stays exactly where it was - so you can read a definition while you keep typing. If you'd rather it moved the caret in the half you are in, turn off "When the source is split, show Go to Reference in the other half" under Preferences > Editor. Go to Reference works on the source, so in Preview view it is unavailable. A link to the same document by its own file name counts as well. When there is nothing to go to, the status bar says why: no definition, nothing links here, or nothing to go to at all.

## A table of contents and a name for exported HTML

File > Export > HTML now asks two things before it saves. **Document name** is the page's title, the one a browser shows on its tab and in a bookmark. It starts from the front matter's title, or the file name without its extension, where it used to be the file name as it was, `.md` and all. **Table of contents** adds a Contents list after the document's title and any opening words, just before its first section, each line a link to its heading, listing the same headings, with their section numbers, as the contents in a Word or PDF export. It is off unless you tick it, and Marqora remembers the answer for next time; Preferences > Export & Print shows it too, under HTML. It is a separate setting from the Word and PDF one, so ticking it for a web page does not change your next Word export.

marqora-cli's `export html` follows the same setting from Preferences, and titles the page from the front matter's title when there is one, as `export pdf` already did.

## Copy a code block from the preview

Every code block in the preview carries a faint copy icon in its top right corner, which brightens when you point at it. Clicking it puts the block's code on the clipboard exactly as written, without the syntax coloring. The icon belongs to Marqora's preview pane alone: it never appears in a print, a PDF, an exported HTML file, a Folio or a rich-text copy, so a code block in an exported page is copied the usual way, by selecting it.

## New tabs open side by side

Every tab you open now comes up in Side by Side view: a new document from the + button, File > New or Ctrl+N, a file from File > Open, the recent list or the folder panel, a link you follow, a Find All result, the clipboard, or a tab you reopen. A new document puts the keyboard in the source, so you can start writing and watch it render. Switching to a tab that is already open leaves the view alone, and so do the tabs Marqora brings back when it starts. The view you chose is still the one Marqora starts in next time.

## Fixes

**A link to a block with its own id is no longer called dead.** Giving a block an id with the `{#name}` syntax - `::: {#name}`, or after a code fence, a table or a paragraph - made it a link target in the preview, but the link checker underlined every `#name` link to it as leading nowhere. It now knows those ids too.

**Equals signs inside words are no longer a highlight.** A line such as `processing==0 && inFlightSubmits==0` came out with everything between the two comparisons highlighted in yellow. A `==highlight==` now has to open and close at the edge of a word, the same rule that keeps `snake_case_name` from turning italic, so comparisons and other in-word equals signs show as typed. The same change reaches Word and PDF exports and the Folio. A highlight written around whole words, punctuation included, is unchanged.

**A folder dropped on the folder panel opens there.** Dragging a folder from File Explorer onto the docked folder panel showed the no-drop sign. The panel now takes the drop, and the folder becomes its root just as Open Folder makes one. Files dropped there open in tabs, as they do anywhere else in the window.
