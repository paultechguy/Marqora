# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Name the document on its title page and header

Export to Word, Export to PDF and Print now have a **Document name** box. Whatever it says is
what the title page, the running header and the file's Title property carry, so a printout no
longer has to be headed "notes.md". It starts with the front matter's `title:` when there is
one, and otherwise the file name without its extension. Change it for one export and the next
starts fresh. Export stays grayed out while the box is empty, longer than 80 characters, or
holding something that would not print, such as a tab, a hidden character or an emoji.

## Bookmarks

Mark the lines you keep coming back to, and jump between them. **Ctrl+F2** bookmarks the line
the cursor is on, as does a click in the margin to the left of the line numbers or the bookmark
button on the toolbar. A bookmark shows as a teal ribbon in the margin and a tick in the scroll
bar, and the preview has ticks of its own beside its scroll bar. It stays with its line as you
edit above it.

- **F2** and **Shift+F2** go to the next and previous bookmark in the document, wrapping at the
  ends. **Alt+F2** and **Shift+Alt+F2** go on into your other files, opening one that is closed.
- **Alt+7** opens the Bookmarks window: every bookmark in every file, grouped by file, with a
  filter box. Click a row to see the line; press Enter or double-click to go there and start
  typing. Each row has its own delete button, and the footer clears one file, the files that are
  no longer there, or everything.
- **Clearing is undoable.** Clear Bookmarks in Document (Ctrl+Shift+F2) and Clear All Bookmarks
  offer Undo in the status bar and in Edit > Bookmarks, until your next bookmark change.
- **They follow your files.** Renaming or moving a file in the folder panel, or saving it under
  a new name with Save As, takes its bookmarks along. Deleting it there removes them.

Bookmarks are kept by Marqora, in a file of its own, and never written into your documents:
they do not appear in a print, a PDF, a Word file or anything else you export. To start fresh
each session instead, turn off **Keep bookmarks between sessions** in Preferences > Files.

## Fixes

**Emoji stay out of the contents page.** A PDF or printout's table of contents now lists a
heading without its emoji, so "🚀 Launch plan" is listed as "Launch plan". The heading itself
keeps it.

**Callouts and quotes in Word no longer have a white stripe beside the bar.** In an exported Word
file, a callout's colored bar and its tinted panel now meet, as they do in the preview and the
PDF. Before, a narrow white strip showed between them. Quotes had the same strip in every color
theme that tints them, which is all but Default.

**Scrolling the source to the end brings the preview to the end.** In split view, scrolling the
source to the bottom of a document could leave the preview's last lines out of sight, and you
had to scroll the preview by itself to reach them. Now both scroll bars reach the bottom
together, whichever pane you scroll.

**A background colors a whole paragraph without gaps.** Coloring or painting several lines of
one paragraph used to wrap each line on its own, which left the space at every line break
uncolored, so a background showed white gaps through the paragraph. Now the lines of a
paragraph, a quote or a list item share one colored span, and the background runs on unbroken.
A paragraph colored the old way joins up the next time you recolor it.
