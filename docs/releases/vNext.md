# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a section per feature, and a
    paragraph with a bold lead per fix under the Fixes heading. Write for someone deciding
    whether to download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Task checkboxes wear your color theme

A task list's boxes now take the color theme's accent. They used to be drawn washed out in gray, whatever the theme. A ticked box is now filled with the accent, with a white tick; an open box has a lighter border in the same color. Every theme has both colors, in light and dark, and both are dark enough to see against the page.

They look the same wherever the document goes: the preview, print, PDF, HTML, Folio, Word and Copy as Rich Text. In a PDF made without backgrounds a ticked box still prints filled, since the fill is the mark and not shading. Word and pasted rich text used to show a ☒ character; they now show a small picture of the same box, which every Word reader draws, with "Done" or "Not done" for a screen reader. A box pasted into Word keeps its space before the task's text, where the old character lost it.

## Copy a table out as CSV

`Edit > Copy Table As` copies the table at the caret as CSV, CSV with semicolons, tab-separated text or Markdown. You pick the format each time from the submenu, so switching between a spreadsheet and a chat message never means a trip to Preferences. `Ctrl+Shift+Alt+C` opens the same list at the caret, starting on the format you used last. A right-click on a table in the preview offers it too, and so does the source pane's Table submenu. It works on read-only documents, since it only reads.

A CSV or tab-separated copy pastes into Excel and Word as real cells, not as one line of text. Cells copy as the words you see in the preview, without the asterisks and link addresses; Preferences can copy the markdown as written instead. A cell that starts with `=`, `+`, `-` or `@` is kept as text so a spreadsheet does not run it as a formula, and values such as `02134` and `1/2` stay as written rather than becoming a number or a date. Select two or more rows first and the menu reads "Copy 3 Rows As", copying just those rows under the header.

`Save Table as CSV File...` writes the table to disk, in a form Excel opens with accents intact. It sits at the end of every Copy Table As menu, the preview's right-click included, so a table can be saved while you are only reading. `marqora-cli tables` does the same from the command line, one table or every table in a document.

## Turn delimited text into a table

`Format > Convert to Table...` makes a table from comma, tab, semicolon or pipe separated lines, or from columns lined up with spaces, as a terminal prints them. It works on the selected lines, on the block at the caret, or on a code block tagged `csv`, `tsv` or `psv`. The separator is worked out for you and a preview shows the table before anything changes. You choose whether the first row is the header, whether quoted text is one cell, whether to skip blank lines, and whether number columns are right-aligned. The table stays inside the quote or list item the lines were in, and Ctrl+Z puts the text back.

`Insert > Table from CSV File...` does the same for a file, reading accents correctly whether the file was saved as UTF-8 or by an older spreadsheet. `Edit > Paste as Table` now takes CSV copied from a text file or a web page too, through the same preview. Cells copied from Excel still paste straight away.

## Fixes

**The preview's caret bar is easier to follow.** The bar beside the caret's block in Side by Side view now shows inside code blocks, marking the line the caret is on, and is gray so it suits any color theme.

**Section numbers that start at 0 are recognized.** A document numbering its sections 0, 1, 2… was read as unnumbered, so Remove Section Numbers said there was nothing to remove and the preview and outline showed Marqora's numbers beside the document's own. Such a document is now recognized: Remove Section Numbers takes the numbers out, the preview leaves them alone, and Number Sections renumbers it from 0. The same applies to `marqora-cli number` and `unnumber`.

**Renumbering leaves unnumbered sub-sections alone.** Number Sections on a document that already numbers its sections, but not their sub-sections, used to number the sub-sections too. Its dialog now has a box, ticked by default, that renumbers only the levels already numbered, so inserting a section and renumbering fixes the numbers you have without adding new ones. Untick it to number every level. `marqora-cli number` does the same, and `--all-levels` numbers everything.

**`marqora-cli number` starts where the app does.** Without `--from`, a document that already numbers itself is now renumbered from its own level, as the app's dialog suggests, rather than from the level named in Preferences. Before, a Preferences setting of Heading 1 numbered the title of a document whose sections started at Heading 2.

**A small wording change to the splash screen's tagline.** It now reads "Private by design · No account · No cloud".
