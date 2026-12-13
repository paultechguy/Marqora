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

## Fixes

**The preview's caret bar is easier to follow.** The bar beside the caret's block in Side by Side view now shows inside code blocks, marking the line the caret is on, and is gray so it suits any color theme.

**Section numbers that start at 0 are recognized.** A document numbering its sections 0, 1, 2… was read as unnumbered, so Remove Section Numbers said there was nothing to remove and the preview and outline showed Marqora's numbers beside the document's own. Such a document is now recognized: Remove Section Numbers takes the numbers out, the preview leaves them alone, and Number Sections renumbers it from 0. The same applies to `marqora-cli number` and `unnumber`.

**A small wording change to the splash screen's tagline.** It now reads "Private by design · No account · No cloud".
