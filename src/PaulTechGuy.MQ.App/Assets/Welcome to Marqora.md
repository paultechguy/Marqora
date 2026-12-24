# Welcome to Marqora

**A modern Markdown workspace for Windows 11 — a real editor, a live preview, and
everything in between.**

Marqora pairs a full code editor with a rendered preview that keeps pace as you type.
Diagrams draw themselves, equations typeset themselves, links check themselves, and the whole
thing runs on your machine: no account, no sign-in, no telemetry, and nothing sent anywhere
on its own.

> Write in Markdown. See the finished page. Send it anywhere.

---

## Try it right now

- [x] Open this document — done
- [ ] Press `Alt+2` for the split view, then `Alt+3` to come back to the preview
- [ ] Click the palette button at the right-hand end of the menu bar, next to the zoom buttons, and point at a color theme — this page recolors as you look, and nothing in the file changes
- [ ] Select a few words in the source pane and press `Ctrl+Shift+J` to turn them <span class="mq-red">red</span>, then `Ctrl+Shift+G` to put <span class="mq-bg-yellow">yellow behind them</span> — `Ctrl+Z` takes each back
- [ ] Press `Alt+Shift+4` to go to this page's headings beside it, and arrow down them
- [ ] Press `Ctrl+Shift+O` and choose a folder of your own documents; click one in the panel to open it
- [ ] Press `Ctrl+F1` for the Markdown cheatsheet, and leave it beside the editor
- [ ] Double-click the diagram further down this page
- [ ] Press `Ctrl+Shift+F` and search every open document at once
- [ ] Press `Ctrl+Shift+H` and replace across all of them, in one step
- [ ] Right-click this tab and tick **Pinned**, or **Read-Only** to stop yourself editing it
- [ ] Type a word wrong on purpose, watch the scrollbar, then press `Ctrl+.` on it

> [!NOTE]
> Nothing here is a demo mode. It is the app, and this is an ordinary Markdown file on your
> disk — edit it, save it, or write over it entirely.

---

## The workspace

```mermaid
flowchart LR
    A[Your Markdown file] --> B[Source pane<br/>Monaco editor]
    B --> C{Live render}
    C --> D[Preview pane]
    C --> E[Diagrams · Math · Highlighting]
    C --> F[Problem checks]
    D --> G[PDF · Word · HTML · Rich text]

    classDef input fill:#2f7c85,stroke:#1f5a61,color:#fff
    classDef engine fill:#6f42c1,stroke:#553098,color:#fff
    classDef out fill:#1a7f37,stroke:#125926,color:#fff
    classDef ship fill:#9a6700,stroke:#6f4a00,color:#fff

    class A,B input
    class C engine
    class D,E,F out
    class G ship
```

Source on the left, the finished page on the right, and a render between them fast enough
that the preview is simply what your document looks like. The panes scroll together — mapped
through source line numbers rather than scroll percentage, so a tall diagram never throws the
alignment off.

| View         | Shortcut | For                   |
| ------------ | -------- | --------------------- |
| Source only  | `Alt+1`  | Writing at speed      |
| Split        | `Alt+2`  | Writing and watching  |
| Preview only | `Alt+3`  | Reading and reviewing |

---

## What makes it worth your time

**A real editor, not a text box.** The source pane is Monaco — the editor from Visual Studio
Code — with find and replace, multiple cursors, undo that goes as far back as you need, and
syntax highlighting inside fenced code blocks.

**Documents in tabs.** Every tab keeps its own undo history, cursor and scroll position, so
switching costs nothing and loses nothing. `Ctrl+1`–`Ctrl+8` jump straight to a tab,
`Ctrl+Tab` walks along them, and dragging reorders them.

**Pinned tabs stay put.** Right-click a tab and tick **Pinned**: it moves to the left of the
strip, wears a pin, and Close Other Tabs, Close Tabs to the Right and Close All Tabs leave it
alone. Drag a tab into or out of the pinned group to pin or unpin it without the menu. The pin
is remembered per file, so the document you keep to hand is still there next week.

**Read-Only, when a document is for reading.** A specification, a style guide, somebody else's
README — right-click the tab and tick **Read-Only**, or use `File > Read-Only`, and Marqora will
not write that file until you take the tick off. Its tab shows a padlock. Typing does nothing and says so at the caret,
and Save, Save All and `Ctrl+Shift+H` leave the document out rather than reaching it and
stopping. It is Marqora's own mark, remembered per file — not the read-only tick in the file's
Windows properties, which it never touches.

**Your session comes back.** Close Marqora with a dozen documents open and they are all there
next time, with the same tab in front.

**Color, without touching your files.** The palette button at the right-hand end of the menu
bar, next to the zoom buttons, opens a gallery of color themes for headings, links, callouts,
tables, code and diagrams. Point at one and this document changes to it straight away; scroll to see
more, click to keep it. Prints and exports follow it too, and your markdown stays exactly as you
wrote it.

**Or make a theme of your own.** The theme manager is a small program that comes with Marqora:
`marqora-themes.exe`, in the same folder as `Marqora.exe`. Start from any theme, change its colors
while a sample page follows along, and choose **Install**; the theme is in the gallery at once. It
checks that every text color can be read, in light and in dark, and suggests one that works when
yours can't. Export a theme to share it, or import one you were sent.

**Color in the words themselves, when one has to stand out.** Select a phrase and pick from the
two color buttons on the formatting bar, or right-click and choose **Text Color** or
**Background Color**: <span class="mq-blue">nine text colors</span>,
<span class="mq-bg-green">seven backgrounds</span>, or
<span class="mq-purple mq-bg-yellow">one of each</span>. `Ctrl+Shift+J` and `Ctrl+Shift+G`
apply the last ones you picked. With nothing selected, the color goes on the word at the cursor;
inside a phrase that already has one, the whole phrase changes. Unlike a theme, this is written
into the file, as `<span class="mq-red">`, so it travels with the document into print, PDF, Word,
HTML and the clipboard, and reads the same in every theme, light or dark. Other markdown programs
show the words uncolored, so let the words carry the meaning and the color only point at it.
The format painter copies a phrase's colors onto other text: `Ctrl+Shift+E` copies and
`Ctrl+Shift+P` paints, or use its button beside the color buttons, and double-click it to keep
painting until `Escape`.

**Markdown without the punctuation.** The Format menu and the formatting bar beneath it apply bold,
italic, links, lists, quotes, headings, tables and code blocks — and everything toggles, so
the button that switched something on switches it off again. The bar is live: it lights up
for whatever the cursor is inside, and the heading control reads `H2` when you are in one.

**One tidy-up command.** `Shift+Alt+F` formats the document against sixteen rules you choose
from — spacing, list markers, ordered numbering, table alignment, line endings and the rest.
Three promises hold whatever you switch on: it never changes what the document renders to, it
never touches the inside of a code block or your front matter, and `Ctrl+Z` takes the whole
reformat back in one step.

**Tables you can type in.** With the caret in a table, `Tab` and `Shift+Tab` move between cells
and `Enter` moves down a row; `Tab` in the last cell, or `Enter` on the last row, adds another.
`Alt` and the arrow keys move a row or a column, and the table lines itself up as you leave a
cell you changed. `Format > Table` and a right-click insert, delete and sort, `Insert > Table...`
asks for a size, and `Edit > Paste as Table` turns cells copied from a spreadsheet into one.
`Format > Convert to Table...` does the same for comma, tab or semicolon separated lines already in
the document, and `Insert > Table from CSV File...` for a file, each with a preview before it
writes. Going the other way, `Edit > Copy Table As` puts the table at the caret on the clipboard as
CSV, tab-separated text or Markdown, ready for a spreadsheet.

**Problems, underlined.** A dead link renders exactly like a live one, so Marqora checks them
for you — missing files, missing images, and anchors that point at no heading — along with the
small style slips the formatter would fix.

**And ticked in the scrollbar.** Every mark also leaves a tick in the source pane's scrollbar,
so a long document can be scanned for problems without being scrolled through. Click a tick to
jump to it. The color says what kind of mark it is:

| Tick                                  | What it means                                       | Switch it off with                      |
| ------------------------------------- | --------------------------------------------------- | --------------------------------------- |
| <span class="mq-red">Red</span>       | A misspelled or repeated word                       | `View > Proofing > Spell Check`         |
| <span class="mq-orange">Amber</span>  | A broken link, a missing image or a dead anchor     | `View > Proofing > Show Problems`       |
| <span class="mq-gray">Gray</span>     | A picture with no alt text — incomplete, not broken | `View > Proofing > Show Problems`       |
| <span class="mq-purple">Violet</span> | A picture that will not appear in the preview       | `View > Proofing > Show Blocked Images` |

Those four are Marqora's own. The editor adds ticks of its own too — for find matches while
`Ctrl+F` is open, and for the other places the word at the cursor appears.

**Links go where they point.** Click a link in the preview to a file beside your document and
it opens: a Markdown document in a tab of its own, at the heading the link names, and anything
else in the app Windows uses for it. A link to a file that is not there says so, and one to a
program asks before anything runs.

**Find All.** `Ctrl+Shift+F` answers "where does this appear?" in one window: every match at
once, across every open document, grouped by the file it came from. Select a row and the
source pane switches tabs, scrolls to the line and selects the text. `F3` and `Shift+F3` walk
the matches without leaving the window. Its scope menu can also search every markdown file in
the folder panel's folder, open or not, and **Find in Folder...** on a folder's right-click menu
searches just that one.

**Replace All.** `Ctrl+Shift+H` is the same window with a *Replace with* box unfolded — or use
the chevron beside the search box to fold it out yourself. Fill both boxes and press **Replace
All**; it finds the matches and asks before changing anything, naming how many and where. In
regular-expression mode the replacement can refer back to what matched with `$1`, `${name}` or
`$&`, and the icon beside the box lists them. Every document it touches is one `Ctrl+Z`.

**The outline.** The panel on the left lists this document's headings, indented by level, and
highlights whichever section you are reading — the caret's in the source pane, the top of the
page in preview. Click one, or walk them with the arrow keys, and both panes move together.
Type in the box at the top to narrow a long document down to the headings you meant, or use the
chevrons (`Left` and `Right` on the keyboard) to collapse the sections you are not working on.
Right-click for **Collapse All** and **Expand All**.

Its pin, or `Alt+4`, moves it to a tab on the window's edge, out of the way until you click
the tab and it slides out over the text; pin it again to dock it. Either way, `Alt+Shift+4` is
the way to it and back again, and `Escape` returns you to the text. This page is long enough to
be worth trying it on.

**The folder panel.** `Ctrl+Shift+O` shows a folder above the outline: its documents and
images as a tree, with the one you are reading picked out. Click a document to open it, `F2` to
rename it, and `Delete` to send it to the Recycle Bin. Drag a picture from the panel into the
source pane and its link lands where you let go. `Alt+6` docks it or moves it to the edge, just
as `Alt+4` does for the outline, and the folder is still there next time you start Marqora.
If the folder is in a Git repository, a small letter marks each file that differs from the last
commit: `M` for modified, `U` for new, `C` for a conflict.

The same headings are a keystroke away while you write. Press `Ctrl+R` in the source pane — or
use **Insert > Reference to Heading...**, or right-click and choose **Insert Reference...** — pick
a heading, and Marqora writes the link to it, by its words or by its section number. Select some
text first and that text becomes the link instead.

---

## Diagrams, math and code

Fenced ` ```mermaid ` blocks become diagrams in the preview. **Double-click one** and it opens
in a window of its own that you can resize, park on a second monitor, and leave open while you
keep editing — it redraws as the diagram changes.

```mermaid
sequenceDiagram
    participant You
    participant Marqora
    participant Anyone

    rect rgba(63, 143, 152, 0.15)
        You->>Marqora: Type a paragraph
        Marqora-->>You: Rendered, instantly
    end

    rect rgba(154, 103, 0, 0.15)
        You->>Marqora: Export to PDF
        Marqora-->>Anyone: A document that stands on its own
    end
```

Math is typeset with KaTeX, inline as $a^2 + b^2 = c^2$ or as a display block:

$$
\sigma = \sqrt{\frac{1}{N}\sum_{i=1}^{N}(x_i - \mu)^2}
$$

Code is highlighted in both panes, in whichever language you name on the fence:

```csharp
public static string Greet(string name) => $"Hello, {name}.";
```

The rest of it is here too — tables, footnotes, task lists, definition lists, YAML front
matter, auto-links, emoji :rocket:, ==highlighting==, super^script^ and sub~script~.[^1]

[^1]: All of it rendered locally. Marqora never sends your document anywhere.

---

## Taking it elsewhere

| Export                              | What you get                                                                      |
| ----------------------------------- | --------------------------------------------------------------------------------- |
| `Ctrl+Shift+C` — Copy as Rich Text  | The formatted page on the clipboard, ready for Word, Outlook or Confluence        |
| `File > Export > Export to PDF...`  | A printed copy, with paper size, orientation and margins of your choosing         |
| `File > Export > Export to HTML...` | One self-contained `.html` file — styles inlined, images embedded, fonts included |
| `File > Export > Export to Word...` | A real `.docx` — Word's own heading styles, numbering, tables and footnotes       |
| `File > Share as Folio...`          | Every open document *and* the images they use, gathered into one thing to send    |
| `Review > Share Review...`          | This document with your comments in its margin, one read-only page to send back   |

Exports come from the preview you are looking at rather than from a fresh render, so diagrams
are already drawn, math is already typeset and code is already colored. What you see is what
leaves the building — and a diagram takes a little of its behavior with it: in an exported
HTML file or a Folio it reads **Click to view**, and a click lifts it out of the page onto a
card of its own, clear of the text around it. Click again and it goes back.

Word is the one that works differently, because it has to. A `.docx` is not a web page, so the
document is read again and written into Word's own constructs: headings that the navigation
pane can find, lists Word counts itself, tables it can resize, equations you can click into and
edit. Only the three things a browser alone can make — the diagrams, the typeset math and the
colored code — come from a browser, one of the export's own that never appears on screen, so a
preview still catching up or showing another tab makes no difference to the file. And a Word
export never refuses: whatever cannot be drawn, you get the document without it rather than no
document.

> [!TIP]
> `Ctrl+Shift+C` copies the formatted page rather than the Markdown — the quickest way into an
> email or a Word document, with the diagrams already drawn and the math already typeset.

A **Folio** is the one that takes more than a single document. The others hand you the page in
front of you; a Folio takes the whole set, collects every picture they point at — including the
ones living somewhere else on your disk — and fixes the paths so none of it breaks on the way.
Sent as one file, it opens in any browser without Marqora, and dropping that same file back on
this window unpacks it into the documents it was made from.

> [!IMPORTANT]
> A Folio is the only export that takes more than the document in front of you — and the only
> one you can drop back on this window to get those documents back.

> [!NOTE]
> A Folio is unpacked on its own. Drop or open it together with other files and only the Folio
> is unpacked — the other files are ignored, so open them separately.

One kind of leaving is not an export at all: Markdown pasted into a pull request, a wiki or an
issue, where nothing will number your headings on the way. The numbers Marqora draws from
`View > Heading Numbers` are never written to your file, so `Tools > Number Sections...` is the
command that writes them in — it asks where to count from, and replaces rather than adds, which
makes it a renumber: drop a section into the middle, run it again, and everything below moves
along one. **Remove Section Numbers** is the other direction, for taking somebody else's
hard-coded numbers out so Marqora's own can do the job. Either is one `Ctrl+Z`.

---

## Commenting on someone else's document

Reading a colleague's design, or a plan an AI has just written, and wanting to say something about
it no longer means typing notes into their text. `Review > Start Commenting` (`Ctrl+Shift+R`)
works the way Word and Acrobat do: the document is locked so nothing you do can change it, the
window shows the preview alone, and a sidebar opens beside it.
Try it on this page: press `Ctrl+Shift+R`, select a sentence you have an opinion about, and
say so.

Select a passage in the preview and an **Add comment** button appears over it. Click it, or press
`Ctrl+Shift+M`, and type the note into the card that opens; `Ctrl+Enter` saves it and `Esc` lets
it go. The passage is highlighted in teal and numbered, the numbers run down the page in reading
order, and pointing at a comment lights its card, and the other way round. **Double-click** a
comment in the page to edit it.

A diagram has no text to select, so it takes a comment another way: right-click it and choose
**Comment on Diagram...**, or point at it and click the button in its corner. The comment is
about the whole diagram.

A comment can carry a little formatting, written the way the preview reads it or put on the
selected words with a key:

| Style         | Write            | Or press            |
| ------------- | ---------------- | ------------------- |
| **Bold**      | `**bold**`       | `Ctrl+B`            |
| *Italic*      | `*italic*`       | `Ctrl+I`            |
| Underline     | `++underline++`  | `Ctrl+U`            |
| ==Highlight== | `==highlight==`  | `Ctrl+Shift+H`      |
| `Code`        | `` `code` ``     | `` Ctrl+` ``        |

Every comment has a type: **Info** unless you say otherwise, or **Suggestion**, **Needs reply**,
**Important** or **Critical**. Pick one from the chip at the bottom left of the card, or press
`Ctrl+1` to `Ctrl+5` while you type. The comment's number takes the type's color, and the
sidebar's heading counts the ones that need attention.

When you are done, **Share Review...** saves one read-only page for the author: the document as
you read it, each comment highlighted with its note in the margin, and a line at the top saying
which version you reviewed. It opens in any browser without Marqora. **Copy as Markdown** puts
the same comments on the clipboard written into the text itself, the form an AI can act on — and
opened back in Marqora, that text shows its comments as comments.

> [!NOTE]
> Comments live for this sitting only. Nothing is written into the file, and **End Commenting**
> throws them away — after asking, if you have not shared them yet. A page you shared is the
> exception: drop it back into Marqora, or use **Review > Resume Shared Review...**, and the
> review picks up where it was — the version you reviewed, its pictures, and every comment — even
> days later or on another computer.

---

## Yours, and only yours

Marqora is local software. It opens files from your disk, renders them in its own process, and
writes them back where you put them. There is nothing to sign in to and nothing to opt out of.

| Where                                                    | What                                    |
| -------------------------------------------------------- | --------------------------------------- |
| `%LOCALAPPDATA%\PaulTechGuy\Marqora\settings.json`       | Preferences and window placement        |
| `%LOCALAPPDATA%\PaulTechGuy\Marqora\recent-files.json`   | Recent and pinned files                 |
| `%LOCALAPPDATA%\PaulTechGuy\Marqora\user-dictionary.txt` | Words you have taught the spell checker |
| `%LOCALAPPDATA%\PaulTechGuy\Marqora\snippets\`           | Your own snippets, one per file         |
| `%LOCALAPPDATA%\PaulTechGuy\Marqora\logs\`               | Rolling logs, kept 14 days              |

Deleting any of it is safe. Marqora writes it again.

Spell checking is part of that promise rather than an exception to it. The words come from the
dictionary Windows already has on this machine, so nothing you type is sent anywhere to be
checked and there is nothing to download. Editors that lean on a web service for this are
common; Marqora is not one of them.

Checking for updates is the same kind of thing. Marqora never asks GitHub — or anyone else —
whether a newer version exists, which is precisely why it cannot tell you. What it keeps
instead is a clock: every thirty days a line appears in the status bar suggesting you look,
and clicking it hands the releases page to your browser. Nothing is fetched and nothing is
sent. The reminder waits for a pause in your typing, and appearing is what resets it, so it
will not come back sooner because you ignored it. Change the interval on the Advanced page of
Preferences, or set it to zero and never see it. `Help > Marqora Releases Online` opens the same
page whenever you want it.

---

## Worth knowing

- **One window.** Opening a document while Marqora is running adds a tab to the window you
  already have, rather than starting a second copy.
- **The tab menu holds the rest.** `Ctrl+Shift+T` reopens the tab you just closed, **Close Tabs
  to the Right** clears everything after this one, and **Copy** hands you the document's name,
  its relative path, its full path, or a finished Markdown link — the last being what you want
  when linking one of your documents to another.
- **`Ctrl+Shift+O` opens a whole folder**, one tab per Markdown file — and deliberately not its
  subfolders, so pointing it at a repository does not produce hundreds of tabs.
- **Files are watched.** If a document changes on disk and you have no unsaved edits in it, the
  tab quietly catches up. If you do have edits, Marqora asks first.
- **Snippets are just files.** Drop a `.md` file into your snippets folder and it appears on the
  **Insert** menu, under *Your snippets*. `$0` in the file is where the caret lands,
  and `$SEL` is where your selected text goes.
- **Callouts take the text you are looking at.** Select a sentence, or just leave the caret in a
  paragraph, and **Insert > Callouts > Note** puts it inside the callout instead of leaving you
  an empty one to retype into.
- **Everything is on the keyboard.** `Alt` puts you on the menu bar, and `Help > Keyboard
  Shortcuts...` lists every shortcut in the app with a button that copies the lot.
- **The same commands work in a terminal.** `marqora-cli`, installed beside the app, formats,
  numbers headings, checks links, exports, pulls tables out as CSV and builds Folios without
  opening a window, through the same code: `marqora-cli check "docs/**/*.md"` finds every dead
  link in a folder at once, and `marqora-cli export pdf "docs/**/*.md"` puts a PDF beside each
  document. If the
  installer did not put it on your PATH, it is in the folder Marqora is installed in, and
  `marqora-cli --help` is the place to start. `Help > Command Line Manual` opens its manual,
  which links to recipes for everyday jobs in PowerShell, cmd and bash.
- **An AI agent can learn to write for Marqora.** `Help > AI Agent Authoring Guide` opens a guide
  to give it: what Marqora renders, how to check its own work, and a short prompt to paste into its
  instructions. Marqora has no AI of its own and sends nothing to one.

---

## The shortcuts worth memorizing

| Command                   | Keys                             | Command                        | Keys                            |
| ------------------------- | -------------------------------- | ------------------------------ | ------------------------------- |
| Open                      | `Ctrl+O`                         | Bold / italic                  | `Ctrl+B` / `Ctrl+I`             |
| Open folder               | `Ctrl+Shift+O`                   | Link / link to a heading       | `Ctrl+K` / `Ctrl+R`             |
| Save / Save all           | `Ctrl+S` / `Ctrl+Shift+S`        | Format document                | `Shift+Alt+F`                   |
| New / close / reopen tab  | `Ctrl+N` `Ctrl+W` `Ctrl+Shift+T` | Find All / Replace All         | `Ctrl+Shift+F` / `Ctrl+Shift+H` |
| Source / split / preview  | `Alt+1` `Alt+2` `Alt+3`          | Cheatsheet                     | `Ctrl+F1`                       |
| Outline: dock or edge     | `Alt+4`                          | Go to the outline, and back    | `Alt+Shift+4`                   |
| Folders: dock or edge     | `Alt+6`                          | Go to the folders, and back    | `Alt+Shift+6`                   |
| Spell check on / off      | `F7`                             | Correct the word at the cursor | `Ctrl+.`                        |
| Zoom the active pane      | `Ctrl` `+` `-` `0`               | Word wrap                      | `Alt+Z`                         |
| Heading numbers, this tab | `Alt+5`                          | Number from heading 1 / 2 / 3  | `Alt+Shift+1` to `3`            |
| Start / end commenting    | `Ctrl+Shift+R`                   | Comment on the selection       | `Ctrl+Shift+M`                  |
| Text color, last picked   | `Ctrl+Shift+J`                   | Background, last picked        | `Ctrl+Shift+G`                  |
| Table: next cell or row   | `Tab` / `Enter` in a table       | Table: move a row or column    | `Alt` + an arrow key            |
| Table: copy as CSV or TSV | `Ctrl+Shift+Alt+C`               | Copy as Rich Text              | `Ctrl+Shift+C`                  |

Those are the keys; the syntax is one more. `Ctrl+F1` opens the Markdown cheatsheet — every
construct on this page and a few that are not, each one's markup sitting beside its result, with
the diagrams and the equations really drawn rather than pictured. It is a window rather than a
dialog, so it can stay open beside the editor while you type, and it comes back to the place you
left it. `Ctrl+F1` closes it again.

---

## About this document

This page opens by itself the first time you run a new release of Marqora, so you always know
what the version in front of you can do. It is a copy kept in your own data folder, which means
you can scribble on it, save it, or close it and never think about it again — the next release
brings a fresh one.

**Want it back?** `Help > Welcome to Marqora` opens it again, exactly as you left it. To undo
your scribbles as well, hold `Shift` while starting Marqora: that replaces the copy with the
one that shipped, however long ago this version introduced itself.

`Help > About Marqora` shows the version you are running, along with where everything lives and
a **Copy details** button for when something needs reporting.

**Now open something of your own.** `Ctrl+O`, or drag a file onto the window.
