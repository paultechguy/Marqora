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

## Comment types in reviews

A review comment now says how much it matters. Each one is **Info** unless you choose otherwise,
or **Suggestion**, **Needs reply**, **Important** or **Critical**. Choose from the small chip on
the comment's card, or press **Ctrl+1** to **Ctrl+5** while writing, without leaving the box. A
saved comment's type changes from the same chip in two clicks. Picking a type moves the keyboard
on to Save, since the type is usually the last thing you choose.

The type shows wherever the comment does. Each card carries a stripe in its type's color down its
left edge, its number in the preview takes the type's color, the sidebar's heading counts the
ones that need attention ("12 comments · 2 Critical · 3 Important"), and Copy as Markdown writes
it in front of the note, as `[Critical]`.

The shared page goes further, and still runs no script. When a review holds more than one type,
a row of checkboxes at the top shows or hides each type, so an author can read the Critical
comments first and the rest after. A closed **All comments, by type** list sits under it, and
clicking any line of it takes you to that comment, whose passage flashes so the eye finds it. The
list also gives in full any comment whose passage could not be placed in the margin. A page
printed with some types hidden says which ones were left out.

A page shared with this release and resumed in an earlier one opens with every comment as Info.

## A tidier comments pane

The cards in the comments pane take less room and are easier to work through.

- **Cancel and Delete moved to the card's corner**, as an X on a card being written and a bin on
  a saved one. That leaves the bottom row to the type and one button, Save or Edit, and no card
  grows taller for having a type. Escape still cancels.
- **Long comments are cut to six lines** on their card, ending in "…", with **Show more** under
  them and **Show less** to close them again. Escape with the pointer on an open comment closes
  it too, and a comment always comes back short after you edit it. The box you write in still
  holds the whole comment.
- **The card you are writing stands out**, tinted in your Windows accent color and marked
  "Editing", so it is never mistaken for one you are only reading or pointing at.
- **The counts under Comments show in full on hover** when the pane is too narrow for the whole
  line.

## Fixes

**The arrow keys no longer leave a comment you are writing.** Up on the first line of a
comment's box, or an arrow key on its buttons, used to move the keyboard to the next card,
leaving the comment half-written and unsaved with nothing to say so. Now the keyboard stays on
the card until you save, cancel, press Tab or click elsewhere.

**The comments pane's scroll bar no longer covers the cards.** With enough comments to scroll,
the scroll bar sat over the right edge of the cards and hid the outline a card shows when the
pointer is on it. It now runs beside them.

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
