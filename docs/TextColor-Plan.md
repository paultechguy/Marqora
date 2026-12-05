# Text color and background color

A plan for coloring selected text, and the background behind it, from the source pane. Written
2026-12-04 against `dev` at `6f6e0f2`, after a lightweight exploration in chat the same day,
then revised the same day after a two-agent adversarial review (section 7).

The short version: most of the rendering already exists. A raw `<span style="color:#hex">`
renders in the preview, the Word export maps its `color` and `background-color` onto the run,
and the rich-text clipboard inlines computed styles. What is new is a **named palette** that
reads correctly in dark mode, a **command** that writes it, and a **Word lookup** from class
to color. It is moderate work, and most of it is in the command's edge cases (D6) and the
toolbar (WP-5).

---

## 1. Decisions from the exploration, 2026-12-04

1. **A named palette, not hex.** The command writes `<span class="mq-red">`, and the color
   comes from a value defined for light and for dark. A raw hex color is fixed: a dark red
   picked on the white page is hard to read on the dark one, which breaks the contrast rule
   the color themes keep. Spans with hand-typed `style="color:#…"` keep rendering exactly as
   they do today.
2. **Both text color and background color.**
3. **Offered from the toolbar (a split button), the source pane's right-click menu, and a
   keyboard shortcut** that applies the last color again. Not from the Format menu. Not from
   the preview: see *The preview never changes the source* in `CLAUDE.md`.
4. **Read-only documents gray every entry**, per *Read-only documents* in `CLAUDE.md`.

---

## 2. Decisions this plan makes

**Status, 2026-12-04: Paul confirmed D1 to D8 as written.** D7 carries one condition: the split
buttons are judged by how they look in the running app, so WP-5 ends with a screenshot of the
toolbar for Paul before the hand check.

### D1. One shared palette file, not new slots in every theme

The exploration said "new slots in every theme JSON". This plan changes that, for two reasons.

- **Red has to stay red.** The color a person picks is content, not the theme's dressing. A
  word marked red under Ocean must still be red under Sunset, and next week under a theme
  that does not exist yet. Per-theme values would let a theme turn someone's "red" into pink.
- **Eleven copies of the same 32 values.** Every theme would carry an identical block, which
  is the duplication the theme work removed.

So the palette lives in **one file**, `src/PaulTechGuy.MQ.Themes/Shared/text-colors.json`, in a
folder of its own because every file under `Themes/` is loaded as a theme. It has a `light`
and a `dark` block in the same shape as a theme. The slots form their own group,
**Shared document colors**. `ThemeCatalog` reads the file once and **folds its values into
every theme's finished palettes** (WP-1 says where, because there is a trap). The rest of the
system then sees them as ordinary slots:

- `color-theme.js` emits every palette key as `--mq-theme-…` (`color-theme.js:41-47`).
- `ColorThemePayloads.LightDeclarations` writes every key at column zero
  (`ColorThemePayloads.cs:52-68`).
- `RenderedHtmlPackager.FlattenCustomProperties` folds that block into the clipboard.
- `DocxColors` and the CLI's `ThemeResolver` read the same palettes.

None of those paths changes.

This keeps every rule in *Color themes*. The file is the only copy of each color, every value
is opaque `#rrggbb`, both palettes are complete, and the tests check contrast in both modes.
It adds one fact for authors: these slots are **shared**. A theme file does not name them, and
`ThemeReader` refuses one that does.

**What D1 deliberately does not do: tie the palette's contrast to any theme's colors.** The
review showed that a theme's link, emphasis and heading colors cannot all clear 4.5:1 on a
background palette distinct enough to tell its colors apart. Pastel's link already sits near
the bar on white. So inside a background span the text is the **body** color (D6, WP-2), and
the only pairs to test are ones this file owns, plus the palette's text colors on the fills a
theme draws. A future theme therefore cannot break the background palette. The remaining
coupling (text colors on theme fills) is tested, and the authoring guide says so.

*Alternative rejected:* per-theme slots, with Default carrying the standard values. It costs
eleven values for every new color, and lets a theme quietly change what "red" means.

### D2. The markup

| What | Written as |
|---|---|
| Text color | `<span class="mq-red">words</span>` |
| Background color | `<span class="mq-bg-yellow">words</span>` |
| Both | `<span class="mq-red mq-bg-yellow">words</span>`: **one span, two classes** |

These are the names shown in the exploration. They are short because people read them in the
source, and they are permanent once they are in someone's files.

- **One span for both colors.** Picking the second color then edits the span that is already
  there instead of nesting a new one inside it. Picking "None" for one kind removes that
  class, and when no class is left the span comes off.
- **A palette span** is a `<span>` whose `class` holds only palette classes, in any order,
  and that carries no other attribute. Recognition ignores the case of the tag and attribute
  names, and accepts either quote character, so a hand-written `<SPAN class='mq-bg-yellow
  mq-red'>` counts. The command writes the canonical form: lowercase, double quotes, text
  class first.
- Any other span is the author's own, and the command never edits it.

There are no collisions. No `.mq-<color>` or `.mq-bg-<color>` class exists in the webshell or
C#. The near misses are the custom properties `--mq-bg-subtle` and `--mq-bg-inset`
(`app.css:32-33`), and the WP-2 test is written to tell properties from classes.

**Why not the shorter syntaxes.** Markdig's generic attributes (`[words]{.mq-red}`) are on, but
every other renderer shows the brackets and braces as literal text. Pandoc's bracketed spans
are the same syntax with the same problem. A `<span>` degrades to plain words everywhere: on
GitHub, which strips both `class` and `style`, and in any editor's preview.

### D3. The palette: 9 text colors, 7 backgrounds

The exploration floated 6 and 5, and the first draft of this plan had 12 and 9. The review cut
it back. Five more colors failed two tests: they couldn't be told apart, under color-vision
deficiency or at all. Indigo, cyan and gold are gone from the text colors. Pink and purple
were confusable as backgrounds, and teal was too close to Marqora's own find-hit and
review-mark accent, so the backgrounds lost pink and teal. Purple stays once its value was
retuned.

The values were worked out in OKLCH with a scratch script, using the same WCAG formula as
`Contrast.cs`. The page and body text are the neutral values from `app.css`: `#ffffff` /
`#1b1b1b` in light mode and `#1f1f1f` / `#e6e6e6` in dark mode.

**Text colors**

| Name | Light | on page | Dark | on page |
|---|---|---|---|---|
| red | `#be1219` | 6.38 | `#ff887c` | 7.11 |
| orange | `#9c4700` | 6.34 | `#fe8b05` | 6.99 |
| green | `#046f1c` | 6.37 | `#54bf5c` | 7.05 |
| teal | `#016c5e` | 6.35 | `#2fbda7` | 7.03 |
| blue | `#025ac3` | 6.46 | `#74acfe` | 7.12 |
| purple | `#803dbb` | 6.36 | `#c794fe` | 7.14 |
| pink | `#ae2175` | 6.41 | `#fe7fc0` | 7.07 |
| brown | `#714a39` | 7.66 | `#cea18d` | 7.15 |
| gray | `#5a6066` | 6.36 | `#a4aab1` | 7.04 |

**Background colors**

| Name | Light | body text on it | Dark | body text on it |
|---|---|---|---|---|
| red | `#ffced1` | 12.30 | `#652526` | 9.12 |
| orange | `#ffd8ad` | 12.86 | `#5e2c04` | 9.15 |
| yellow | `#ffe97f` | 14.12 | `#453a02` | 9.05 |
| green | `#b8f6b9` | 13.88 | `#134318` | 9.13 |
| blue | `#c3e2fe` | 12.82 | `#013c62` | 9.22 |
| purple | `#ead1ff` | 12.35 | `#4c2d61` | 9.07 |
| gray | `#ededed` | 14.71 | `#373b40` | 9.04 |

What the script checked, in both modes. WP-1 turns each check into a test.

- **Every text color on every background color: at least 4.5:1.** The worst pair is orange on
  red at 4.53 in light mode, and teal on gray at 4.81 in dark. Any text color can sit on any
  background color.
- **Every text color on the fills a document already draws, in all eleven shipped themes: at
  least 4.5:1.** Those fills are blockquotes, table headers and stripes, and the five
  callouts. The tightest are 5.03 in light mode (Sweetheart's table header) and 4.55 in dark
  (Vintage Press's). That margin is why the dark text colors aim for 7:1 on the page.
- **The `==highlight==` fill is the one exception.** Colored text on it would be about 2.5:1 in
  some dark themes, so inside a `<mark>` a palette text color is dropped and the text inherits
  (WP-2). A palette background is the guaranteed way to color a highlighted phrase.
- **Nothing is pure black or white.** Every background except gray has a hue.
- **Telling colors apart: at least 0.045 in OKLab** between any two text colors or any two
  backgrounds. The closest text pair is red and orange in dark mode (0.066). The closest
  background pair is red and orange in dark mode (0.048).

**Color-vision deficiency.** No nine-color palette survives deuteranopia whole: red against
green, and teal against gray, will look alike to some readers. Swatch names help the author but
not the reader. The checklist (WP-6) includes a look at the sample document through a
color-vision simulator, so the remaining pairs are seen rather than assumed. The cheatsheet
line says color should not be the only thing that carries a meaning.

### D4. Two shortcuts, one per kind

You chose "a keyboard shortcut to apply the last color again". There are two kinds, and two
buttons, each with its own last color, so this plan proposes **two** shortcuts:

- **Ctrl+Shift+J**: apply the last text color.
- **Ctrl+Shift+G**: apply the last background color.

Both are free. The window binds only Ctrl+G (`MainWindow.xaml.cs:617`). Neither key is in the
webshell's table (`app.js`) or in `KeyboardShortcuts.cs`. Monaco binds Ctrl+Shift+G only on the
Mac. Browser accelerators are off (`WebViewPreviewHost.cs:346`), so Edge's Ctrl+Shift+J cannot
fire either.

A single shortcut that applies "whichever was used last" would be one key, but its result
would depend on something the user cannot see. If you would rather have one, it is
Ctrl+Shift+J for the text color.

A keyboard user picks a color other than the last from the source pane's right-click menu
(Shift+F10). The menu bar has no entry, by your choice.

### D5. The last color is remembered

The last color for each kind is kept in `AppSettings`, like other UI state. It is never stored
in the document. A small stripe under each button's glyph shows its last color, so the user can
see what a click will do. The stripe's color comes from the catalog, never a written hex, so it
is not an accent under the button standards.

**First-run defaults: red text and a yellow background.** Yellow is a deliberate choice next to
`==highlight==`. The two differ in one way: the highlight follows the theme, while
`mq-bg-yellow` is the same in every theme. The cheatsheet says so in one line. If you would
rather the two never look alike, make the default gray or blue.

### D6. Where the command writes, and where it refuses

The rule is: always leave markdown that renders. That gives these behaviors.

- **Scope.** The color commands take `EditContextScope.Document`, not `Selection`.
  `EditContextScopes.For` gives every command except the two indent commands a window of
  lines (`EditContextScope.cs:39-43`), and code fences and front matter cannot be seen from a
  window.
- **Empty selection, caret in a colored group: the whole group changes.** Paul's rule,
  2026-12-04. The user never has to select a colored phrase to recolor it. In the source,
  aiming a selection exactly at the words between `<span class="…">` and `</span>` is fiddly,
  and none of the editor's selection keys stops at a tag. So with nothing selected:
  - Picking a text color replaces the group's text class.
  - Picking a background replaces its background class, leaving the other kind alone.
  - **None** removes that kind's class, and the span comes off when no class is left.
  - Picking the color the group already has changes nothing. Removing a color is always done
    with None, so a slip of the shortcut cannot quietly take a color off.
  - **The caret is "in" a group** anywhere from just before its first letter to just after
    its last, and also when it sits on the tag markup itself. Between two adjacent spans
    (`…</span><span …>…`), it belongs to the span on its left, the one it has just finished.
  - **A group can run over several lines.** It is a run of palette spans with identical
    classes on consecutive non-blank lines, each covering its line's whole text after the
    line's prefix. That is exactly what one multi-line apply writes (below). With the caret
    on any of those lines, every span in the run changes, so a three-line colored note is
    recolored as the single block the reader sees. A run stops at a blank line, at a line
    with no span, and at a span with different classes or one that covers only part of its
    line.
- **Empty selection, caret in uncolored text.** The command colors the word under the caret,
  as Bold does. If the caret is between words, it inserts an empty palette span with the
  caret inside.
- **Selection on one line.** The selection is wrapped. A selection that ends with the line's
  end-of-line, as a triple-click gives, is trimmed to the text first. No `\r` is ever left
  inside a span. A selection that covers exactly a palette span's text, or the whole span with
  its tags, edits that span in place.
- **Selection inside a colored group: only the selection changes.** Paul, 2026-12-04. A
  deliberate selection means "this part", so the span is split around it. Selecting
  "important" in `<span class="mq-red">really important note</span>` and picking blue gives
  `<span class="mq-red">really </span><span class="mq-blue">important</span><span class="mq-red"> note</span>`.
  The selected piece keeps the other kind's class: on a red-on-yellow span it becomes
  `mq-blue mq-bg-yellow`. An empty piece at either end is not written. Picking None for a
  kind the span has splits it the same way and leaves the selection without that class. A
  selection with one end inside a palette span and the other outside it is refused (the
  crossing rule below).
- **Selection over several lines.** Each line is wrapped separately, and blank lines are
  skipped. One span across a soft line break would render, but one across list items or
  paragraphs would not, and per line is right in every case. Each line's prefix stays outside
  its span:
  - list and task markers (`- [ ] `)
  - `>` quote markers, a callout's `> [!NOTE]` line skipped whole
  - heading `#`
  - definition `: `
  - footnote and link-reference definitions (`[^1]: `, `[x]: url`)
  - in a table, each cell separately, between its pipes, honoring `\|`

  These lines are skipped whole:
  - setext underlines
  - thematic breaks
  - a table's delimiter row
  - a link-reference definition's destination
- **Selection crossing any inline construct.** A span may not open inside one construct and
  close outside it. The browser repairs `**b<span>old** x</span>` unpredictably. So the
  command refuses when either end of the selection falls inside any of these, unless the
  selection takes the whole construct:
  - an emphasis pair
  - link text or a link destination
  - an autolink
  - a code span
  - an HTML tag
  - an emoji shortcode
  - a `{#id}` attribute

  `InlineMarks` already pairs markers on a line, so it is extended to report these ranges.
  The editing project stays free of Markdig (D8).
- **Selection containing palette spans.** If the selection wholly contains palette spans, their
  class of the same kind is removed, and each comes off if it is left empty. Picking red over
  a phrase with one blue word therefore makes the whole phrase red.
- **Places the command refuses** because a span there would not render, or would show as text:
  - fenced or indented code
  - front matter
  - inline code
  - math
  - a raw HTML block

  `MarkdownRegionScanner.FindProtectedLines` already finds fences, front matter and indented
  code, and is extended for math blocks and HTML blocks rather than copied. Inline code and
  inline math come from the `InlineMarks` extension above.
- **Every refusal says so** on the status line, never silently. For a crossing:
  *"The selection crosses other formatting. Select inside it or all of it."*
- **Undo.** One apply is one undo stop, however many lines it touched. All of its edits go
  back in a single `EditResult`, which is how a multi-line Bold lands today.
- **Multiple cursors.** These behave as Bold does with more than one selection.
  `ApplyMarkdownAsync` acts on the primary selection only, and the color commands follow it.

### D7. The toolbar control is a SplitButton, which needs a style

Neither toolbar uses a `SplitButton` today, and the Chrome tier in
`docs/Button-App-Standards.md` has no style for one. WP-5 adds `MqSplitButtonStyle` to the
Chrome tier in `App.xaml`, with the tier's metrics. It adds a row to the standards table and
reaches the style through `MqStyles` if it is built in C#. The two split buttons sit right
after Strikethrough.

- The **main part** applies the last color.
- The **arrow** opens a flyout: a grid of swatches, each with its name under it, plus
  **None**.

Each swatch's color comes from the catalog, so it shows the current mode's value. No color is
written in XAML or C#. Each swatch carries `AutomationProperties.Name` ("Red text", "Yellow
background") and a tooltip.

### D8. The command carries its color through new plumbing, not 32 enum values

`MarkdownEditCommand` is a plain enum, and `ApplyMarkdownAsync` parses a string with
`Enum.TryParse` (`MainViewModel.cs:8844`). `IMarkdownEditor.Apply(command, context)` takes no
argument. So this plan adds:

- **`IMarkdownEditor.ApplyColor(ColorKind kind, string? name, EditContext context)`**, where
  `ColorKind` is `Text` or `Fill`. A null name means None.
- **One relay command in the view model**, `ApplyColorCommand`. Its parameter is
  `"text:red"`, `"fill:none"` and so on. It is gated like `ApplyMarkdownCommand`.
- **Webshell command names `md.color.text:red` and `md.color.fill:none`.** The router at
  `MainViewModel.cs:10940`, which strips `md.`, sends `color.` to the new command.

One enum value per color was rejected: it is 18 values, and it would not grow with the palette.

---

## 3. What already works and needs nothing

The source review confirmed each item.

- **Preview and dark mode.** Markdig passes inline HTML through, and there is no sanitizer in
  `src` or the webshell. Once the slots exist, `color-theme.js` switches the variables by
  mode.
- **Print and PDF.** Both are drawn light (*Screen and output*). Backgrounds print when the
  *Backgrounds* option is on, which is the default (`PdfPageSetup.cs:98`), exactly as `mark`
  does today.
- **Export to HTML, Folio and the review page.** `LightDeclarations` writes every slot.
- **Copy as Rich Text.** `withInlineStyles` sets `data-theme="light"` and the export theme,
  measures the clone, and writes `color` and `background-color` inline (`app.js:5826-5880`).
  Classes reach Word and Outlook already resolved.
- **Heading anchors.** `InlinePlainText.OfHeading` has no `HtmlInline` case. The tags are
  skipped and the words inside are kept, so a colored word does not change a heading's slug.
- **marqora-cli.** It loads themes through `ThemeCatalog` (`Cli/Settings/ThemeResolver.cs`),
  and `ExportPaletteTests` already loops over every key in `Light.Colors`.

---

## 4. Known limits, accepted

- **Inside a background span the text is the body color.** Bold, italic, links and footnote
  references inside it lose their theme colors (D1). On screen, a link keeps its underline, so
  it still reads as a link. Add a text color as well and that color wins. **On paper, a link
  on a background does not look like a link.** The print stylesheet drops link underlines
  everywhere and leaves color as the only sign. This rule takes the color too, so in print and
  PDF that link looks like plain text. Seen in the WP-2 PDF check, and accepted: a link's
  target cannot be followed on paper anyway.
- **Inside a `==highlight==` a palette text color is dropped** (D3).
- **A colored word in a heading is not colored in Word.** The Word export writes a heading's
  runs with no direct formatting at all. Otherwise Word copies that formatting into the table
  of contents, and there is no switch to stop it. A heading's bold and code are already left
  out the same way, so its colors are too. The preview, print, PDF and HTML show them. Paul
  saw the difference in the hand check and accepted it on 2026-12-04.
- **Dark orange moved toward amber, 2026-12-04.** Paul found dark red and dark orange too close
  on screen. Red could not move: it sits at its contrast limit, and a lighter red is pink.
  Orange went from `#ff8a3f` to `#fe8b05`, a purer orange, which took the red–orange distance
  from 0.066 to 0.092, about the 0.094 light mode has. Light mode and every output are
  unchanged.
- **The yellow background looks brown in dark mode.** Yellow is only yellow when it is light,
  and a dark-mode background has to stay dark enough for the body text and all nine text colors
  to read on it. A search of every hue from orange to green found nothing more yellow than
  `#453a02` that passes. The dark `==highlight==` is the same olive for the same reason. Paul
  accepted it on 2026-12-04: dark mode is screen-only, and every output uses the light yellow.
- **Class names are case-sensitive**, as they are in every browser: `class="MQ-RED"` colors
  nothing in the preview, and nothing in Word either.
- **The command refuses where it is unsure** (WP-4). A refusal costs a status message, while
  a broken span can break the document. Three refusals come from that choice:
  - **An indented line after a blank line is read as code.** That includes a list item's
    second paragraph and a nested item in a loose list. This is the rule spell check already
    uses.
  - **An emphasis marker with no partner on its line is never put inside a span**, because
    its partner may be on the line above or below. That covers a selection over
    `**bold` that closes on the next line, and also a stray `a*b`.
  - **A backslash just before where a tag would go is refused.** It would escape the tag.

  Single-tilde subscript, `^superscript^` and `++insert++` are not read as constructs, so a
  selection cutting one of them is not refused.
- **Inline code keeps its own colors** inside any palette span. Its text-on-fill pair is the
  theme's, and is already tested.
- **A link inside a text-color span stays link-colored.** A link that changed color would stop
  looking like a link.
- **Find matches the markup.** Searching for "red" finds `mq-red` in the source, as it finds
  every other word in inline HTML today.
- **Table columns grow by the markup's width** when the formatter aligns a pipe table. This is
  cosmetic, and true of any inline HTML today.

---

## 5. Work packages

Each WP builds and passes its tests on its own. Run `Add-FileHeaders.ps1 -Check`,
`Set-AmericanSpelling.ps1 -Check` and `Test-ButtonStandards.ps1 -Check` after each one.

### WP-1. The palette file and its tests

**Built 2026-12-04, committed in cc59627.** The whole suite passes (2,575 tests), as do the header,
spelling, button and network checks.

- **The file.** Add `Shared/text-colors.json` with the D3 values, embedded as
  `shared/text-colors.json` so the catalog's theme scan never sees it.
- **The slots.** In `ThemeSlots`, add a `SharedGroup` ("Shared document colors") of 16 slots,
  `text-color-<name>` and `text-fill-<name>`, and a shared flag on `ThemeSlot`. `RequiredFor`
  leaves shared slots out.
- **The refusal.** `ThemeReader` gets an explicit check that refuses a theme naming a shared
  slot. Today `ThemeSlots.Find` would accept one (`ThemeReader.cs:113`).
- **Folding, and where.** `ThemeCatalog.Filled()` rebuilds each palette from
  `RequiredFor(stock)` alone (`ThemeCatalog.cs:150-163`), so any slot folded in before it is
  silently dropped. Default never goes through `Completed()` at all (`:120`). So fold **after**
  `Completed()`, into every theme Default included. A problem in the shared file is reported
  the way a theme's problems are.
- **Tests that move because of the fold:**
  - `ThemeSlotsTests.cs:86` asserts `RequiredFor(false).Count() == All.Count`. It becomes "all
    but the shared group".
  - `ShippedThemeTests.cs:207`, `Default_has_not_changed_by_accident`, hashes every slot.
    Leave the shared slots out of the hash, because they have their own file and their own
    tests.
  - `AuthoringDocumentTests.cs:68` and `:103-107` build the authoring table and the theme
    skeleton from `ThemeSlots.All`. Leave the shared group out of the skeleton, so authors are
    not told to name what the reader refuses. List it in the table marked "shared, not yours
    to set". Then run `Update-ThemeSlotTable.ps1`, which only runs that test.
- **New tests, in `PaulTechGuy.MQ.Themes.Tests`:**
  - The file reads with no problems, both modes are complete, and every value is opaque hex.
  - Every text color is at least 4.5:1 on the page and on every palette background.
  - Every text color is at least 4.5:1 on every shipped theme's quote, table and callout
    fills (not `mark-fill`; see D3), in both modes. A failure reports the ratio and the
    theme, as `Every_text_slot_stands_out_from_what_it_is_read_on` does.
  - Body text is at least 4.5:1 on every background.
  - No text color is pure black or white, and every background except gray has a hue.
  - **Distinctness:** no two text colors, and no two backgrounds, are closer than 0.045 in
    OKLab, in either mode.
  - Every shipped theme, once loaded, carries all 16 shared slots.
- **`docs/ColorThemes-Authoring.md`.** Add a short note on shared colors. It says a new theme's
  quote, table and callout fills are tested against the shared text colors, which a theme
  author does not own.

### WP-2. The preview stylesheet

**Built 2026-12-04, committed in cc59627.** The rules follow the bullets below. There is also one rule
the plan did not list: a `==highlight==` *inside* colored text goes back to the body color,
because that order of nesting would otherwise give red on the highlight fill as well. The
stylesheet test was shown to fail when one rule reads the wrong variable. A PDF exported with
marqora-cli under Default and Pastel shows every color, both on one span, bold and italic
inheriting, code keeping its own colors, a link on a background, and a text color dropped
inside a highlight. Dark mode cannot be seen through the CLI, whose outputs are always light,
so it is left to the hand check.

- **Text colors.** Nine rules of the form
  `.mq-preview .mq-red { color: var(--mq-theme-text-color-red) }`.
- **Background colors.** Seven rules of the form
  `.mq-preview .mq-bg-yellow { background-color: var(--mq-theme-text-fill-yellow); color: var(--mq-text) }`.
  They take `mark`'s shape (radius 3px, padding `0 0.15em`), and `--mq-text` is the neutral
  body color. Write the text rules **after** the background rules so that, on a span with
  both, the text color wins at equal specificity.
- **Inheritance, as its own rule.** Do not add the palette spans to the list at `app.css:745`.
  That rule's tail is `:is(strong, em, code)`, so inline code would take the span's color too.
  Write a separate rule:
  - Inside any palette span, `strong` and `em` inherit.
  - Inside a `.mq-bg-*` span, `a` and the footnote reference inherit as well. The link keeps
    its underline.
- **Highlight.** `.mq-preview mark [class~="mq-<name>"]` for each text class inherits its
  color (D3).
- **A stylesheet test:**
  - Exactly one rule per shared slot, each reading its own variable.
  - It matches class selectors only, so `--mq-bg-subtle` does not trip it.
  - The existing check that no CSS names an unknown slot still passes.

### WP-3. Word export

**Built 2026-12-04, committed in cc59627.** `InlineHtml.Apply` takes `DocxColors`, and so does
`HtmlBlockText` for spans in a raw HTML block.

- **`RunFormat` remembers where a color came from**, in `PaletteInk` and `PaletteFill`. So a
  shared color gives way exactly where the preview's does:
  - a text color yields to a link, inline code and a highlight
  - the body color under a background yields to code and a highlight, but not to a link
  - a palette background yields to code and a highlight

  An author's own `style` colors keep the behavior they had.
- **The body color is Word's automatic color** (`auto`), which is what body text is written in.
- **Nineteen tests** in `SharedColorExportTests`, each asking the run itself what it wears.
  Switching off the text color's yield rule fails exactly the four tests that should fail.
- **Two limits found** and added to section 4: headings, and case-sensitive class names.

- **Reaching the colors.** `InlineHtml.Apply(HtmlTag, RunFormat)` is static and has no colors
  (`InlineHtml.cs:76`). `DocxColors` belongs to `InlineRenderer` (`_colors`,
  `InlineRenderer.cs:65`), which calls `Apply` at `:456`. Pass `DocxColors` into `Apply`.
- **Resolving a class.** Read `class` with the existing `AttributeOf(tag, "class")`
  (`:123`). For each palette class, apply `DocxColors.TextColor(name)` or `TextFill(name)`,
  the light values. Apply the class **before** `WithStyle`, so that an explicit `style` wins,
  as it does in a browser.
- **The body-color rule.** A background span with no text class sets the run color to the
  body text color. This mirrors WP-2, so a link inside a shaded run is not drawn in its theme
  color on the fill.
- **Tests, in `PaulTechGuy.MQ.Docx.Tests`:**
  - a colored run
  - a shaded run
  - both on one span
  - a background span setting body color
  - `style` beating `class`
  - an unknown class ignored
  - a class inside bold, and bold inside a class

### WP-4. The editing command

**Built 2026-12-04, committed in cc59627.** `ColorSpan` in `PaulTechGuy.MQ.Editing`, with
`LineContents` for prefixes, skipped lines and table cells, and `InlineMarks.Read` for the
constructs a span may not cut. `MarkdownRegionScanner.FindProtectedLines` takes
`includeMathAndHtml`, off by default. `EditResult.Refusal` carries the reason a command wrote
nothing, and `RunEditAsync` puts it on the status line. `ApplyColorCommand` takes `text:red`
or `fill:none`, and `md.color.` routes to it. There are no keys or buttons yet; those are WP-5.

- **One mechanism underneath.** The touched stretch of a line is read into characters, each
  wearing the colors of the palette spans around it. The selection's characters take the new
  color, and the stretch is written back as one canonical span per run of shared colors.
  Recolor in place, the split and the merge are all that one step.
- **Two places where it does better than D6 said:**
  - A background over a phrase holding a red word keeps the word red. It writes three flat
    spans, the middle one `mq-red mq-bg-yellow`, not a span nested in a span, because inside a
    background the text is the body color and a nested red would be lost.
  - A split that would cut through bold nests instead. In `<span class="mq-red">a **bold**
    b</span>`, recoloring "bold" puts the blue span inside the red one, between the bold
    markers. This is the only place the command writes a span inside a span.
- **Tests.** 92 in `ColorTests` and 8 in `MarkdownRegionScannerTests`. Three of the 92 came from the painter review (8.7). Each of three rules was
  switched off in turn: left-wins between touching spans, the multi-line run, and the crossing
  check. Each time, the tests for that rule failed.
- **New limits, in section 4:** the conservative refusals listed there.

- **The plumbing** from D8, from `IMarkdownEditor` through the view model to the webshell's
  command names.
- **`ColorSpan.Apply(context, kind, name)`** in `PaulTechGuy.MQ.Editing`, implementing every
  bullet in D6. It reuses `Selections.Normalize` and `EmphasisToggle`'s word-under-caret
  resolution.
- **`InlineMarks` extension.** It reports the ranges of code spans, links (text and
  destination), autolinks, HTML tags, emoji shortcodes and `{#id}` attributes, alongside the
  emphasis pairs it already reports.
- **`MarkdownRegionScanner.FindProtectedLines` extension.** It covers math blocks and raw HTML
  blocks, with the existing callers' behavior unchanged. Their tests prove that.
- **Tests in `PaulTechGuy.MQ.Editing.Tests`:**
  - one per D6 bullet
  - for the group rule:
    - the caret at each edge and on the tag text
    - the caret between two adjacent spans
    - a three-line run recolored from its middle line
    - a run broken by a blank line, by a different class, and by a span covering only part of
      its line
    - the same color picked twice
  - for the split: one in the middle, one at each end, on a span carrying both kinds, and
    with None
  - the hand-written span variants from D2
  - CRLF documents
  - round trips: apply, then None, returns the original text byte for byte

### WP-5. The UI

**Built 2026-12-04, committed in cc59627; Paul's look at the toolbar passed in the hand check.**

- **Toolbar.** The split buttons are in `MainWindow.xaml`. Their swatches, stripes and tooltips
  are built in `MainWindow.TextColors.cs`, and `MqSplitButtonStyle` is in `App.xaml`.
  - A text swatch is a letter in its color on the page. A background swatch is a chip of its
    color. None is last.
  - Each swatch has its name under it.
  - The tooltip names the color the main part will apply.
  - The format bar's wrapper already gates every button on `CanFormat`, so the split buttons
    need no binding of their own.
- **Shortcuts and the last color.** Each shortcut, and each button's main part, sends
  `text:last` or `fill:last`. The view model resolves that to `LastTextColor` or
  `LastFillColor`. Any other pick becomes the new last color; None does not. A name in
  settings that the palette lacks falls back to red or yellow.

- **Toolbar.** Two `SplitButton`s after Strikethrough, styled `MqSplitButtonStyle` (D7). The
  glyphs are a text-color glyph and a highlighter glyph, each with the D5 stripe.
- **Source right-click menu.** *Text Color* and *Background Color* submenus, each with the
  swatch names and **None**, registered with `Writes(...)` in
  `Views/MainWindow.ContextMenus.cs`. Nothing is added to `BuildPreviewMenu`.
- **Shortcuts.** Ctrl+Shift+J and Ctrl+Shift+G go in both places, `MainWindow.xaml.cs` and the
  webshell's table in `app.js`, so they fire wherever focus is. Add both to
  `KeyboardShortcuts.cs`.
- **Gating.** Gate on **`CanFormat`**, as Bold and Strikethrough are (`MainViewModel.cs:934`,
  `:8836`). It covers read-only, Preview view, and focus in the outline or folder panel.
  `CanAlterText` is the Cut/Paste predicate and misses the last two. Raise the change from
  `ActiveTabIsReadOnly` and `HasContent` the way `ApplyMarkdownCommand` does.
- **Settings.** Two last-used names in `AppSettings`, defaulting to red and yellow (D5).
- **Cheatsheet.** A line under inline formatting giving:
  - the span
  - both shortcuts
  - the highlight-versus-yellow sentence from D5
  - that color should not be the only carrier of meaning

### WP-6. Documents and the hand check

**Built 2026-12-04, committed in cc59627; Paul's hand check passed 2026-12-04.** Beyond the list
below: the Welcome document, the README and the homepage describe the feature, and the Welcome
document and the homepage use a few colors. `build/Update-HomepageThemes.ps1` now also writes
the shared colors into the homepage's stylesheet, so they are never copied there by hand. The
sample is `docs/TextColor-Sample.md`.

- **`docs/Architecture.md`.** A paragraph in *Color themes* on shared slots, why they are
  shared, and the body-color rule inside a background (D1).
- **`CLAUDE.md`.** One bullet under *Color themes*: the shared document colors live in
  `text-colors.json`, a theme file does not name them, and inside a background span the text
  is the body color.
- **`docs/Button-App-Standards.md`.** The SplitButton row (D7).
- **`docs/releases/vNext.md`.** A `##` section, written for someone deciding whether to
  download.
- **The hand check.** `docs/TextColor-Checklist.md`, plus a sample document carrying every
  color, both kinds, every text-on-background combination, a background span holding a link
  and bold, and a palette span in a heading, a table and a callout. It is one batched sitting:
  - one pass in each mode, under two contrasting themes (Default and Pastel)
  - one export of each kind: Word, PDF, HTML, Folio, and Copy as Rich Text pasted into Word
  - a look at the sample through a color-vision simulator
  - recoloring from the caret alone: a one-line phrase, a three-line note, and a click just
    after a phrase's last letter, by toolbar, right-click and shortcut
  - a look at the closest pairs in the swatch grid: red and orange as text and as
    backgrounds, and blue and gray as backgrounds

---

## 6. Order and size

WP-1, then WP-2, then WP-3. These can be built and tested without touching the UI. WP-4 is
independent of WP-2 and WP-3. WP-5 needs WP-1 (for the swatch colors) and WP-4. WP-6 is last.

The largest is WP-4: D6 grew under review, and each of its bullets needs a test. WP-5 is next,
with two new controls, a new button style, two menus and two shortcuts in two places. WP-1 is
mid-sized because of the tests that move with the fold. WP-2 and WP-3 are small: the values
are worked out and checked. Paul's hand check is one sitting with the checklist.

---

## 7. Review log, 2026-12-04

A GAN-style review. Two agents, in parallel, tried to break the first draft. One checked each
claim against the source; the other attacked the design and recomputed the math
independently. Every D3 number in the first draft was confirmed to within 0.02. What changed:

**Blockers, fixed**

- *Distinctness was claimed but false.* The first draft's light backgrounds had red and pink at
  0.025 and blue and gray at 0.029, under the floor its own test set. Fixed by cutting the
  backgrounds to seven and retuning them (D3).
- *Theme text on the backgrounds was never tested, and failed* in 517 light-mode cases (worst:
  Pastel's link on the pink background, 3.66). No palette distinct enough to use can pass
  this, because some theme text sits near 4.5 on white already. Fixed structurally: inside a
  background span the text is the body color (D1, WP-2, WP-3).

**Source facts, corrected**

- The authoring table is built by `AuthoringDocumentTests`, not by the script.
- `Filled()` would drop folded slots, and Default skips `Completed()`.
- Two existing tests move with the fold.
- `InlineHtml.Apply` cannot reach `DocxColors`.
- The command enum takes no argument (D8).
- The color commands need Document scope.
- The gate is `CanFormat`, not `CanAlterText`.
- `FindProtectedLines` exists to extend.
- Backgrounds print under the *Backgrounds* option.
- `ThemeReader` needs an explicit refusal.

**Design, tightened**

- Twelve and nine colors became nine and seven, for color-vision deficiency and against the
  accent teal.
- A selection crossing *any* inline construct is refused, not only one crossing a palette
  span.
- D6 gained a list of line prefixes and lines to skip, plus undo, multiple cursors, CRLF,
  trailing newline, and recognition of hand-written spans.
- The inheritance rule is separate from the `strong, em, code` rule, so inline code keeps its
  colors.
- Text color inside `==highlight==` is dropped rather than left at about 2.5:1.

**Considered and kept**

- D1's shared file. The review judged it defensible and suggested the group name now used.
- The `<span class>` markup over generic attributes and bracketed spans.
- Both shortcuts, which the review confirmed are free.
- Yellow as the default background, with the highlight sentence in the cheatsheet; the
  alternative is in D5.

---

## 8. Addendum: the format painter, 2026-12-04

Paul asked for a smaller plan, built on the color command: copy the colors off one phrase,
both kinds at once, and paint them onto other text, once or many times. Nothing here is built.
Paul settled the open decisions on 2026-12-04 (8.6). A one-agent review has been folded in
(8.7).

### 8.1 What it does

- **Copy Format** (Ctrl+Shift+E) reads the colors at the cursor and holds them.
- **Paste Format** (Ctrl+Shift+P) paints them onto the selection, or onto the phrase or word at
  the cursor.
- The copied format stays until the next copy, so one copy can be painted any number of times.

Everything a color apply does, a paint does too: the group rule, splitting a phrase,
per-line wrapping, the prefixes, and every refusal. That is why it is small. The work is
reading the colors, and setting two kinds in one step instead of one.

### 8.2 Decisions

- **P1. Colors only, both kinds together.** The format is a text color and a background, either
  of which may be absent, but not both. Bold, italic and strikethrough are left out. Today they
  are toggles, so painting bold onto bold would take it off. They also raise their own
  questions, such as whether the bold markers go inside or outside the span. They are a later
  plan if anyone asks.
- **P2. A paste replaces the target's colors.**
  - The target ends up with exactly what was copied: red on yellow paints red on yellow.
  - Plain red paints red and takes the target's background off.
  - This is the one place a key can take a color off, which D6 otherwise keeps for None. It is
    a deliberate exception: the user copied a format with no background and asked for exactly
    that format. Paul chose replace over "add", which would paint only the kinds that were
    copied (8.6).
- **P3. Copy Format reads only real palette colors, and refuses where there are none.** Copying
  from uncolored text does not arm an eraser. A stray Ctrl+Shift+E followed later by
  Ctrl+Shift+P would otherwise strip colors by shortcut, which D6 rules out. Removing stays
  None's job. Copy reads as follows:
  - **With nothing selected:** the colored phrase the cursor is in, found by D6's group rule
    (edges and tags count, the left one wins). Where palette spans nest, it reads the colors
    the source gives, the innermost of each kind. That is `Effective` over every palette span
    holding the cursor, not just the innermost span's own classes.
  - **With a selection:** the colors of its first character of text. That character sits in
    the first stretch the line has to color: after the prefix, or in the first cell of a table
    row. The markup is skipped. A selection that starts on a line with nothing to color (a
    blank line, a rule, a setext underline, a delimiter row, a callout's `[!NOTE]` line) moves
    on to the first line in the selection that has some.
  - **No palette color there:** refused, with *"There are no colors here to copy."* What was
    held before is kept. An author's own span, such as `style="color:red"` or one with other
    attributes, is not a palette color and reads as none, as it does for every other command
    (D2).
  - **Inside a `==highlight==`:** the classes are read as written, though the preview drops a
    text color there (D3). A paste elsewhere shows it.
  - **In code, front matter, math and HTML blocks:** refused, with WP-4's message. A span
    written there is literal text, not a color.
  - **The source pane only.** The preview never edits the source, and a copy that led to a paste
    would need a source position the preview does not have.
- **P4. Copy is a read, Paste is a write.**
  - **Copy Format** works on a read-only document, as Copy does. It needs the source pane and a
    cursor. Its predicate, `CanCopyFormat`, is `CanFormat` without the read-only term
    (`CanWriteFromChrome` and the two focus terms).
  - It cannot go through `RunEditAsync`, which refuses read-only first and then gates on
    `CanFormat`. So it gets its own short path: check `CanCopyFormat` in the body, because an
    accelerator's `Execute` does not consult `CanExecute`; then call
    `GetEditContextAsync(Document)`, `ReadColors`, and the status line.
  - **Paste Format** is gated like the color commands: `CanFormat`, and `Writes(...)` on the
    right-click item.
  - Paste with nothing copied is refused, with a hint: *"Copy a format first: Ctrl+Shift+E with
    the cursor in colored text."*
  - A paste onto text that already wears exactly the copied colors changes nothing, silently,
    as the same color picked twice does.
- **P5. Keys: Ctrl+Shift+E to copy the format, Ctrl+Shift+P to paint it.** Paul asked for the
  painter to sit with the color keys, Ctrl+Shift+J and Ctrl+Shift+G, so all four are
  Ctrl+Shift plus a letter. E is for eyedropper, which picks colors up; P is for paint, which
  puts them down.
  - **Free letters.** Ctrl+Shift with B, D, E, N, P, Q, U, V and Y is free in all four places
    that bind keys:
    - the window's accelerators in `MainWindow.xaml.cs`, with none in XAML
    - the webshell's table in `app.js`
    - `KeyboardShortcuts.cs`
    - Monaco's bundles, checked by keybinding code

    Monaco takes K, L, O and Z everywhere, R off the Mac, G on the Mac only, and A and I on
    Linux only.
  - **Why not C and V.** Ctrl+Shift+C is Copy as Rich Text. Ctrl+Shift+V is free as a binding,
    but it is very likely Chromium's "paste and match style", which still works in Monaco's text
    box because turning off browser accelerators leaves editing keys alone. That is inferred
    from WebView2's documented behavior, not tried in the app, and it is reason enough not to
    take the key.
  - **The cost of a wrong P.** An unwanted paint is one undo, and a paint with nothing copied
    only shows the hint above. The alternative pair is Ctrl+Shift+U and Ctrl+Shift+Y, which are
    free but carry no meaning.
  - **Text boxes.** Both window accelerators stand down in a text box, as the color keys do
    (`RunColor`'s `IsTextInputFocused` check), so they never fire from the outline's filter.
- **P6. The copied format is held by the view model, for the session.** It is never saved and
  never stored in a document, like the clipboard. The status line confirms a copy in words:
  *"Format copied: red text on yellow. Ctrl+Shift+P paints it."* That sentence is also how the
  shortcut is learned (8.4).
- **P7. Paste is one undo stop.** It is one `EditResult`, as an apply is.

### 8.3 The click-and-paint brush

A toolbar brush gives the mouse the same thing. One click arms it to paint the next selection
once, a double-click keeps it armed until Escape, and the brush cursor shows it is armed. That
is FP-3, kept separate because it is a different kind of work: state in the webshell, not text
logic. It needs:

- an armed state, and a brush cursor over the source pane only
- a paint when a mouse selection ends in the source pane, or when a word there is clicked. A
  click in the preview, in split view, never paints, as the preview never edits the source.
- disarming on any of these:
  - Escape
  - a tab switch
  - a view switch
  - the editor losing focus
  - a read-only tab
  - a new Copy Format
- the round trip through `RunEditAsync`, whose in-flight guard drops a second paint if a
  quick double paint starts it before the first returns

FP-1 and FP-2 stand on their own without it: the right-click menu and the keys are the whole
painter, and the brush is the mouse's way to the same two commands.

### 8.4 Finding the color shortcuts

Paul's question: how does anyone learn Ctrl+Shift+J and Ctrl+Shift+G, short of the cheatsheet?

**Already in place after WP-5:**
- The toolbar tooltip names the color and the key: *"Text color: Red (Ctrl+Shift+J)"*.
- Help > Keyboard Shortcuts lists both.
- The cheatsheet has the line.

All three need the user to look, so this plan adds these:

- **F1. The status line teaches at the moment of use.** After a color applied from a swatch, the
  right-click menu, or the split button's main part: *"Red text. Ctrl+Shift+J applies it
  again."*
  - **Not after the shortcut itself**, so it does not repeat to someone who already knows it.
    The shortcut sends `text:last`, while the button's main part sends `text:again`. Both
    apply the last color, but only `again` asks for the sentence.
  - **Not after None**, which is not remembered.
  - **Only when edits were applied.** `RunEditAsync` returns whether they were, so the
    sentence never overwrites a refusal.
- **F2. The right-click submenus show the key beside the color it would apply.** The item for the
  last-used color carries Ctrl+Shift+J (or G) as its accelerator text. The source menu is built
  once and cached, but `OnContextMenuRequested` runs on every open and already adjusts items.
  The text is set there, from a name-to-item map kept as `ColorItem` builds each kind's items.
- **F3. Not done: no color submenus under the Format menu.** Paul kept the exploration's
  choice (8.6).
- **F4. The release notes name both keys** (WP-6).

Copy Format and Paste Format get the same treatment: the copy's status sentence (P6), the
accelerator text on their right-click items, and their rows in Keyboard Shortcuts and the
cheatsheet.

### 8.5 Work packages

**FP-1. The editing side.** About a day.

**Built 2026-12-04.** `ColorSpan` now takes a `Recoloring`, the function from
one color pair to the next, in place of a kind and a name: `Recoloring.One` for the color
command and `Recoloring.Both` for a paint. The reading is in `ColorSpan.Painter.cs`. The
tests are `PainterTests`, 29 of them; the parser for marked documents moved to `MarkedText`
so both test classes share it. Three rules were each broken in turn to prove the tests catch
them: replace turned into add, nested spans read by the innermost alone, and a selection read
at a tag instead of a word.
- A `DocumentColors(string? Text, string? Fill)` record in `PaulTechGuy.MQ.Domain`.
- `IMarkdownEditor.ReadColors(EditContext)`, returning
  `ColorReading(DocumentColors? Colors, string? Refusal)`, implementing P3.
- `IMarkdownEditor.ApplyColors(DocumentColors, EditContext)`, implementing P2.
- In `ColorSpan`, `PaletteClasses.With` is the one place the selection's color is set: in
  `Flatten`, `Nested` and the empty-span insert. It becomes a function from one color pair to
  another:
  - an apply sets one kind and keeps the other
  - a paint sets both, replacing what was there

  `Write`, the refusals and the group rule are unchanged. The nested fallback keeps the rule
  the review added: a span inside a span cannot take a color away, so that is refused (8.7).
- **Tests:**
  - every P3 source and refusal: caret in a phrase, at its edges, between two phrases, nested
    spans, plain text, an author's span, a code block, a selection's first character, a
    selection starting in a prefix, on a skipped line and in a table cell
  - P2: red on yellow over blue, and plain red over a background
  - a paint splitting a red-on-yellow phrase, which leaves a gap in the yellow under P2
  - a whole three-line note painted from its middle line
  - a refusal for a paste that crosses bold
  - a paste onto identical colors, which changes nothing

**FP-2. The commands and keys.** About a day.

**Built 2026-12-04; Paul's look in the app passed 2026-12-04.** As planned, with these
details settled in the building:
- `RunEditAsync` answers whether edits went in. F1's sentence follows only then.
- The read-only flag now also refreshes `ApplyColorCommand` and `PasteFormatCommand`, as
  CLAUDE.md asks of every writer; the color command had been missing it since WP-5.
- Copy Format puts the keyboard back in the editor after reading, as a refused edit does.
- The two right-click items show their keys, and the last-used color in each submenu shows
  Ctrl+Shift+J or G (F2).
- **In the view model:**
  - `CopyFormatCommand`, with its own path (P4), and `PasteFormatCommand` through
    `RunEditAsync`
  - the held `DocumentColors?`
  - `CanCopyFormat`, raised at every site that raises `CanFormat`: five attributes and one
    manual raise
  - `RunEditAsync` returning whether it applied edits
  - the status sentences from P3, P4, P6 and F1
- **The keys** go in both places, `MainWindow.xaml.cs` (guarded) and `app.js`, and as rows in
  `KeyboardShortcuts.cs`.
  - The webshell sends `formatPainter.copy` and `formatPainter.paste`, which are names outside
    `md.`, because copying is not a markdown edit.
  - The router cases them before its `md.` catch-all, which would otherwise send them to
    `ApplyMarkdownCommand` to die in `Enum.TryParse`.
- **The right-click menu** gets *Copy Format*, under `NeedsContent`, and *Paste Format*, under
  `Writes(NeedsContent(...))`, after the two color submenus.
- **F2.**
- **The cheatsheet** gets one sentence.

**FP-3. The brush, built with the rest (8.6).** One and a half to two days, most of it webshell state and the
hand check (8.3). It adds a `ToggleButton` in `MqToolToggleStyle`, checked while armed, after
the two color split buttons.

**Built 2026-12-04; Paul's hand check passed 2026-12-04.** As planned, with these details
settled in the building:
- The page shows the state and reports a release; the view model owns it
  (`MainViewModel.FormatBrush.cs`), so a tab switch, view switch, read-only tab and new copy put
  it down without the page knowing why.
- A click arms by copying the colors at the caret, as Copy Format does, and a click on an armed
  brush puts it down. Windows reports a double-click on its second press and sends no second
  click, so the first click arms the brush once and the double-click makes it stay.
- The pointer while armed is the crosshair. The WinUI WebView2 control shows only the pointers
  Windows itself has: a drawn brush and `copy`, which Chromium draws for itself on Windows, were
  both set by the page and never reached the screen.
- The editor losing focus does NOT put it down, against the plan: a click on the button takes
  focus first, so a blur disarm would be undone by the click itself. Nothing but the source
  pane's text can paint, so a brush left armed elsewhere does nothing.
- Only a left-button release over the text area paints, not the gutter or scrollbar.

**Documents.** These fold into WP-6 rather than a package of their own: the release-note
paragraph, a checklist section, and a line in the architecture paragraph.

### 8.6 Decided by Paul, 2026-12-04

1. **P2: a paste replaces the target's colors.** "Add" is dropped.
2. **P5: Ctrl+Shift+E copies the format and Ctrl+Shift+P paints it.**
3. **F3: no.** The color submenus stay off the Format menu, as the exploration chose. F1, F2
   and F4 carry the shortcuts instead.
4. **FP-3: built with the rest.** The brush follows FP-1 and FP-2 in the same piece of work.

The painter is built after WP-6.

### 8.7 Review log, 2026-12-04

One adversarial agent checked this addendum against the code. Everything it raised was
checked again in the source before being taken.

**Fixed in WP-4's code.**
- The nested fallback could write a span that took a color off. The outer span's color showed
  through, so nothing changed on screen.
- It now refuses instead.
- `None_where_only_a_nested_span_would_do_is_refused` pins the refusal. It fails when the old
  rule is put back.

**Changed in the addendum.**
- Copying from plain text no longer arms an eraser. That kept D6's rule that only None removes
  a color by intent (P3).
- P2's replace is now marked as the one exception to that rule.
- P3 now covers code blocks, skipped lines, table cells, authors' spans, highlights and nested
  spans.
- Copy has its own view-model path and a result type that carries a refusal (P4).
- The router names sit outside `md.` and are cased before its catch-all.
- F1 can tell a pick, a button click and the shortcut apart, and fires only after edits are
  applied.
- F2 and F3 say where their accelerator text is set.
- Monaco's bindings are listed with their platforms.
- The Ctrl+Shift+V claim is marked as inferred.
- Two asides describing other products' behavior were removed, under the repository rule.
- FP-1 went from half a day to a day, FP-2 from half a day to a day, and FP-3 from a day to
  one and a half to two days.

**Confirmed as written.**
- Ctrl+Shift+E and Ctrl+Shift+P are free in every layer.
- The in-flight guard exists.
- One result is one undo stop.
- `PaletteClasses.With` is the single override point.
- `CanCopyFormat` is feasible.
- The read-only handling of the right-click items is right.
