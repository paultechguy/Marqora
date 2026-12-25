# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Make your own color themes

Marqora now comes with a **theme manager**, a small program for making color themes of your own.
Start from any theme you like, change its colors, and watch a sample page follow as you drag:
headings, links, callouts, tables, code and diagrams, in light and in dark. Choose **Install**, and
your theme is in Marqora's gallery, with no restart. Open it with **View > Color Theme > Manage
Themes...**, or **Manage Themes...** at the foot of the gallery.

- **You can't make a theme that is hard to read.** Every text color is checked against what it sits
  on, in light and in dark, and a theme installs only when all of them pass. When one doesn't, the
  manager says what is wrong and which way to go, and can suggest the nearest color that works, for
  one color or for all of them at once.
- **Edit an installed theme and open documents recolor by themselves**, diagrams included, without
  losing your place. Until you install the changes, they stay in a draft, and Marqora goes on using
  the theme as it was.
- **A theme is one small file.** Export it to share it, and import one somebody sends you. It gets the
  same checks as your own.
- The themes that come with Marqora can't be changed or deleted, so there is always one to go back to
  or start from.
- Your themes work everywhere the built-in ones do: print, PDF, HTML, Word, Folios, and
  `marqora-cli` with `--theme`.

## An easier theme gallery

The gallery on the menu bar now shows its themes in rows, all of the built-in ones at once, instead of
one row that scrolled sideways. Your own themes come first, each marked with a person, there and on
**View > Color Theme** and in Preferences. With more than a dozen themes, a filter box finds one by
name or description.

## Find All searches a folder

Find All can now look through every markdown file in the folder panel's folder, subfolders
included, whether or not the files are open. Pick **Folder** in the window's scope menu, or
right-click any folder in the panel and choose **Find in Folder...** to search just that one. It
works with no document open at all.

- A file that is open in a tab is searched as the tab has it, unsaved changes included.
- Clicking a match, or pressing `Enter` on it, opens its file at that line and leaves you in the
  list. `Enter` again, or a double-click, goes to the text. Walking the list with
  the arrow keys or `F3` never opens anything.
- Files named in `.gitignore` are searched, as the panel shows them. Folders the panel hides, such
  as `node_modules`, are not.
- Files that OneDrive keeps online only are left alone rather than downloaded. The status line
  says how many were skipped, and says so too if a file could not be read.
- Opening another folder keeps the results on screen, with a notice saying which folder they are
  from.

Replace All still works on open tabs only.

## Fixes

**Double-clicking a Find All result puts the keyboard in the text again.** After a tab had been
closed, going to a result could bring the main window forward with nothing in it listening to the
keyboard, until you did it a second time.

**Holding `Enter` on a Find All result no longer types into the document.** The keyboard now moves to
the text when you let go of the key, so it can't replace the match with blank lines.

**The preview's line indicator stands clear of list items.** The bar that marks the caret's line
was drawn close against an item's bullet or number, and on the checkbox in a task list with blank
lines between its items. It now keeps the same distance from a list, at any depth, as it does from
a paragraph.
