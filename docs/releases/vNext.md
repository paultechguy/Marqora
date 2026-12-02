# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Collapse sections in the outline

A heading with others under it now has a chevron in the outline. Click it, or press `Left` and
`Right`, to collapse or expand that section; right-click for Collapse All and Expand All. Filtering
still finds headings inside collapsed sections. What is collapsed lasts while the document is open
and follows its headings as you edit. Nothing is saved to the file.

## See where a link goes before you click it

Hold the pointer over a link in the preview and its address appears in the bottom corner of the
preview, as it does in a web browser. A link to another file or to a heading shows the address the
way it is written in the document, such as `guide/setup.md#install`, so you can tell where it leads
without leaving the page. The address is drawn in your color theme's link color, so it is easy to
spot, and it moves to the other corner if the pointer comes near it, so it never covers the link
you are reading. It is never printed or exported.

## Fixes

**The preview's right-click menu says what it exports.** Right-clicking a diagram offered Export to
PDF, HTML and Word, and Print, which read as being about that diagram. They have always meant the
whole document, and now say so: Export Document to PDF, and Print Document.

**An edit cannot land in another tab.** Switching tabs while a formatting command, Renumber List or a
correction was still on its way could let it change the document you had switched to. It is now
dropped.

**Number Sections leaves comments alone.** A heading inside an HTML comment was counted, and could be
numbered, which put the real headings after it out of step.

**Renumber List is grayed when there is no numbered list to renumber.** Format > Renumber List was
always lit, and away from a numbered list it only said on the status line that it had done nothing.
It now grays unless the caret or the selection is in a numbered list, including a paragraph under
one of its items. The right-click item follows the same rule, and Ctrl+Shift+9 still explains
itself.

**Settings and dictionary changes are no longer lost now and then.** If something else had the
settings file or the user dictionary open the moment Marqora saved it, such as a virus scanner or
the search indexer reading the file just after it changed, the save failed and the change was
quietly dropped. Marqora now tries again for up to three quarters of a second, as it already did when
saving documents.

**Section numbering leaves links inside HTML comments alone.** When Number Sections changes a
heading, it also updates the links that point to it, and that included links inside comments, which
the page never shows. They are now left as written.

**A clearer message when another copy of Marqora is running.** Starting a second copy of Marqora
from a different folder, such as a test build beside the installed one, can leave the editor and
preview blank. The message blamed a browser process left over from an earlier session. It now names
the other copy and says to close it.

**Paste and Insert Reference stay in their own tab.** Switching tabs while a paste was still reading
the clipboard or saving a pasted picture, or while the Insert Reference list was open, could put the
text into the document you had switched to. Nothing is inserted now, and the status line says why.
A pasted picture is still saved beside the document it was pasted into.

**Renumber List no longer reports a change it didn't make.** If the editor dropped the renumbering,
for instance because the document changed while the dialog was open, the status line still said the
list had been renumbered. It now says nothing was changed.
