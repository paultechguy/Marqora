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
