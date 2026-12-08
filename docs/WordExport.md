# Word export

`File > Export > Export to Word...` writes a `.docx` that Word treats as native: its own heading styles,
its own numbering, a navigation pane that works, an updatable contents field, and page setup of
the reader's choosing. The intent is not a screenshot of the preview in a Word wrapper — it is a
document that looks like somebody wrote it in Word, carrying everything the markdown said.

This document is the design, the traps, and enough of a running start to pick up testing in a
fresh session without re-deriving any of it.

---

## 1. The one rule it breaks

`docs/Architecture.md`, *Exporting*, states the rule the other exports follow:

> Both exports take the **rendered preview**, not a fresh render of the source.

That is why mermaid arrives as inline SVG in an HTML export, why math is already laid out, and
why code is already colored. **Word cannot follow it.** WordprocessingML is not HTML, so there is
nothing in a rendered fragment to carry across. The Word export parses the markdown again and
walks the Markdig AST.

The compromise is a **sidecar**. The AST supplies structure and text; the live preview supplies
only the three things a browser alone can produce:

| Artifact | Where it already is in the preview HTML | Used for |
| --- | --- | --- |
| mermaid hash | `<pre class="mermaid" data-mq-diagram="1189641">` | asking the shell for a PNG |
| KaTeX MathML | `<span class="katex-mathml"><math>…` | converting to OMML |
| highlight.js tokens | `<code class="language-x hljs"><span class="hljs-keyword">…` | code colors |

All three arrive inside the markup `IDocumentRenderer.RenderAsync()` returns — the same markup
the HTML export uses, drawn since WP-M2-07 by a browser of the export's own rather than the
preview (§7). **Nothing in `webshell/` was changed for this feature**, and nothing needs to be.

Two consequences worth knowing when testing:

- **A Word export never fails because a render did not answer.** The preview has no part in it
  now (§7), and HTML export, which still takes the preview, refuses with *"The preview has not
  finished rendering yet"*. Word degrades instead — code loses its colors, math
  falls back to TeX source, a diagram falls back to its source as a code block — and a document
  always comes out.
- **The visual target is the paper spec, shared with the PDF.** Faces, sizes, weights, line
  height and spacing come from `PaperSpec` and `PaperFaces` in Domain (`docs/Paper-Design.md`),
  which the print stylesheet reads too — Segoe UI and Cascadia Mono, the preview's heading scale,
  11 pt body at 1.4 lines. Word's built-in styles are still the containers. This replaced
  "Word-idiomatic, not a twin of the PDF" (Aptos, Word's heading scale) on 2026-10-07; see
  `docs/Export-Alignment-Plan.md`, D1. Comparing an export against a PDF still is not a pixel
  check: two layout engines break lines and pages in different places.

---

## 2. Where the code lives

`src/PaulTechGuy.MQ.Docx/` — `net10.0`, no WebView, no UI. About 6,600 lines.

| File | Lines | What it owns |
| --- | --- | --- |
| `BlockRenderer.cs` | 1034 | the Markdig block walk — headings, paragraphs, lists, quotes, callouts, code, tables, diagrams, footnotes |
| `DocxStyles.cs` | 898 | `styles.xml`: docDefaults, latent styles, every built-in and Marqora style |
| `MathmlToOmml.cs` | 767 | MathML to OMML, with TeX source as the fallback |
| `NumberingPlan.cs` | 563 | `numbering.xml`: one instance per markdown list, plus the heading multilevel definition |
| `InlineRenderer.cs` | 463 | the inline walk — emphasis, code, links, marks, sub/sup, task boxes |
| `DocxExporter.cs` | 346 | `IDocxExporter`; parses, pre-fetches diagrams, writes the parts in order, builds `sectPr` |
| `DocxImages.cs` | 444 | relationships, `Drawing`/`inline`/`pic`, EMU sizing, part dedupe |
| `PreviewHarvest.cs` | 302 | the scanner over rendered HTML; keys everything on `data-src-line` |
| `DocxFurniture.cs` | 293 | header, footer, title page, contents field, section breaks |
| `DocxTables.cs` | 246 | table properties, grid widths, alignment |
| `InlineHtml.cs` | 225 | raw `<kbd>`, `<sub>`, `<br>` and friends, built from the AST |
| `DocxFootnotes.cs` | 181 | `FootnotesPart` and the mandatory separator notes |
| `RunFormat.cs` | 187 | the formatting a run accumulates down the inline tree; owns `w:rPr` child order, and refuses the lot for a heading |
| `DocxFrontMatter.cs` | 119 | the YAML keys Word has somewhere to put, plus `version` |
| `HighlightPalette.cs` | 132 | hljs class to color theme syntax slot, the same groups as `syntax.css` |
| `DocxColors.cs` | 97 | the color theme's light palette as Word RGB; every style and run color is read from it |
| `BookmarkTable.cs` | 112 | heading bookmarks and internal anchor links |
| `Measure.cs` | 88 | twips, EMU, usable width and height |
| `DocxTheme.cs` | 96 | `theme1.xml`; accent 1 and the hyperlink take the theme's link color, accents 2 to 6 its callout bars |
| `DocxSettings.cs` | 84 | `settings.xml`, including `updateFields` |
| `XmlSafeText.cs` | 83 | strips what XML cannot carry |
| `StyleIds.cs` | 72 | every style id in one place |
| `ExportReport.cs` | 103 | what could not be carried across, each with the line it was on |
| `Resources/theme1.xml` | — | the stock Office theme, patched at write time |

Contract and wiring:

- `src/PaulTechGuy.MQ.Abstractions/Ui/IDocxExporter.cs` — the interface, beside `IHtmlExporter`.
- `DocxServiceCollectionExtensions.AddMarqoraDocx()` — singleton, because it holds an immutable
  Markdig pipeline.
- `src/PaulTechGuy.MQ.App/Program.cs` — registered at the composition root.
- `src/PaulTechGuy.MQ.Rendering/MarqoraMarkdownPipeline.cs` — the **shared** Markdig builder.
  `Docx` references `Rendering` for it; that is the documented layering exemption in
  `docs/Architecture.md`. Without it the two parses drift and a new Markdig extension silently
  stops reaching Word.

---

## 3. End to end

```
MainViewModel.ExportWordCommand
  -> WriteWordExportAsync()                          MainViewModel.cs
     -> IExportDialogService.RequestDocxSetupAsync()
        -> WordExportDialog                          returns ExportChoice<DocxExportSetup>
     -> _settings.Update(s => s.WithLayout(layout) with { DocxSetup = setup })   saved on accept, not on success
     -> IFileDialogService.PickExportFileAsync()
     -> ExportRenderHost.GetAsync()                  the export's own headless browser (§7)
     -> WordExportJob.RunAsync(renderer, ...)        Exporting
        -> IDocumentRenderer.RenderAsync()           may be empty; never fatal
        -> Task.Run(() => IDocxExporter.WriteAsync(...))       off the UI thread
     -> AnnounceExport(path) + IExportReportService.Show(...)   the report window
```

`WriteAsync` takes: output path, title, markdown, `DocxExportSetup`, `ExportLayout`, `HeadingNumbering`, the
source document path (for relative images), the rendered preview HTML, and a
`Func<string, Task<byte[]?>>` that turns a diagram hash into PNG bytes.

It returns `IReadOnlyList<DocxExportIssue>` — everything that could not be carried across, each
with the line it was on, which the view model hands to the report window. **An export with a hole
in it is otherwise discovered by whoever opens the document, somewhere else, with no way to know
what happened.** See §10 for the window.

### Part write order, and why it is that order

1. **Theme** — the styles reference it for every color and face, and a reference into a part that
   is not there resolves to nothing.
2. **Heading numbering planned** *(before styles)* — the heading styles have to name the numbering
   instance they belong to. That link is what makes Word renumber after an insert.
3. **Styles**
4. **Settings** — written before the body, and has to know whether there will be footnotes so it
   can name the separator notes.
5. **Numbering** — only when there is something to number. An empty numbering part is one more
   thing for Word to object to.
6. **Body**: cover page → section break → contents → section break → document
7. **Final `sectPr`** on the body itself
8. **Package properties** from front matter

Diagrams are fetched **before** the walk, concurrently. The walk is synchronous, and the bridge
allows 20 seconds per diagram — a dozen diagrams one at a time is four minutes.

---

## 4. Page setup and sections

### Margins

`PageMargin` and `PageMargins` live in `src/PaulTechGuy.MQ.Domain/PdfPageSetup.cs` and are
**shared with the PDF export**. Word's presets, Word's measurements:

| Preset | Top/bottom | Sides |
| --- | --- | --- |
| Normal | 1" | 1" |
| Narrow | 0.5" | 0.5" |
| Moderate | 1" | 0.75" |
| Wide | 1" | **2"** |
| None | 0 | 0 |

`PageMargins.Labels` holds the dialog text **beside the numbers**, because a label states the
measurements and a label kept anywhere else is a second copy waiting to disagree. All four combos
— Word dialog, PDF dialog, and both preferences rows — read that one list.

> **Migration hazard.** These enums were once two, sharing four member names and agreeing on no
> measurement. A `settings.json` written by an older build can carry `"margin": "Wide"` meaning
> *1 inch all round*, which now means *2 inches at the sides*. Both `pdfSetup.margin` and
> `docxSetup.margin` are affected. If margins look absurd, read
> `%LOCALAPPDATA%\PaulTechGuy\Marqora\settings.json` first — a rebuild does not change a saved
> preference.

A4 is **11906 × 16838 twips** from the 210 × 297 mm definition, not `8.27 × 1440`. Multiplying
the inch figure gives 11908.8, which Word shows as *Custom size*.

### Sections

A document with both extras switched on comes out as three Word sections:

| Section | Header / footer | Page numbers |
| --- | --- | --- |
| Title page | none referenced | none |
| Contents | title header, number footer | `i, ii, iii`, restarts at 1 |
| Body | same header and footer | `1, 2, 3`, restarts at 1 |

Sections follow content: cover only gives two, contents only gives two, neither gives one.

- A section break is the section's properties riding in the **paragraph mark that closes it**; the
  last section's ride on the body. `DocxFurniture.SectionBreak()` builds the carrier.
- A next-page break starts a new page by itself. The explicit `<w:br w:type="page"/>` that used to
  end the title page and the contents would now leave a blank sheet.
- There is **no `titlePg`**. That flag suppressed the header on the first page of a section and
  was how the cover used to avoid carrying one; a cover with a section of its own simply
  references neither header nor footer.
- The footer is a bare `PAGE` field — no "Page", no total. Word answers `PAGE` relative to
  whichever section the page sits in and formats it with that section's own numbering, so one
  footer part serves both numbered sections.

### Contents field

The range follows the numbering this document is being exported with, so the contents begin at
the first numbered section. That is the preference for almost every document, but a reader can
stand one document down with *View, Heading Numbers* — see *Heading numbers are per document*
in `Architecture.md` — and an export of that document carries no numbers and no numbered range:

| `HeadingNumbering` | Field range |
| --- | --- |
| `FromHeading1` | `\o "1-3"` |
| `FromHeading2` | `\o "2-4"` |
| `FromHeading3` | `\o "3-5"` |
| `Off` | `\o "2-4"` |

The "Contents" heading itself uses Word's built-in **TOC Heading** style — based on Heading 1 so
it looks like one, `outlineLvl` 9 so it appears in neither the contents nor the navigation pane.
It also sets `numId 0` **whenever headings are numbered**, because a style based on Heading 1
inherits its numbering instance. Heading 1 is in the heading list in every numbered mode — as a
number when numbering starts there, and otherwise as an unnumbered level that restarts the count
beneath it — so "Contents" would otherwise become section 1, or silently restart the count.

The heading list itself is one level per heading, level *n* being Heading *n + 1* whatever the
start. Levels above the start have `numFmt none`, an empty `lvlText` and `suff nothing`: they
print nothing and restart everything beneath them, which is the rule documented on
`HeadingNumbering` and what the preview does — each `#` chapter numbers its `##` sections from 1.
A skipped level differs on purpose: the preview drops the missing zero (`9.1`), Word's pattern
cannot (`9.0.1`).

#### A heading is written plain, and the contents page is why

Word does not build a contents entry out of the heading's text alone. It copies the heading's
**direct** character formatting with it, and direct formatting beats the `TOC1`..`TOC3` style
that sets the face and size of the line. A heading holding `` `--check` `` or `**care**`
therefore put a shaded monospaced word, or a bold one, in the middle of an otherwise ordinary
contents line — and no switch on the field turns that off. The `TOC1..3` styles fix the line;
they cannot reach inside it.

So `WriteHeading` walks the inlines with `new RunFormat { Plain = true }`, and `RunFormat.Build`
returns no properties for a plain run. The text is untouched and the heading style dresses it,
which is what a heading in Word is anyway.

**The cost is real and it is stated here rather than hidden:** emphasis, inline code, a
highlight, sub/superscript or a color *inside a heading* is dropped from the body too, not only
from the contents. It is the one place the export knowingly drops formatting the markdown asked
for. A link inside a heading still links — only the blue underline goes.

The alternative was a `TC` field per heading holding the text the contents should show. It is
rejected for the same reason heading numbers are Word's own rather than written out: that text
is a copy, right when the file is written and wrong from the first time somebody renames a
heading in Word. A contents built from `TC` fields loses the heading numbers as well.

### Title page

Read from the front matter, the same cover the paged PDF draws (`docs/Export-Alignment-Plan.md`,
P4). A line the front matter does not answer is **left out**. It was a template once — every line
present, the unanswered ones the word itself in gray — so the author would learn there was
somewhere to put a version number; but a gray "Author" reached paper looking like a mistake that
nobody handed the printout could fix.

```
                       (a third of the way down the text column)
Title                  Word's Title style      front matter `title`, else the document name
Sub-Title              Word's Subtitle style   front matter `subject` / `description`
                       (two lines, 560 twips)
Date                   Normal, tight block     front matter `date`, else today, written out
Version                                        front matter `version` / `revision`
Author                                         front matter `author`
```

- Flush left, one third down the **text column** (not the paper), so it lands in the same place
  whatever the margins are.
- Unanswered lines are left out. The title and the date always have an answer, so the block
  always starts on a line that is there.
- The date fills itself in as e.g. `September 11, 2026`. **Not** a Word `DATE` field: a report
  that is filed and read a year later should say when it was written, not claim to be current.
- `version` is the one front-matter key that exists purely for this page — Word has no property
  slot for it.

---

## 5. Styles

Word's built-in style **IDs** where they exist (`Heading1`..`Heading6`, `Title`, `Subtitle`,
`Quote`, `Caption`, `ListParagraph`, `Hyperlink`, `FootnoteText`, `Header`, `Footer`,
`TOC1`..`TOC3`, `TOCHeading`), and `Marqora*` ids only for what Word has no equivalent of.

Latent styles are declared by built-in **name** (`"heading 1"`, `"toc 1"`, `"TOC Heading"`), not
by styleId. Getting that wrong makes the style vanish from Word's gallery.

| Style | Notes |
| --- | --- |
| docDefaults | `After="160"` (8pt), `Line="278"` — Word's own paragraph spacing |
| `Heading1..6` | theme fonts, the color theme's own color per level as a plain value (no `themeColor`, which would outrank it), a rule under level 2, `numPr` when numbering is on |
| `TOC1..3` | ordinary body text with an indent per level. Without these the contents wear the formatting of the headings they came from — bold, heading face, a different size every line |
| `TOCHeading` | see above |
| `MarqoraCode` | shading and border from the theme's code-block slots, on all four sides at **8pt space**, `Before/After 160`, `ContextualSpacing`, mono, `NoProof`, **not bold** |
| `MarqoraCodeChar` | inline code, regular weight, as in the PDF (`PaperSpec.CodeInline`). It was bold once, on purpose - a word of code in a sentence holding its own against the prose - and gave way so the two exports match; the face and the tinted background still mark it out |
| `MarqoraCallout{Kind}` | left bar in the kind's bar color, plus **top and bottom borders in the fill color** |
| `MarqoraCallout{Kind}Title` | bold, in the kind's title color, `Before 0 / After 0` |
| `MarqoraTable` | header fill, ink and rule, and a stripe on every other body row, all from the theme; `tblW pct 5000` + `tblLayout autofit` = Word's *AutoFit to Window* |
| `ListParagraph` | **no indent of its own** — the indent comes from the numbering level or from direct formatting, never from two places |

Colors come from the color theme the preview is showing, in its light palette, by way of
`Docx/DocxColors.cs` - the same JSON the preview reads, so there is nothing to drift. They are
written as plain colors, not theme references: in OOXML `themeColor` outranks `val`, and a
theme has more colors than Word's scheme has slots. `DocxTheme` sets the scheme's accents and
hyperlink from the theme so Word's own galleries start from it.

### Shading stops at borders

The rule behind two separate fixes, and the first thing to reach for when a panel looks wrong:

> **Word fills a shaded paragraph out to its borders, and where there is no border to stop at, on
> through the paragraph's own spacing.**

A code fence is bordered on four sides, so its `After` spacing falls outside the box and reads as
a clean gap. A callout edged only on the left swallowed whatever gap was set beneath it — the
prose after it began hard against the panel. The callout now carries **top and bottom borders
drawn in its own fill color**: invisible as lines, and there purely to give the shading somewhere
to end. Their `Space` supplies the padding inside the panel.

> **And the fill reaches left of the text only as far as the *right* border's space.**

Not the left's. A callout edged on the left, top and bottom but not the right had its fill start
just short of the text, so the bar's 8pt gap showed as a white strip between the bar and the
panel. Found by rendering variants through Word itself; nothing in the format says so. The
callout now also has a **right edge in its fill color with the bar's 8pt space**, and its right
indent grows by the same 8pt (144 to 304 twips) so the panel ends where it did. A code fence,
bordered on four sides with equal space, never showed it.

**Quotes take the same edge when the theme fills them** (every theme but Default). The style's
right edge has the bar's 8pt and a 160-twip right indent; a list item inside a quote, whose bar
gap widens to keep the bar on the quote's line, takes a right edge and indent as wide as its gap.
With no fill there is no gap to close, and nothing is written. The thin white lines between the
items of a list inside a filled quote are older than this and still there: each item is its own
border box to Word.

---

## 6. Numbering

**One `numId` per markdown list.** Two lists sharing an instance are, to Word, *one list
interrupted* — the second continues 4, 5, 6. The `abstractNum` is shared; every markdown list gets
its own `w:num`. This is the single most likely defect in the feature.

**And every `w:num` restarts itself.** A separate instance is not enough: Word keeps the running
count per *abstract* definition, so a second instance of a shared definition carries on where the
first stopped. Each instance therefore writes a `w:lvlOverride`/`w:startOverride` for every level,
`1` included. Every level, not only the first, because a list opening with a task item has no
numbered paragraph at level 0 to restart the levels beneath it. Without this the fixture's
"Ordered lists" printed 17, 18, 19 — see `docs/WordVsPdf-Comparison.md` §3.2.

**Heading numbering is real.** A multilevel definition is linked to the heading styles with
`w:pStyle` inside `w:lvl` — Word's *Multilevel List → link to Heading styles*. Numbers written as
text are right when the file is written and wrong from the first edit. Levels are fed from
`document.Descendants<HeadingBlock>()`, exactly as `HeadingNumberPass` does, so headings inside
callouts and list items count the same way they do on screen.

**Indent is 360 twips per level** (`NumberingPlan.IndentPerLevel`), a quarter inch. Word's own
step is 720, which put every list visibly further in than the same list in a PDF; the preview
indents `1.6em`.

**Task items are decided per item, not per list.** A blank line between items does not start a
second list, so

```
- Fruit
  - Apple
- Vegetables

- [x] Ship it
```

is **one** list of four items, two of them ticked. Asking the *list* whether it was a task list
answered yes and stripped the markers off `Fruit` and `Vegetables`, flattened `Apple` up to their
level, and did the same to every list nested below. `NumberingPlan.IsTaskItem(ListItemBlock)` asks
the item. A ticked item hangs its box where a bullet would sit; its plain siblings keep theirs.

---

## 7. The preview harvest

### Where the rendered HTML comes from

Not from the preview, since WP-M2-07 (`docs/CLI-Implementation-Plan.md`, CLI-ARC-07). The export
asks `ExportRenderHost` (App/Services) for a renderer: a `HeadlessRenderHost`, the one marqora-cli
renders with, started on the first Word export of a session and kept until shutdown. It loads the
same shell in a WebView2 with its own data folder (`WebView2-Render`, beside the preview's) and a
message-only window, so it is never on screen and never takes focus. `WordExportJob` (Exporting)
then asks it, through `IDocumentRenderer`, for:

- the finished markup, rendered from the exact text being exported, numbered as the tab is and
  drawn in the export theme;
- each diagram's PNG and light SVG, and a picture of any equation Word cannot write.

The reader's preview preferences go with it (`ShellPreferences`, the same message the preview is
sent), so separated diagram labels and the rest are as on screen.

Before, all of this came from the live preview, which answers for whatever it is showing: a
preview mid-re-render, or one on another tab a moment ago, cost the .docx its diagrams, equations
and code colors. Now the file is the same whether the preview is busy, idle or elsewhere, and the
same as the CLI's. What it costs is the first export's start of that browser, about a second;
later exports reuse it.

If the browser cannot be started, the export logs why and falls back to the preview, as before.
`WordExportJob` hands the exporter's picture requests back to the thread the job started on, the
UI thread, where both renderers live.

### The harvest

`PreviewHarvest.From(renderedPreviewHtml)` scans the string once and keys everything on
**`data-src-line`**, which `SourceLineExtension` stamps on every block and which is the same
number `block.Line` gives on the AST side.

Matching by ordinal position breaks silently on four constructs this app already supports:

| Desync | Why |
| --- | --- |
| `$$…$$` | `MathBlock` **is a** `FencedCodeBlock`, so it counts on the AST side; it renders as `<div class="math">`, so it does not count on the HTML side |
| ` ```nomnoml ` | registered by `DiagramExtension`; renders as `<div class="nomnoml">`, in neither HTML sequence but a `FencedCodeBlock` in the AST |
| code in a footnote | Markdig **relocates** footnote definitions to a `FootnoteGroup` at the end |
| raw `<pre><code>` | passes through with no AST `CodeBlock` behind it |

Inline math is the one exception to line keying — `SourceLineExtension` stamps blocks only — so a
`MathInline` keys on *containing-block line + ordinal within that block*.

**Then every artifact is guarded on content.** The export renderer renders the text being
exported, so the two now agree; but the preview it falls back to shows whatever it last painted,
and `emitTextChange` is debounced 160 ms. Edit inside a fence and the line keys still resolve
while the harvested runs carry the old text. So:
code token text is compared against the AST block's text, and KaTeX's own
`<annotation encoding="application/x-tex">` is compared against the AST's TeX source. On any
difference the AST wins and the artifact is dropped.

Harvest **every** `pre > code`, highlighted or not: `highlightOne` returns without adding `.hljs`
when the language is unknown, and indented code blocks are never candidates for highlighting at
all. Filtering on `.hljs` loses blocks that are legitimately uncolored.

---

## 8. Math

MathML to OMML in `MathmlToOmml.cs`. The fallback is the **TeX source** in the inline-code
character style inside `\( … \)` — copy-pasteable into Word's own equation editor — not a PNG.
KaTeX's visible output is HTML spans, not SVG, so the diagram rasterizer cannot help.

`ExportReport.UnsupportedMath` names the element that could not be mapped, so a gap is
discoverable rather than silent. **One unmapped element costs the whole equation**, not the part
it sits in — `Node` throws, `Convert` declines, and the equation becomes TeX source. So a
single line in the export dialog can be six equations in the document, and a wrapper that means
nothing is worth stepping past rather than declining.

**Opened or converted — the sharpest edge in the file.** `ContentsAs<T>` builds an argument from
what is *inside* an element; `NodeAs<T>` builds one from the element *itself*. A container — a
matrix cell, a phantom's body — takes the first; a numerator, a base, a superscript takes the
second. They were once called `Argument` and `ArgumentOf`, which reads as the opposite of what
they do, and a matrix cell was handed to the wrong one: the converter was asked to turn an
`mtd` into OMML, nothing does, and **every matrix, aligned system and set of cases in the app's
own test document had always declined to its TeX source.** Nothing caught it because no test
covered a table. The first one that did also found the `m:mc` the schema had never accepted.

**Transparent wrappers.** `mrow`, `mstyle`, `semantics` and `mpadded` contribute their contents
and nothing else. `mpadded` is on that list for the same reason `mspace` is dropped: it says how
much room to leave or how far to shift, never what the expression means, and OMML spaces itself.
It is what KaTeX reaches for on `\raisebox`, `\smash` and the overlaps an mhchem reaction is
built from — so before it was stepped past, one padded arrow sent every `\ce{}` in the document
to its TeX source and reported `mpadded` once for the lot.

**N-ary operators.** MathML does not group an integrand with its integral: KaTeX writes
`\int_0^\infty e^{-x^2}\,dx` as a sub-superscripted operator followed by six unrelated siblings.
Built straight across, the `m:nary` gets an empty `m:e` — **and Word draws an empty argument as a
small dotted rectangle**. `Children()` now fills the base from the siblings that follow, stopping
at whichever comes first:

- **a differential** — `d` followed by an identifier — which ends it *and belongs to it*, and is
  what keeps `\int f\,dx + C` from swallowing the constant of integration;
- **a relation** from the `Relations` set (`=`, `≠`, `≤`, `→`, `∈`, …), which ends it and does
  *not* belong to it;
- otherwise the end of the row, which is what a bare `\sum a_i` wants.

Useful KaTeX facts: `throwOnError: false` means a malformed equation yields a `katex-error` span
with **no** `katex-mathml` child (keyed on the line, one typo costs that equation only); fences
arrive as paired `<mo stretchy="true">` inside an `<mrow>` rather than `<mfenced>`; an `<mi>` of
more than one character is upright even without `mathvariant`.

---

## 9. Traps

### WordprocessingML is schema-*sequenced*

`Append` enforces nothing. Word answers a wrong order with *"Word found unreadable content"* and
names nothing. The ones that actually caught us:

- `w:pPr` — `pBdr`/`shd` **before** `spacing`/`ind`; `numPr` before `ind`; `ind` before
  `contextualSpacing`; `jc` **after** them; `outlineLvl` near the end.
- `w:rPr` — `rStyle` first, then the toggles, then `color` **before** `sz`; `vertAlign` near the end.
- `w:lvl` — `lvlJc` comes **after** `lvlText`, the opposite of the natural guess.
- `w:numbering` — **all** `abstractNum` before **all** `num`.
- `w:styles` — `docDefaults`, then `latentStyles`, then the styles.
- `w:trPr` — `cantSplit` before `tblHeader`.
- `w:sectPr` — references, then `type`, `pgSz`, `pgMar`, then `pgNumType`.
- `w:settings` — `footnotePr` before `updateFields`.

`new OpenXmlValidator(FileFormatVersions.Office2019).Validate(doc).ShouldBeEmpty()` catches all of
it and is the highest-value assertion in the project. `ExportedDocument.ValidationErrors()` wraps it.

### Word merges adjacent identical borders

Consecutive paragraphs carrying **identical** `pBdr` are drawn as one frame. That is deliberate —
it is what makes the many paragraphs of one fence read as a single box, and the callouts rely on
it too — but Word cannot tell where one fence ends and the next begins. Two fences back to back
(the shape the cheatsheet uses to show a fence inside a fence) welded into one box with no edge
between them and no air above the second. `WriteCode` now writes a **one-point-high empty
paragraph** after every fence to break the group, the same way an empty paragraph is written after
every table.

### Other silent repairs

A `w:tc` with no `w:p`; two `w:tbl` with nothing between them; a duplicated
`w:bookmarkStart/@w:id`; a `wp:docPr/@id` that is `0` or repeated; a `ThemePart` without a
complete `a:fmtScheme`; a `FootnotesPart` without the separator notes at ids −1 and 0.

### Markdig dispatch order

Verified against `Markdig.dll` 1.3.2 by reflection:

```
AlertBlock            -> Markdig.Syntax.QuoteBlock
MathBlock             -> Markdig.Syntax.FencedCodeBlock
YamlFrontMatterBlock  -> Markdig.Syntax.CodeBlock
```

Match the subclass **first** or every callout renders as a block quote and every display equation
as a code block. Both are silent.

`FootnoteGroup` must be **walked, not skipped** — Markdig *relocates* definitions into it rather
than copying them, so skipping it drops every footnote body. What to skip is `YamlFrontMatterBlock`
(consumed into package properties) and `LinkReferenceDefinitionGroup`.

### Other

- `xml:space="preserve"` on **every** `w:t`, unconditionally. Without it ` and ` loses both spaces
  and the words run together.
- `w:noProof` on code runs, or Word squiggles every identifier in the file.
- Open XML SDK 3.x: `Close()` is gone (dispose writes the file); `ImagePartType` is a static class
  of `PartTypeInfo` fields, not an enum; relationship ids are **per part**, so an image used in
  both the body and a footer needs `footerPart.AddPart(imagePart)` and that part's own id.
- `w:space` on a border is a whole number of **points**, 0–31. There is nothing between 8 and 9.

---

## 10. Settings and UI surface

| Piece | Where |
| --- | --- |
| Menu item | `Views/MainWindow.xaml`, Tools menu, after Export to HTML |
| Context menu | `Views/MainWindow.ContextMenus.cs`, preview right-click |
| Dialog | `Views/WordExportDialog.cs` — paper, orientation, margins, and the three `ExportLayout` checkboxes from `Views/LayoutFields.cs`, shared with the PDF dialog |
| Report | `Views/ExportReportWindow.cs`, shown through `IExportReportService` |
| Preferences | `Views/PreferencesWindow.cs`, *Export & Print* page, WORD section; the three boxes in WORD AND PDF |
| Settings | `AppSettings.DocxSetup`, with `[JsonIgnore] DocxDefaults => DocxSetup ?? DocxExportSetup.SeededFrom(PdfDefaults)`; the boxes in `AppSettings.Layout`, read through `LayoutDefaults` (which falls back to the keys an older file wrote on the Word setup) and written through `WithLayout` |
| Report placement | `AppSettings.ExportReportWindow` / `ExportReportPlacement` |

### The report

`WriteAsync` returns `IReadOnlyList<DocxExportIssue>` — a line, a problem and the thing it
happened to, in document order, **one row per place**. It used to return sentences, which a
`ContentDialog` showed ten of and then stopped.

Three things changed together, and they are one thing: a list of what is missing from a document
is a task list, not a message.

- **It is a window** (`PaletteWindow`, modeless like everything else), so it stays up while the
  reader fixes the document behind it, and it scrolls rather than stopping at ten.
- **Every row carries its line**, counted from one. `DocxExportIssue.Line` converts from
  Markdig's zero-based count once, where the issue is recorded. `IPreviewHost.SelectRangeAsync`
  counts from zero again, so `MainViewModel.GoToExportedLine` subtracts one at that boundary —
  the two conversions are deliberate and each is the only one in its direction.
- **Picking a row goes there**, and lands the line at the **top** of the source pane rather than
  the middle. `SelectRangeAsync` grew a `revealAtTop` flag for it: a Find All match is read with
  its context and stays centered, while an export issue is a starting point and what the reader
  needs is everything below it — the same argument the outline already makes for a heading.
  Which is also why an edit underneath the report matters: see *Nothing in the app is modal* in
  `docs/Architecture.md` for what it does about that.

Deduplication is per `(line, problem, item)`, not per sentence. Three copies of one picture are
three things to fix in three places; collapsing them to one line would hide two of them. The old
rule — "twenty equations using one unmapped construct is one thing wrong" — was right for a
sentence in a dialog and wrong the moment a row became somewhere to go.

Copy to clipboard writes the whole report as aligned plain text, with the document, the `.docx`
it was written to and the time at the top, because the place it gets pasted has none of that.

`DocxExportSetup` lives in Domain. Properties are `{ get; set; }` and **never `init`** — the JSON
source generator turns init-only properties into constructor parameters and assigns every one, so
a key absent from an older settings file would arrive as default and silently wipe the initializer.

Every computed property carries `[JsonIgnore]`, or it is serialized into `settings.json` and then
read back as if it were a stored preference.

`SeededFrom` carries paper and orientation but **not the margin** — a document meant to be edited
and one meant to be printed want different margins often enough that inheriting the answer is a
worse guess than starting from Word's default. That is now a decision rather than a units mismatch.

Defaults: header and footer **on** (a shareable Word file without page numbers is the surprising
outcome); contents and title page **off** (both insert visible content the markdown did not ask
for); heading bookmarks always on (invisible, and what makes Word's navigation pane work).

---

## 11. Testing

### Commands

```powershell
# gates - all three are idempotent and have a -Check CI form
pwsh ./build/Add-FileHeaders.ps1 -Check
pwsh ./build/Set-AmericanSpelling.ps1 -Check
pwsh ./build/Test-ButtonStandards.ps1 -Check

# the fast loop while iterating on the exporter
dotnet test tests/PaulTechGuy.MQ.Docx.Tests/PaulTechGuy.MQ.Docx.Tests.csproj -c Debug

# the math corpus - after changing the fixture document's math, or taking a new KaTeX
node build/Update-MathCorpus.js
node build/Update-MathCorpus.js --check

# the full check before calling anything done
dotnet build PaulTechGuy.MQ.slnx --no-incremental -c Debug
dotnet test PaulTechGuy.MQ.slnx --no-build -c Debug
```

> `dotnet test --no-build` will happily run **stale binaries** if the build failed. Use
> `--no-incremental` when a result surprises you.

> A `webshell/` edit only reaches the output tree you actually build, and Release is run from
> Visual Studio. A preview fix needs the Release rebuild before it is visible.

### The test helper

`tests/PaulTechGuy.MQ.Docx.Tests/ExportedDocument.cs` is how to iterate quickly:

```csharp
using var exported = await ExportedDocument.FromAsync(
    markdown,                       // required
    setup: null,                    // DocxExportSetup, defaults to DocxExportSetup.Default
    // ...                          // or FromAsync(markdown, new ExportLayout { ... }, ...)
    headingNumbering: HeadingNumbering.Off,
    renderedPreviewHtml: null,      // the sidecar; null exercises the degraded path
    sourceDocumentPath: null,       // for relative images
    diagramPng: null);              // Func<string, Task<byte[]?>>

exported.DocumentXml();             // word/document.xml
exported.StylesXml();               // word/styles.xml
exported.NumberingXml();            // word/numbering.xml
exported.FootnotesXml();
exported.FootnotesText();
exported.PlainText();               // body text, for "is it in there at all"
exported.ValidationErrors();        // OpenXmlValidator, Office2019
exported.Skipped;                   // the report the dialog shows
exported.Path;                      // open it in Word if you need to look
```

`MathTests.Display(mathml, tex)` and `Paragraph(line, html)` build the preview-HTML fixtures.

### What each file covers

| File | Facts |
| --- | --- |
| `FurnitureTests.cs` | 22 — header, footer, contents field and range, sections, title page, package properties |
| `MathCorpusTests.cs` | 3 — every display equation in `docs/UltimateMarkdownContent.md`, against real KaTeX output |
| `MathTests.cs` | 19 — OMML shapes, n-ary, matrices, fences, transparent wrappers, fallback |
| `BlockTests.cs` | 14 — headings, paragraphs, quotes, rules, code |
| `ListTests.cs` | 13 — instances, levels, task items, tight vs loose, indent |
| `InlineTests.cs` | 13 — emphasis, links, marks, sub/sup |
| `InlineHtmlTests.cs` | 13 — `<kbd>`, `<br>`, `<sub>`, and what is dropped |
| `CalloutAndNoteTests.cs` | 12 — the five callouts, definition lists, footnotes |
| `AwkwardDocumentTests.cs` | 12 — the third fixture: grid tables, custom containers, nomnoml, raw HTML, a heading inside a callout, code inside a footnote |
| `TableTests.cs` | 11 — pipe and grid, widths, alignment, header repeat |
| `PreviewHarvestTests.cs` | 11 — line keying, staleness guards, diagram sizing |
| `AppearanceTests.cs` | 11 — margins, TOC styles, plain headings, code spacing, fence seams |
| `ImageTests.cs` | 16 — EMU sizing, dedupe, data URIs, line numbers, missing and remote images |
| `PageSetupTests.cs` | 6 — paper, orientation, twips |

**195 tests in the Docx project; 11 test projects pass overall.**

### Corpus

- `src/PaulTechGuy.MQ.App/Assets/Welcome to Marqora.md`
- `webshell/cheatsheet.md`

Between them: all five callouts, task lists, footnotes, abbreviations, definition lists, mermaid,
math, every emphasis extra, nested fences. Neither has a **grid table** or a **custom container** —
`grep -c '^+-'` and `grep -c '^:::'` both return 0 — which is why `AwkwardDocumentTests` exists.

### The check unit tests cannot give you

Every `.docx` must open with **no "Word found unreadable content" prompt**. Word repairs a great
deal silently and says nothing. Open the corpus files by hand once per session.

For the PDF comparison: export both, print the `.docx` to *Microsoft Print to PDF* at the same
paper and margins, and judge **content and structure** — every heading present and numbered
identically, every table with the same rows and alignment, lists nested to the same depth, every
diagram and equation present, footnotes pointing at the right references, nothing duplicated or
silently dropped. Pixel differences are expected and are not defects.

---

## 12. Fixed already — do not re-report

Everything below was found and fixed during the first testing session. Listed so a fresh session
does not spend time re-finding them, and so a regression is recognizable.

| Area | Was | Now |
| --- | --- | --- |
| Heading numbers | literal text; Word would not renumber | real multilevel numbering linked to heading styles |
| Contents entries | wore the formatting of their headings | `TOC1..3` styles, ordinary body text |
| Contents entries, the half the styles cannot reach | a heading's own `**bold**` and `` `code` `` were copied into the entry | headings are written with no direct character formatting at all — *A heading is written plain* in §4 |
| Contents listing itself | "Contents" was `Heading1`, inside the field range | `TOCHeading`, `outlineLvl` 9 |
| Contents listing the title | range fixed at `1-3` | range follows `HeadingNumbering` |
| Margins | Normal meant 0.5" (the PDF's meaning) | Word's 1"; PDF unified onto the same enum |
| Margin labels | `"Wide (1 in, 2 sides)"` — reads as *1 inch on 2 sides* | `"Wide - 1 in top, 2 in sides"`, one shared list |
| Footer | left-aligned, `Page X of Y` on `NUMPAGES` | right-aligned, bare `PAGE` field |
| Code blocks | bold; no gap beneath | not bold; `After 160` outside the border |
| Adjacent fences | welded into one gray box | one-point seam paragraph after every fence |
| Table width | content-fitted, far narrower than the PDF | `tblW pct 5000` + autofit (AutoFit to Window) |
| `<kbd>` | plain text | inline code style |
| Task lists | one ticked item stripped the markers off the whole list and flattened every nested list | decided per item |
| List indent | 720 twips, visibly deeper than the PDF | 360 |
| Callouts | no air beneath; prose began against the panel | fill-colored top/bottom borders + `After 160` |
| Diagrams | 120 twips of spacing, top and bottom unequal | 360 both sides |
| Title page | one line from front matter | five-line template with gray placeholders |
| Sections | one section, `titlePg` | three sections, roman front matter, body restarts at 1 |
| Integrals | dotted rectangle from an empty `m:e` | integrand absorbed into the n-ary base |
| Footnotes in the preview | two horizontal rules at the end of every document | `app.css` hides Markdig's `<hr>`; the styled `border-top` stays |
| `data:` images | fell through to the path branch and were reported *"not found"* — a wrong reason and a missing picture | decoded and embedded, deduped on a hash of the bytes; no folder needed, so an unsaved document keeps them |
| `<mpadded>` | declined the equation, so every `\ce{}` came out as TeX source | a transparent wrapper, like `mrow` and `mstyle` |
| `<mtd>` | every matrix, aligned system and set of cases declined to TeX source — a cell was converted *as an element* instead of *opened* | `ContentsAs` rather than `NodeAs`; the two are renamed so the difference is readable |
| `m:mc` | the count and justification sat directly in the column — schema-invalid, and Word would have offered to repair it | wrapped in `m:mcPr`, caught by the validator the moment a matrix first reached a document |
| Math fixtures | hand-written MathML only, which is what the author expected KaTeX to emit rather than what it emits | `MathCorpusTests` runs the real thing: `build/Update-MathCorpus.js` renders the fixture document with the app's own KaTeX |
| The export report | a `ContentDialog` of up to ten sentences, no line numbers, dismissed and gone | `ExportReportWindow`: a scrolling list, a line per row, click to go there, copy as text |

---

## 13. Known gaps and open items

- **`.mq-preview ul.contains-task-list` and `.mq-preview .task-list-item` in `app.css` are dead.**
  Nothing emits those classes — Markdig does not (verified against all five binaries in the
  package cache) and no webshell JS adds them. Checkbox lists in the preview fall through to the
  plain `ul` rule and render as bullet-plus-native-checkbox. Preview-side, not export-side, and
  not yet fixed.
- **Standalone images** get Normal's 8pt spacing and have a milder version of the problem diagrams
  had. Not yet raised.
- **The fence seam is a real paragraph mark.** With formatting marks on, a small `¶` appears after
  every fence. The alternative is to look ahead and emit it only between two adjacent fences.
- **The diagram pop-out has no Word export**, deliberately — a `.docx` holding one picture is a
  worse artifact than the PNG its Copy as PNG already produces.
- **Folio stays HTML.** A Folio is a self-contained web bundle by definition.
- **No keyboard accelerator**, matching PDF and HTML export.
- **MathML to OMML is the one part with unbounded scope.** Microsoft's own `MML2OMML.XSL` is an
  order of magnitude larger than this converter. Unmapped elements are named in the export report
  rather than dropped silently.
- **Remote images cannot be embedded** — Word export fetches nothing, and nothing here asks the
  author whether it should. A Folio does ask, in its preflight; this does not, so the rule for
  this exporter is unchanged, and the reasoning is now "nobody was asked" rather than an
  absolute ban. Whether Word export should grow the same question is open, and is
  a decision to make on purpose rather than let fall out of a neighboring feature. They
  are reported as skipped. The preview cannot load them either, so nothing is lost visually. A
  **`data:` URI is not remote**: it carries its own bytes, needs nothing fetched, and is embedded
  — base64 only, and only the five types Word draws. `data:image/svg+xml` is reported as not a
  picture Word can show, because Word wants a raster to fall back on and producing one would mean
  rendering it.
- **Aligned equations become a matrix**, because Word has no aligned-equation construct of its
  own. The alignment points are the columns, which keeps the parts lined up; it is not an
  `eqArr`, and Word's equation editor will describe it as a matrix.

---

## 14. If something looks wrong, check these first

1. **Is the Release build current?** Compare the `.dll` timestamps under
   `src/PaulTechGuy.MQ.App/bin/Release/…` against the source file that changed. There are three
   output trees and a build only updates the one you built.
2. **Is it a saved preference rather than a bug?** Read
   `%LOCALAPPDATA%\PaulTechGuy\Marqora\settings.json` — `docxSetup` and `pdfSetup`. A rebuild never
   changes one. Settings are written 750 ms after a change, so the file is current once the app has
   been idle a moment; editing it while Marqora is running is pointless, because the in-memory copy
   is reflushed on the next change.
3. **Does it reproduce without the preview?** Pass `renderedPreviewHtml: null` in a test. If it
   does, the bug is in the AST walk; if it does not, it is in the harvest or the staleness guards.
4. **Does the validator complain?** `exported.ValidationErrors()` catches every schema-order
   mistake, and those are exactly the ones Word reports as unreadable content without saying why.
5. **Is shading running past where you expected?** See *Shading stops at borders* above.
6. **Are two things merging?** Adjacent paragraphs with identical borders become one frame;
   adjacent tables become one table.
