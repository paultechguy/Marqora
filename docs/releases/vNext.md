# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## See what has changed since your last Git commit

When a folder is in a Git repository, the folder panel now marks the files that differ from the last
commit: **M** for modified, **U** for new and **C** for a merge conflict. A ring on a closed folder
means there are changes inside. The status bar says the same of the document you are in. Commit in a
terminal and the marks clear by themselves.

It uses the Git already on your PC (2.38 or later), only reads, and stays offline. Without Git, or
outside a repository, nothing changes. To turn it off, clear **Show Git status** in
**Preferences > Files**.

## An authoring guide for AI agents

If you have an AI agent write your Markdown, give it the new
[AI Agent Authoring Guide](../AI-Agent-Authoring-Guide.md). It tells the agent what Marqora
renders and what it doesn't, how to use callouts, color, diagrams and math so they come through
every export, how to set up front matter for a title page, and how to check its own work with
`marqora-cli` before it hands the document back. It also explains the comments in a shared review,
so you can send a reviewed document back to the agent to work through. A short prompt at the end
can be pasted into your agent's instructions, so you don't have to explain any of this each time.

The guide installs with Marqora, so the copy on your PC always matches your version. **Help > AI
Agent Authoring Guide** opens it, read-only. It is also in the `docs` folder of the repository, and
the README and the website link to it.

## Start Screen on the File menu

**File > Start Screen** brings back the start screen at any time, with your open tabs left as they
are. Each recent file on it now has a folder button that opens File Explorer, in place of the
clickable path.

## A padlock on read-only tabs

A document marked read-only now shows a padlock on its tab, the same one the folder panel shows, so
you can tell before you try to type.

## Jump to any document in a Folio

A Folio with two or more documents now has a small, see-through button at the lower right of the
page that stays put as you scroll. Click it for the list of documents, and click one to go to it.
The list stays open until you click elsewhere or press Escape, so you can look through several in
a row. It needs a current browser; in an older one the contents list at the top is still there.

## The Folio window remembers your order and your selection

The order you put a Folio's documents in is there the next time you share, even after a restart.
**Order** opens on what you last chose, and if you dragged the documents into your own order, that
comes back too. Documents you have opened since go at the end. You can switch to the order of the
tabs or the names and back to **Custom - dragged** without losing it, and **Reset order** returns to
the order of the tabs and forgets the one you dragged.

The documents you untick are remembered too, so a large set does not have to be picked through
again. Documents you have opened since start ticked, and **Select all** brings everything back.

Changes are kept when you share. If you cancel, there or when asked for a file name, what was
remembered stays as it was.

## Fixes

**The documents that ship with Marqora always open read-only.** The command line manual did when you
opened it from the Help menu, but the recipes it links to could be edited, and the next install
would have replaced your changes without a word.

**Saving no longer adds invisible bytes to the start of a file.** Marqora put a UTF-8 byte order mark
on every existing file it saved, so Git and other tools showed the first line as changed even after
the edit was undone. A file without the mark now stays without it, and a file that has one keeps it.

**A long status bar message no longer runs under the counts on the right.** In a narrow window it
now ends in dots instead.

**The find bar's X can be clicked again.** In a side-by-side view, the tooltip on the button
that closes the source pane's find bar opened on top of the button, flickered, and got in the
way of the click. It now stays clear of the button.

**Controls that need a document are grayed when none is showing.** The view buttons, zoom, Paste
and a few others no longer look available on the start screen.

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
