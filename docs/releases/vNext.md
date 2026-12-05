# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Text and background color

Words can now have a color of their own, and a background behind them, for the parts of a
document that have to stand out. Select a phrase and pick from the two new split buttons on the
formatting bar, after Strikethrough, or right-click in the source pane and choose **Text Color**
or **Background Color**. There are nine text colors and seven backgrounds, and **None** takes a
color off.

- **`Ctrl+Shift+J` and `Ctrl+Shift+G`** apply the last text color and background you picked, as
  a click on each button's main part does. Out of the box they are red and yellow, and the
  stripe under each button shows which one is next.
- **No selection needed.** The color goes on the word at the cursor, and inside a phrase that
  already has one, the whole phrase changes, even across lines. Coloring part of a phrase splits
  it, and `Ctrl+Z` undoes any of it in one step.
- **The same in every color theme**, and tuned to read in light and dark mode, including any
  text color on any background.
- **They go wherever the document goes**: print, PDF, HTML, Folio, Word and Copy as Rich Text.
- **Written into the file** as `<span class="mq-red">` and `<span class="mq-bg-yellow">`. Other
  markdown programs show the words uncolored, so let the words carry the meaning and the color
  only point at it.
- **Not inside code, diagrams or math**, nor front matter or an HTML block, where the span would
  show as literal text. Trying there leaves the text alone and says why on the status line.
- **A format painter** copies a phrase's colors and paints them onto other text. `Ctrl+Shift+E`
  (**Copy Format**) copies the colors at the cursor, and `Ctrl+Shift+P` (**Paste Format**) paints
  them onto the selection or the word at the cursor, as often as you like; both are on the source
  pane's right-click menu too. For the mouse, the format painter's button on the formatting bar
  copies with one click and paints wherever you next click or select; double-click it to keep
  painting until `Escape`.

## Fixes

**Putting marqora-cli on your PATH no longer affects other programs.** The installer used to add
the whole Marqora folder to your PATH, and Windows then offered Marqora's own libraries to every
other program on the PC. A program that picked one up kept it locked, so an update could fail
with "Access to the path 'DWriteCore.dll' is denied" until that program was closed. PATH now gets
a `bin` folder holding only two small launchers for marqora-cli, which run it in cmd, PowerShell,
Git Bash and WSL; in WSL it now works as `marqora-cli` without the link the recipes used to ask
for. Installing this version moves the old entry over by itself. In cmd and PowerShell, `Ctrl+C`
now also asks "Terminate batch job (Y/N)?" after marqora-cli stops.

**A list item after a sub-list no longer stands apart.** In the preview, print, PDF and HTML
export, the item that followed a nested list had a paragraph-sized gap above it, as if a blank
line had been written there. It now sits at the same spacing as the rest of the list.

**Task lists keep their boxes in Copy as Rich Text.** Pasted into Word, a task item lost its box
and became an ordinary bullet, and in a list mixing tasks and plain items the plain items sat a
step further in than the tasks. The copy now carries each box as ☐ or ☒, as the Word export
does, with no bullet beside it, and the items of a list holding tasks line up with the
paragraphs and tables around them, as they do in the preview. A list with no tasks still pastes
as an ordinary Word list.
