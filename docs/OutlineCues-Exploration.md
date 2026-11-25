# Outline cues: feature exploration

A product exploration of small icons in the outline that say what each section contains: a
diagram, a table, a `WARNING` callout. It covers what could be marked, what should be, how it
looks, and how a person chooses. It is not an implementation plan. Eight decisions were settled
in discussion on 2026-11-24 and are recorded in [Decisions](#decisions). Everything else here is
a proposal, and what still needs an answer is in [Still open](#still-open).

---

## Why

The outline answers *what is this section called* and *where am I*. It does not answer *where is
the thing I remember*. People remember a document by what they saw in it: the section with the
deployment diagram, the one with the big comparison table, the one with the red box about data
loss. The outline has room to say so, and Marqora already knows.

Three people this helps:

- **The reader looking for something seen before.** "It was next to a diagram" becomes a glance.
- **The author checking coverage.** Which sections have a picture, and which are a wall of text.
- **The careful reader.** Seeing every section with a Warning or Caution before starting on the
  first step.

---

## What Marqora has today

| Existing piece | What it does now | What the cues take from it |
|:---|:---|:---|
| **Outline row** | One line of text: the heading number, dimmed, then the words; 13 pixels of indent per level; the rest is cut with an ellipsis. Tooltip: *H2 · line 213* | The row and its tooltip both gain content. The row stays one line |
| **Outline width** | Opens at 240, can be dragged down to 160 | The tightest limit on the design; see [How much room there is](#how-much-room-there-is) |
| **List headings** preference | Hides headings below a chosen level | Hidden sections hand their cues up to a visible parent |
| **Filter box** | Keeps the headings whose words match. Headings that do not match are dropped, parents included | A filter button joins it, following the same rule |
| **The render** | Parses the whole document once and collects headings, links and images, anchors, and whether there is any diagram at all, each with a source line | Section contents come from the same parse. No second read of the document |
| **Color themes** | Give each of the five callouts a title color in light and dark | Callout icons take those colors |
| **Insert Reference** | Lists headings using the same row type as the outline | Stays plain text. It is for choosing a heading, not for finding content |

There is no collapsing in the outline: every heading within the depth limit is listed. A parent
therefore almost never hides anything, which is why a row can report on its own section only.

---

## Principles

1. **The outline stays a list of headings.** Cues are quieter than the words and give way to
   them.
2. **A cue states a fact about the document, not an opinion.** "Has a table" is a fact.
   "Too long" is an opinion, and is not in this feature.
3. **Absence means something.** A row with no icon has none of the chosen kinds, so a kind that
   is switched on must be marked everywhere it occurs, hidden sections included.
4. **Nothing is said by color alone.** Every kind has its own shape and its own words.
5. **A mark on every row is a mark on none.** Kinds that nearly every section has are left out,
   or are off by default.
6. **Nothing is written anywhere.** Not into the document and not beside it.

---

## Decisions

| # | Question | Decision |
|:--|:---|:---|
| 1 | Where do cues go on a row? | **Small icons at the right edge.** The heading is cut first; past a limit the last place becomes *+N* |
| 2 | Do parents show what their subsections contain? | **No, except for hidden ones.** A row shows its own content. When the depth limit hides a subsection, its cues appear, fainter, on the nearest visible parent |
| 3 | Which families of cue? | **Content and callouts.** Problems to fix, and size, are not in this feature; see [Later](#later) |
| 4 | What is on at first? | **A short useful set:** diagrams, tables, images, Warning, Caution |
| 5 | What does clicking an icon do? | **Nothing special.** It is part of the row, and the row goes to its heading |
| 6 | Can the outline be filtered by content? | **Yes.** A button beside the filter box, listing the kinds present in this document |
| 7 | What color are they? | **Gray, except callouts,** which take their color from the color theme |
| 8 | How does a person choose? | **A master switch and a checklist** in Preferences, with the icons in it so it doubles as the key. The order of icons is fixed |

---

## What can be marked

### The recommended kinds

Every kind below is separately switchable. *Priority* is the order icons are drawn in, left to
right, and the order in which they survive when a row runs out of room.

| Priority | Kind | Counts as one | Default | Tooltip says |
|--:|:---|:---|:--|:---|
| 1 | **Caution** callout | `> [!CAUTION]` | On | *1 Caution callout* |
| 2 | **Warning** callout | `> [!WARNING]` | On | *2 Warning callouts* |
| 3 | **Important** callout | `> [!IMPORTANT]` | Off | *1 Important callout* |
| 4 | **Diagram** | A `mermaid` fence | On | *2 diagrams: flowchart, sequenceDiagram* |
| 5 | **Table** | A markdown table, or an HTML `<table>` | On | *1 table* |
| 6 | **Image** | `![]()`, or an HTML `<img>` | On | *3 images* |
| 7 | **Media** | HTML `<video>`, `<audio>`, `<iframe>`, `<embed>`, `<object>` | Off | *1 video* |
| 8 | **Task list** | A list item with a check box | Off | *Tasks: 3 of 7 done* |
| 9 | **Tip** callout | `> [!TIP]` | Off | *1 Tip callout* |
| 10 | **Note** callout | `> [!NOTE]` | Off | *1 Note callout* |
| 11 | **Math** | A display equation | Off | *4 equations* |
| 12 | **Code block** | A fenced or indented block that is not a diagram | Off | *5 code blocks: csharp, json* |
| 13 | **Collapsible block** | HTML `<details>` | Off | *1 collapsible block* |
| 14 | **Footnote** | A footnote mark in the text | Off | *2 footnotes* |
| 15 | **Comment** | A review comment written in the document as `{>>…<<}` | Off | *1 comment* |
| 16 | **Quotation** | A block quote that is not a callout | Off | *1 quotation* |
| 17 | **Definition list** | A list of terms and definitions | Off | *1 definition list* |

Callouts come first because a warning is the cue most expensive to miss. Pictures of any kind
come next, because they are what people remember a section by. Code is low, and off, because in
technical documents most sections have some.

### Suggestions inside a kind

- **Diagrams name their type** in the tooltip, using the word the author wrote (`flowchart`,
  `gantt`). Marqora already reads it for review comments. One icon covers every type; an icon per
  type would be more than twenty shapes to learn.
- **Task lists show progress.** The icon is an empty check box while anything is open and a
  ticked one when all are done. It is the one kind where the state is worth a second shape.
- **Code names its languages** in the tooltip.

### Rules that keep the marks honest

| Case | Rule |
|:---|:---|
| Which section owns an item | The last listed heading at or above its line, which is how the outline already decides *where am I* |
| Content before the first heading | Belongs to no row and is not marked. See [Still open](#still-open) |
| An example inside a code fence | Not marked. A table shown as text in a fence is code, and only code |
| An item inside another (a table inside a Warning, a diagram in a list) | Both are marked |
| A badge: an image wrapped in a link | Not an image. Otherwise every project README would mark its first section for its build badges |
| An icon or emoji in running text (`:rocket:`) | Not an image |
| Inline math and inline code | Not marked. They are punctuation in technical writing |
| Math in a `math` fence | An equation if the preview draws it as one, otherwise code. The cue says what the preview shows |
| Where a footnote is defined | Not marked. Marqora marks the section that refers to it |
| An image that is missing or blocked | Still an image. The cue says the author put one there, not that it loads |
| HTML inside a comment, `<script>` or `<style>` | Not marked. It is not drawn, and the media check already skips it |
| A heading inside a block quote | Already in the outline today, so it starts a section here too |
| Two kinds both true of one block | The more particular one. A callout is not also a quotation; a diagram is not also code |

The rule behind the table: **a cue agrees with the preview.** If the preview draws a table, the
row says table.

### Considered and left out

| Candidate | Why not |
|:---|:---|
| Links | Nearly every section has one |
| Bulleted and numbered lists | The same |
| Bold, italic, highlight, inline code | Formatting rather than content |
| Horizontal rules, emoji, abbreviations | Nobody looks for a section by them |
| Front matter | Belongs to the document, not to a section |
| HTML comments | Notes the author hid. Some would want them found, others would be surprised to see them announced. Not without being asked for |
| Other raw HTML | "Contains HTML" describes how it was written, not what the reader sees |
| Fenced containers (`:::`) | Their meaning is the author's own, so no icon could say it |

---

## What it looks like

### Docked, with the first-run set

```text
┌──────────────────────────────┐
│ Outline                   📌 │
│ [ Filter outline       ] [▽] │
│  Overview                    │
│    Architecture          ◇ ▦ │
│ ▌  Deployment            ⚠ ◇ │
│      Rolling back          ⛔ │
│    Configuration           ▦ │
│      Environment varia…  ▦ ▣ │
│  Glossary                    │
└──────────────────────────────┘
  ⛔ caution  ⚠ warning  ◇ diagram  ▦ table  ▣ image   ▌ current section
```

The drawings here use stand-in characters. The real icons are one-color glyphs of the panel's
small size, chosen in the plan: the ones the toolbar and menus already use for the same thing
where there is one (image, code block, task list, block quote), and drawn shapes where the icon
font has none that reads at 12 pixels.

- **Icons end at the same right edge on every row,** whatever the indent, so the edge can be
  scanned. A kind does not have a fixed column.
- **One icon per kind,** however many there are. Counts are in the tooltip.
- **Headings without cues lose nothing.** The icon area takes no width on a row that has none.
- **The heading's own look does not change.** No bold, no color, no background.

### How much room there is

An icon takes about 16 pixels. At the default width of 240, a level 3 heading has roughly 190
pixels after its indent and padding. Three icons leave it about 140, or 22 characters. At the
narrowest width of 160 the same three would leave it about 9.

So two limits, whichever is smaller:

- **At most three icon places** on a row.
- **At most a third of the row** after its indent, and never fewer than one place.

When there are more kinds than places, the last place reads **+N**, where N is the number of
kinds not drawn. The tooltip always lists all of them.

How often would that happen? A rough scan of 35 documents in this repository (976 headings,
including the Welcome page and the markdown test document) gives:

| | First-run set | Twelve of the kinds at once |
|:---|--:|--:|
| Sections with at least one icon | about 23% | about 50% |
| Most kinds in one section | 2 | 6 |
| Sections with more than three kinds | 0 | 5 |

The first-run set marks about one row in four and never overflows, which is what a set of cues
should do. The scan counted the five first-run kinds plus the other callouts, code, task lists,
math and footnotes by pattern rather than by parsing, so treat it as a size rather than a
measurement. It is also one author's writing.

### When the depth limit hides a section

```text
 All levels listed               Limited to Heading 2

 Setup                           Setup
   Install                         Install              ⚠ ◇    faint
     On Windows          ⚠         Configure              ▦
     On Linux            ◇
   Configure             ▦
```

- A hidden section's cues go to its nearest listed ancestor, drawn fainter, and its tooltip keeps
  the two apart: *In subsections: 1 Warning callout, 1 diagram*.
- A kind that is both the row's own and hidden below it is drawn once, at full strength.
- The text filter does **not** hand cues up. The person asked to see only matching headings, and
  a match that carried other sections' icons would be wrong about itself.

### The tooltip

```text
H2  ·  line 213
1 Warning callout
2 diagrams: flowchart, sequenceDiagram
In subsections not listed: 1 table
```

It lists the kinds switched on, in priority order, plus the one being filtered for.

### Color

- **Content icons** use the dimmed gray of the panel's other small icons.
- **Callout icons** use the callout's *title* color from the color theme in force, in the
  window's own light or dark mode.
- **On the current row, callout icons take the row's text color.**

The last rule and the choice of slot come from measuring all eleven themes against an
approximate panel background (`#f3f3f3` light, `#202020` dark), all five callouts each, 55
pairs per mode. A graphic needs 3:1.

| Color, and where it sits | Light: lowest, pairs under 3:1 | Dark: lowest, pairs under 3:1 |
|:---|:---|:---|
| Title color on the panel | 4.55, none | 5.79, none |
| Bar color on the panel | 1.52, **9** | 5.79, none |
| Title color on the current row | 3.59, none | 2.88, **2** |
| Title color on the current row, pointer over it | 3.29, none | 2.35, **22** |

The bar color is out. The title color is right everywhere except on the teal row, where a
different shape on a plain text color still says which callout it is. A theme test should hold
the title color to 3:1 on the panel, so a new theme cannot break it.

In a Windows contrast theme every icon uses the system text color.

---

## Finding by content

A funnel button sits at the right of the filter box.

```text
 [ Filter outline         ] [▽]
                  ┌────────────────────┐
                  │ ☑ ⚠  Warning     2 │
                  │ ☐ ◇  Diagrams    4 │
                  │ ☐ ▦  Tables     11 │
                  │ ☐ {} Code       19 │
                  │ ────────────────── │
                  │ Clear              │
                  └────────────────────┘
```

- **It lists every kind present in this document,** not only the kinds shown as icons.
  Preferences says what to show all the time; this says what to look for now. While a kind is
  being filtered for, its icon is drawn on the matching rows even if it is normally off.
- **The number is how many listed rows have it,** so it is how many rows will remain.
- **Several ticks mean any of them.** Typed words narrow further: both must match.
- **Rows that do not match are dropped, parents included,** as the text filter does. With a depth
  limit, a row matches for the hidden sections it speaks for.
- **The button looks pressed while a filter is on.** A list that is short for a reason must say
  so.
- **Escape in the filter box** clears the words first, then the ticks, then leaves the panel.
- **Nothing is saved.** The ticks clear when another document comes to the front. Typed words
  stay across tabs today; the ticks do not, because the kinds on offer are this document's. Editing away
  the last table while filtering by tables leaves the tick and an empty list, which reads *No
  sections contain a table.* with a *Clear* link.
- **No headings, no button.** It hides with the filter box. With headings but nothing to list, it
  is grayed.
- **Keyboard:** Tab from the filter box reaches it, Enter or Space opens it, arrows and Space work
  the list.

---

## Preferences

In the existing *OUTLINE* group, below *List headings*:

```text
OUTLINE
☑ Show the outline panel
  List headings   [ All levels       v ]

☑ Show what each section contains

   Callouts             Content
   ☑ ⛔ Caution          ☑ ◇  Diagrams
   ☑ ⚠  Warning          ☑ ▦  Tables
   ☐ ❗ Important        ☑ ▣  Images
   ☐ 💡 Tip              ☐ ▷  Video, audio and embeds
   ☐ ℹ  Note             ☐ ☑  Task lists
                         ☐ ∑  Math
                         ☐ {} Code blocks
                         ☐ ▸  Collapsible blocks
                         ☐ ¹  Footnotes
                         ☐ 💬 Comments
                         ☐ ❝  Quotations
                         ☐ ≡  Definition lists

   Icons appear at the right of each heading in the outline. They are
   read from the document as it is shown, and nothing is written into it.
```

- **The checklist is the key.** The icon beside each box is the one the outline draws, in the
  color it draws it.
- **The master switch grays the list without clearing it.** Off means the outline exactly as it
  is now, with no funnel button.
- **Changes apply at once,** like the rest of Preferences, with no new render: every kind is
  always collected, and the checklist only decides what is drawn.
- **View > Outline Icons** flips the master switch. No shortcut. The Alt-digit run is for views
  and panels, and this is neither.
- **It is a preference, not session state.** It travels with exported preferences and is put back
  by Restore Defaults. A name from a newer version that this one does not know is ignored.
- **An upgrade gets the first-run set.** The change is visible, touches no file, and is one click
  to undo; the release note says where.

No presets. The short list is already the preset, and *Custom* would need this same checklist
behind it.

---

## Accessibility

- **The row's spoken name carries its cues:** *Deployment, heading level 2, contains 1 Warning
  callout, 2 diagrams.* Today the row speaks as its text alone.
- **Nothing is mouse-only.** Icons do not take clicks, and the tooltip's content is in the spoken
  name.
- **Shape differs for every kind,** so color and fading are never the only signal. "Hidden below"
  is fading on screen and words in the tooltip and the spoken name.
- **Text size:** icons grow with the row's text, and the third-of-a-row limit is measured
  after that.

---

## How it meets the existing rules

| Rule | How the cues comply |
|:---|:---|
| The preview never changes the source | Nothing here writes. The outline is not the preview and gains no writing command |
| Read-only gates every writer | No writers. Cues and the filter work on a read-only document and under review |
| Screen and output | The outline is chrome. No cue reaches a print, export, Folio or copy |
| Offline by default | Read from the parse. No image is opened and no address is contacted to decide a cue |
| A theme file is the only copy of a document color | Callout colors are read from the theme, never restated. No new slots |
| Marqora's teal is not a theme color | The current row keeps its teal. The theme reaches only the callout icons |
| Nothing stored per document | Contents are worked out from the text each time and kept only in memory |
| Button standards | The funnel takes an existing tier's size. The plan says which |
| Screen text in American English | As written here |

The *Color themes* account in `docs/Architecture.md` needs a sentence when this lands: a theme's
callout colors are now read by one piece of chrome as well as by documents.

---

## What the code says about cost

Found while reading for this exploration. These are for the plan to build on, and the first is
the one that would go wrong quietly.

1. **Contents must not be a list on the heading record.** The outline skips rebuilding when its
   headings are equal to the ones shown. Records compare a list member by identity, so every
   render would look different, and the selection would drop and the panel flicker on each burst
   of typing. Keep section contents beside the headings, and update a row's icons in place, as
   folder panel rows already are.
2. **Line numbers are already part of that comparison,** so adding a line above a heading rebuilds
   the rows today. Richer rows make each rebuild dearer. Measure on the 113-heading test document
   before deciding whether to update lines in place as well.
3. **Section contents belong with the render,** in the rendering library beside the heading
   reader, with tests, and with no knowledge of icons. That keeps *what is here* apart from *what
   to show*, and leaves the command line able to report it later.
4. **The parser's types overlap.** A callout is a kind of quote, and a math block and a diagram
   are kinds of fenced code. Test for the particular one first. The Word export carries the same
   warning.
5. **One definition of a diagram.** The render and the Word export each hold their own list of
   diagram languages, today just `mermaid`. This would be a third. Make it one.
6. **HTML arrives as unparsed text.** Tables, images, media and `<details>` written as HTML need a
   tag scan. The media reader has one, and already knows which HTML is never drawn.
7. **A theme color looked up in code can answer for the wrong mode.** Callout icons must be
   recolored on a theme change and on a light/dark change, from the window's own mode.

Work, roughly: section contents with tests is small to medium; row icons with the width rule,
hidden sections and accessibility is medium; the filter is small to medium; Preferences is small;
choosing and drawing about seventeen icons that read at 12 pixels is easy to underestimate.

A sensible order, each step usable on its own: contents in the render; icons and tooltip for the
first-run set; Preferences and the remaining kinds; the filter.

---

## Release note to write when it lands

Not before the code does. Draft:

> **The outline shows what each section contains.** Small icons beside a heading mark sections
> with diagrams, tables, images, and Warning or Caution callouts. Point at a heading for the
> details, or use the new button beside the outline's filter box to list only the sections that
> have, say, a diagram. Preferences has more kinds to choose from, and a switch to turn the icons
> off.

---

## Later

Kept out on purpose, in roughly the order they would make sense:

1. **Things needing attention:** dead links, missing images, images without alt text, blocked web
   pictures, spelling. Marqora already finds these with line numbers, though a moment after the
   render. A different family, because they come and go as the author works and each follows its
   own switch. They would want a place of their own on the row, so that *has a picture* and *has
   a broken picture* are not mistaken for each other.
2. **Open review comments per section.** Held by the review session rather than the document. The
   *Comment* kind above covers only comments written in the text.
3. **Find matches per section,** while a search is active.
4. **Go To on the right-click menu:** each diagram, table and callout in the section by name and
   line. The keyboard-friendly answer if jumping to the item itself is wanted after all.
5. **Size:** words, reading time, or a small bar. Its value is comparison between rows, so it
   needs a column and has a different cost in width.
6. **Structure hints:** empty sections, duplicate headings, skipped levels, `TODO` words. Closer
   to opinion than fact.
7. **Contents in `marqora-cli outline --json`,** for a script that wants every section with a
   Warning.
8. **Cues in the folder panel.** The tree does not read files to decorate them, so this would
   change a promise.

---

## Still open

| # | Question | Leaning |
|:--|:---|:---|
| 1 | Content before the first heading has no row. Mark it somewhere? | No. A row that is not a heading would be new to the outline, and most such content is a logo or badges |
| 2 | Should the user be able to reorder icons, and so decide what falls into *+N*? | No. Caution and Warning are drawn first, so they never fall in behind anything else. Reconsider if people ask |
| 3 | Is seventeen kinds too long a checklist? | Possibly. If trimmed, cut from the bottom: definition lists, quotations, collapsible blocks |
| 4 | Should the edge-tab (slid-out) outline show cues as well? | Yes. It is the same panel, and there is no reason for it to say less |
| 5 | Should *Comments* be in the Content list or wait for review comments in *Later* 2? | Keep it. A document that came back from review is exactly when someone looks for comments |
| 6 | Are the icons legible at 12 pixels at 100% scaling, in both modes? | Unknown. Draw them on one sheet and look before building anything else |
