# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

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
