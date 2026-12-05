# Text and background color: hand check

About forty-five minutes, in one sitting. Do a full rebuild first, then open
`docs/TextColor-Sample.md` in split view. Close the sample without saving at the end.

## Looking (four passes: light and dark, under Default and then Pastel)

- [ ] Every text color is readable, and no two look the same at a glance.
- [ ] In the pairs table, every cell is readable. Text on a background with no text color is the
      body color.
- [ ] The heading, the quote, both callouts, the table and the list show their colors. The
      background holding bold, italic, the link and the code reads the same as plain text in it.
- [ ] The `==highlight==` and the yellow background sit side by side and can be told apart.
- [ ] A theme switch changes the headings and callouts, and leaves every span's color as it was.

## The format bar

- [ ] The two split buttons sit after Strikethrough, the same height as their neighbors, and
      line up with them.
- [ ] Each stripe shows the last color: red and yellow at first. In dark mode the yellow
      background's stripe can still be seen.
- [ ] Each tooltip names the color and its key (Ctrl+Shift+J, Ctrl+Shift+G).
- [ ] The swatches, in both modes: the names are under each, and None is last. Look hardest at red
      and orange, as text and as backgrounds, and at blue and gray as backgrounds.
- [ ] The last color picked shows as selected when the swatches open, and the arrow keys start
      from it. It stays marked while the arrows move, and Enter picks the focused one.

## Coloring (each of these once by toolbar, once by right-click, once by shortcut)

- [ ] Select "alpha beta": it takes the color. Ctrl+Z takes it back in one step.
- [ ] Caret in "gamma", nothing selected: the word takes the color.
- [ ] Caret inside "this phrase is red": pick blue, and the whole phrase turns blue.
- [ ] Caret just after the phrase's last letter: it still recolors that phrase.
- [ ] Caret on the middle line of the three-line note: pick green, and all three lines change.
- [ ] Select two words in the middle of a phrase and pick another color: the phrase splits in three.
      Pick the phrase's own color again on them: it joins back into one span.
- [ ] None on a colored phrase takes that kind off and leaves the other.
- [ ] Select from inside "bold phrase" to past its end: refused, with the reason on the status line.
- [ ] Caret in the code block: refused, with the reason on the status line.
- [ ] Pick purple from the swatches, then Ctrl+Shift+J elsewhere: purple. Restart Marqora: the
      stripe is still purple.
- [ ] Mark the tab Read-Only: both buttons and both right-click submenus are grayed, and the
      shortcuts change nothing.

## Getting it out (in dark mode, so each output also proves it comes out light)

- [ ] Word export: the colors and backgrounds come through. A colored word in a heading is plain,
      by design, and so is the table of contents.
- [ ] PDF, and Print to a printer or to PDF: colors and backgrounds present, light palette. A
      colored word in a heading keeps its color here, as in the preview. Word leaving it plain is
      the accepted difference: Word would copy the color into its table of contents.
- [ ] HTML export, then a Folio of the sample: both as the preview shows in light mode.
- [ ] Copy as Rich Text, pasted into Word: the colors and backgrounds come through.
- [ ] Open the HTML export in Edge, then DevTools > Rendering > Emulate vision deficiencies.
      Under each, the pairs table is still readable, though some colors merge.

## The format painter

In the steps below, "the brush" is the format painter's button on the formatting bar.

- [ ] Ctrl+Shift+E in red-on-yellow text, then Ctrl+Shift+P on a plain word: it takes both.
- [ ] The brush, one click with the cursor in colored text: the button stays pressed and the
      pointer over the source text becomes a crosshair. Click a word: it is painted and the brush
      goes up.
- [ ] Drag across a phrase with the brush armed: the phrase is painted.
- [ ] Double-click the brush: paint three words one after another, then Escape puts it down.
- [ ] Click the brush with the cursor in plain text: refused, and the button does not stay down.
- [ ] Armed, then each of these puts it down: a tab switch, a switch to Preview, marking the tab
      Read-Only, Ctrl+Shift+E, a click on the brush.
- [ ] Split view, armed: clicking in the preview paints nothing, and the pointer there is its own.
- [ ] A read-only tab: the brush is grayed.
- [ ] The button's tooltip, the status line and Help > Keyboard Shortcuts all say "Format painter".

## The documents

- [ ] Help > Welcome to Marqora (Shift at startup for a fresh copy): the new try-it line works
      as written, the new paragraph shows its colors, and the scrollbar-tick table names each
      tick in its color.
- [ ] Ctrl+F1: the cheatsheet's two color rows draw their colors.
- [ ] `docs/index.html` in a browser, light and dark: the new tile's colored words read on the
      page, and the grid has no empty cell.
