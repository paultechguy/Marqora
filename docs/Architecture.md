# Marqora architecture

This document covers how the pieces fit together and, more usefully, why several of them
are shaped the way they are. Most of the non-obvious decisions were forced by something
concrete, and those reasons are recorded here so they are not undone by accident.

---

## Layers

Dependencies point one way only. No concrete layer references another concrete layer; they
meet at the composition root in `src/PaulTechGuy.MQ.App/Program.cs`.

```
Domain          Markdown        foundations: models, and pure functions over text
   ^               ^
Abstractions       |            interfaces and DTOs
   ^        ^      |     ^            ^
Repositories Rendering Analysis Spelling Services   App
```

| Project | Holds | Deliberately does not |
|---------|-------|-----------------------|
| `Domain` | `AppSettings`, `MarkdownDocument`, `ZoomLevel`, enums | reference anything, including the BCL beyond primitives |
| `Markdown` | `MarkdownRegionScanner`, `LineMasker` — which lines a rule must keep out of, and how to blank the parts of a line that are not prose | hold state, touch the file system, or reference anything at all |
| `Abstractions` | every interface, plus event argument types | contain behavior |
| `Repositories` | atomic reads and writes, JSON and text | know about markdown or UI |
| `Rendering` | the Markdig pipeline and the source-line extension | touch the file system or UI |
| `Docx` | markdown to WordprocessingML: styles, numbering, tables, footnotes, equations | know about the WebView, or need one |
| `Analysis` | dead links, missing images, the style rules | rewrite anything |
| `Spelling` | the spelling analyzer, the skip rules, the seed list, the cache | know how to spell — that arrives as `ISpellingEngine`. See `Spelling.md` |
| `Services` | the document workspace, settings, recent files, file watching, the word list | reference WinUI |
| `Exporting` | the export jobs and what they assemble: the HTML page and its packaging, the Folio's page and shrinking | reference Windows (it is plain `net10.0`), start a browser, or know which front end runs it |
| `Imaging` | resizing a picture through Windows Imaging, for the Folio's shrink | know about documents |
| `WebRender` | the browser without a window: the headless host, the shell bridge and its transport, the paged PDF engine | reference WinUI |
| `Themes` | the color themes that ship, the slot list, the rules a theme must pass, suggested colors | reference anything; a foundation, like `Markdown` |
| `Ui` | the button and menu styles, the action row and the caption, for both windowed programs | know about settings, services or the app |
| `App` | window, view models, WebView bridge, the Windows spell engine | contain file or rendering logic |
| `Cli` | marqora-cli: the command tree, the verbs, reporting and exit codes | reference the app, or be referenced by it |
| `ThemeManager` | marqora-themes: making, checking and installing the user's themes | reference the app, or be referenced by it |

**`Markdown` is a foundation rather than a concrete layer**, which is why two concrete layers may
both depend on it. It has no state, no I/O and no references — every member takes and returns
strings and arrays — so it sits beside `Domain` rather than among the layers that meet at the
composition root. It exists because `Analysis` and `Spelling` both need the same answer to "which
part of this line is prose?", and a second copy of a fence scanner is a second copy to keep right.

**`Docx` referencing `Rendering` is the one exception to the layering**, and it is deliberate.
The Word export walks a parsed document rather than rendered HTML, so it needs the same Markdig
pipeline the preview uses - and it has to be the *same* one. The alternative was a second copy
of the extension list, which would drift: a document would render one way on screen and export
another, and nothing would catch it. `MarqoraMarkdownPipeline` in `Rendering` is that one
source; `MarkdigMarkdownRenderer` adds the source-line extension on top of it for the shell's
scroll sync, and the exporter takes it bare because it reads `Block.Line` off the tree directly.

The document colors follow the same rule now. They used to be written twice - in
`webshell/app.css` and again in `Domain/CalloutColors.cs` for `Docx`, which cannot read the
stylesheet - with a build script holding the copies together. They are the color theme's now:
`PaulTechGuy.MQ.Themes` holds one JSON file per theme, the host posts the palettes to the shell,
and `Docx` reads the same palette, so there is one copy and nothing to check.

Each layer registers itself: `AddMarqoraRepositories()`, `AddMarqoraRendering()`,
`AddMarqoraServices()`, `AddMarqoraSpelling()`. The composition root stays a list of intents.

---

## Tabs, and the one editor behind them

Every open document is a tab, but there is still exactly **one** WebView and one Monaco
editor for the source - two while a tab's source is split, both showing the same model (see
[Split source](#split-source)). What changes per tab is the model.

`IWorkspaceService` owns an ordered list of `MarkdownDocument` records plus which one is
active. The records are immutable, so a change replaces an entry rather than mutating it,
and callers address documents by an `Id` that survives a rename through Save As. Each
document on disk gets its own file watcher; untitled documents get none, because there is
nothing to watch.

In the shell, each tab owns a Monaco `ITextModel`. Switching tabs swaps the model on the
single editor and restores the view state captured when the tab was last left:

```js
rememberActiveTab();                       // saveViewState per half + preview scrollTop
editor.setModel(tabs[id].model);           // undo history travels with the model
editor.restoreViewState(tabs[id].viewState.top);
```

That is what makes undo history, selection and scroll position survive a tab switch.
Calling `setValue` on a shared model instead would be simpler and would throw all three
away, and re-tokenizing a large document on every switch is not free either.

Rendered HTML is cached per tab too, so returning to a tab does not re-run Markdig, mermaid
or KaTeX. A background tab still receives new HTML when its text changes, but is not
redrawn until it is shown.

Only the active document's folder is mapped to the `marqora.document` origin. The mapping
moves *before* the incoming tab's preview is injected, or its relative images would resolve
against the outgoing tab's folder.

Tabs can be open with none of them active. `File > Start Screen` calls
`IWorkspaceService.Deactivate`, which leaves every document as it was and `Active` null, so
`HasDocument` goes false and the landing page shows and the commands gray by the rules they
already had. The shell is deliberately not told: it keeps the last tab on its hidden editor, which
is why coming back to that tab finds the caret and scroll untouched. It also means a command that
reaches the editor has to check `HasDocument` itself, because a keyboard shortcut does not consult
`CanExecute` and would otherwise edit a document nobody can see.

### Split source

The source pane can show a tab's document twice, one half above the other, each scrolling on
its own. The preview never splits; in Split view it follows whichever half is active.

**Two editors, one model.** A second Monaco editor over the same `ITextModel`. Text, undo,
markers and the decorations the model owns - bookmarks, spelling, link findings - are shared
without any work. Caret, selection, scroll and the find widget belong to each editor. The bottom
editor is made the first time any tab splits, from `state.editorOptions`, and kept; an unsplit
tab leaves it holding no model, so a hidden half never answers events or keeps an old document
alive.

**`state.editor` is the active half.** That one rule keeps most of `app.js` correct untouched:
a command, a find, a caret report or a sync reads `state.editor` at the moment it runs and gets
the half the user is working in. A half becomes active when its editor takes focus - a click, a
right-click, a gutter click, a drop, F6 - or when a navigation lands in it. `setActiveHalf`
re-sends the caret to the status bar and the outline, lets go of any placement still settling
from the other half's scroll, and in Split view puts the preview under the new half.

**Wiring is split in two, because `addCommand` is global.** Monaco's standalone keybinding
service is shared by every editor, and `addCommand` registers its key with no editor condition:
registering the same key on the second editor would simply replace the first registration.
So `wireShell` registers every key, provider and page listener once, against the top editor,
and each handler acts on `state.editor` when it runs; `wireEditor(editor, half)` holds only the
per-editor subscriptions, and those that report to the host or move the preview stand down
unless their editor is the active one. Anything new that registers a key goes in `wireShell`.

**What is per editor.** Options go through `setEditorOptions`, which writes `state.editorOptions`
and both editors; writing one to `state.editor` alone leaves the other half behind. The
selected-text ink is an editor-owned decoration collection, not a model decoration, or one
half's selection would be inked in the other. The wrap-glyph overlay has a layer per half. View
state is saved per half (`tab.viewState.top` / `.bottom`). A whole-document rewrite
(`replaceAllText`, `setTabText`) puts back the caret and scroll of every editor showing the
model, not only the active one.

**Navigation picks a half.** `navigationEditor()` returns the active half, or the top one when
the source has never been worked in on that tab - a tab opened in Preview view has no "last
half" to go back to. The outline, Find All, bookmarks, Go to Line's host paths and Ctrl+Home /
Ctrl+End all land through it, and take the keyboard only when they always did.

**The grip, the bar, the room.** Unsplit, the editor sits below a 16px band holding the grip - a split-window button above the scroll bar -
so the grip never covers the scroll bar's thumb, the overview ruler or the find widget. The band
goes while split. A half can be dragged down to one line (`minimumHalfHeight`: the editor's top
padding plus a line); dragged past that, it fades, and letting go closes the split keeping the
half still showing. A resize or a zoom never closes a split: `clampSourceSplit` moves the bar so
both keep their line. The page reports `sourceSplitChanged` with whether there is room, which is
all the host keeps: the check mark on View > Split Source and whether it is lit.

**Keys.** Ctrl+\ and Ctrl+Shift+\ match the backslash by the key that types it (keyCode 220,
`VK_OEM_5`) on both sides, not by its place on the keyboard. F6 cycles the panes on screen and
reports `paneFocused` for the preview from the keyboard as well as the pointer. Each key is
answered twice, in `HOST_SHORTCUTS` and the window's accelerators, as every key is.

**Go to Reference** is resolved in C#, by `ReferenceResolver` in `PaulTechGuy.MQ.Rendering`,
against the same Markdig parse the preview is drawn from, so an anchor resolves exactly when
clicking it in the preview would and a code span is never a link. The page sends the live text,
the caret and the text's version; the answer comes back with the version, and the page drops one
that no longer matches. In one source pane the caret moves to the target, as Find Next moves
it, and the pane is never split for it. In a split source the target is revealed in the *other*
half, and the active half and its caret are left alone, unless the `GoToReferenceInOtherHalf`
preference is off; the host reads it as it answers and tells the page which, so the page has no
copy of it to keep in step. In place, F12 at the place the last F12 landed goes back to where it
came from without asking the host, so F12 swaps between a use and its definition. **Go to Next
Use** (Shift+F12) is `ReferenceResolver.NextUse`: the use after the caret's own, or the first
from a definition; in the other half, the page sends where that half's last use was, so each
press steps on while the caret stays put. The anchors it knows - generic
attribute ids included - are the ones link checking judges `#links` against, so the two never
disagree.

### Session persistence has one sharp edge

Open documents are recorded in settings so the next launch can restore them. Closing the
window closes every tab, and each close would rewrite the session with the shrinking list,
leaving an empty one behind — so the session recorded during the run is the one worth
keeping. `MainViewModel.BeginShutdown` freezes persistence before the tabs are closed, and
`CancelShutdown` unfreezes it if the user cancels at a save prompt.

## The single-WebView design

Both panes live in **one** WebView2, not two.

Scroll synchronization is the reason. Keeping the editor and the preview in the same
JavaScript context makes syncing a local calculation on one frame. Split across two
controls it becomes a round trip through the host on every scroll event, which visibly
lags and jitters.

The native window still owns everything a user recognizes as the app: Mica, the extended
title bar, the menu bar, dialogs, the file pickers, theming and drag-and-drop. The WebView
holds only the document surface.

### The bridge

`IPreviewHost` is the contract; `WebViewPreviewHost` implements it over WebView2. Messages
are JSON envelopes, `{ type, payload }`, in both directions.

```
host -> shell   openTab, activateTab, closeTab, updatePreview, setTabText, clearSurface,
                setViewMode, setTheme, setZoom, setScrollSync, setWordWrap,
                setLineNumbers, setShowWhitespace, setWrapGlyph, setSplitterPosition,
                scrollToLine, focusPane, editorCommand, requestSelection, insertText,
                insertReference, requestReference, replaceText, requestEditContext, applyEdits,
                setDiagnostics, clearDiagnostics, setSpelling, clearSpelling,
                setLinkFindings, clearLinkFindings, setLinkTargets,
                setReview, revealComment, captureComment, requestReviewHtml
shell -> host   ready, editorTextChanged, zoomChanged, splitterMoved, linkActivated,
                command, paneFocused, stats, selectionCopied, contextMenu, referenceRequested,
                imagePaste,
                editContext, caretState, log, commentRequested, commentActivated,
                reviewHtml
```

`requestEditContext` and `editContext` are the authoring pair: the host asks for the live
selection and gets it back with the lines around it, because its own copy of the document trails
the editor by a debounce interval. How many lines is the request's `scope` — the selection and a
line either side, or the whole document for a command that has to read structure rather than
text. List indenting is the only thing that asks for the second: the parent item, the subtree
that travels with a move, and the fences that say which lines are code are all at unknown
distances, and a window a scan can run off the edge of is worse than none, because reaching that
edge is indistinguishable from reaching the end of the file.

The reply carries Monaco's version id, and `applyEdits` hands it back. A batch computed against
text the user has since typed over is dropped rather than written at offsets that have stopped
meaning anything — every edit is an absolute range against the document the host was shown, and
the keyboard does not wait for a round trip. That stayed theoretical while every authoring
command was a deliberate chord; `Tab` auto-repeats.

The reply says which document it is as well, and `applyEdits` drops a batch whose document is no
longer in the editor. Each model counts its own versions, so two tabs can stand at the same number.

`imagePaste` is the odd one: it carries no payload at all. The shell sees a paste it decides is
an image, stands down, and says so; the host then reads the Windows clipboard itself. What the
page can see is the browser's own re-encode of a bitmap, and a copied file's path it cannot see
at all - so reading it on the host side is what keeps an Explorer copy byte-exact and keeps
several megabytes of screenshot off the bridge.

The last six of those draw what is wrong with a document, and they are three messages rather
than one because the editor draws them two different ways. `setDiagnostics` carries Monaco
markers, which is right for the style rules: they are advisory, the formatter fixes all of them
at once, and there is nothing to offer per occurrence. `setSpelling` and `setLinkFindings` carry
decorations, because a misspelling and a dead link each have a repair that only makes sense one
at a time — which word was meant, which heading or file was meant — and a repair belongs on the
right-click menu. Both report what the pointer is over through `contextMenu`, and the host
builds one WinUI menu from the answer. A marker's own hover was rejected for both: it repeats
what the squiggle already said and carries a "No quick fixes available" line that is untrue in
an app that registers no code action provider.

`setLinkTargets` is the other push of the group and exists for a plainer reason: the page cannot
read a disk, and completing a relative path means knowing what is on one. The host lists the
document's folder and one level below it - capped, off the UI thread - on tab activation, after
writing an image, and when a save moves the document. Pushing rather than answering a request
keeps the completion popup instant and avoids making this the first thing on the bridge that
needs a reply.

Tab-scoped messages carry the document id, and `editorTextChanged` reports which tab was
edited, so a slow render arriving after a tab switch updates the right document.

Two details worth keeping:

- **Messages sent before `ready` are queued.** Opening a file from the command line
  otherwise races the shell's start-up and the document silently never appears.
- **`log` forwards the shell's JavaScript errors into Serilog.** Script errors inside a
  WebView are invisible otherwise. Nearly every bug found while building this was diagnosed
  from the log rather than a debugger.

### Rendering flow

The host owns rendering. On each debounced keystroke the shell posts the text, Markdig runs
on a background thread, and the HTML fragment goes back. The shell swaps `innerHTML` and
runs mermaid, KaTeX and highlight.js over the result.

Markdig is not asked for a full HTML document, only a fragment, so the page, its scroll
position and Monaco's state all survive an update.

### Heading numbers are per document, not per app

Heading numbers are written into the rendered copy by `HeadingNumberPass`, never into the
markdown, and the outline panel reads the outline that same render produced — which is why a
section called "2.3" in the preview is called "2.3" in the panel without either of them
asking the other.

The level to number from is a preference, but *what this document is numbered with* is not.
`MainViewModel._numberingOverrides` holds an answer per document id, and
`HeadingNumbers.Effective` combines the two: no entry means the preference stands, and an
entry is a reader having decided about one document. The case it exists for is someone else's
document that writes "1.2 Scope" into the heading text itself, where Marqora's numbers appear
beside the author's and the two disagree from the first skipped section onward. It is a
reading convenience rather than a preference, so nothing is written to disk and
`RemoveTabAsync` drops it with the tab.

The override names a level rather than a yes or no, because the disagreement is usually about
one level rather than about numbering at all: an author who started counting at `##` against a
preference that starts at `#` is off by a component on every heading, and the repair is to move
where the count starts. *View, Heading Numbers* is four rows — Off, and one per level — with
Alt+Shift+1 to Alt+Shift+3 naming a level directly and Alt+5 toggling the numbers off and back
on. Three levels and no more, mirroring the preference; Alt+Shift+4 keeps its older meaning of
*go to the outline*, so the digit in one run is a heading level and the digit in the other is
the fourth member of Alt+1 to Alt+4.

Alt+5's *on* is the one part that needs state beyond the current answer. `DocumentNumbering`
carries a `Chosen` level beside the `Current` one, set only when a reader names a level, so a
document moved to `##` and then switched off returns to `##` rather than to the preference —
`HeadingNumbers.SwitchedOn` holds that rule.

With no `Chosen` level, *on* drops the dictionary entry rather than writing the preference's
value into one. Those two are identical at the moment they happen and stop agreeing the next
time the preference moves: copying would freeze the document at whatever the preference said
during an off-and-on round trip, which is a document that has silently stopped following a
setting nobody touched. Dropping it leaves the document where it began. The exception is a
preference of `Off`, which names no level to rejoin, so `SwitchedOn` starts that document's
count at the first heading and it is an override from then on.

Everything flows from `RenderAsync` asking `NumberingFor(documentId)` instead of the
preference, so the preview and the outline move together. The exports that take their markup
from the live preview — HTML, PDF, print, Copy as Rich Text — follow for free. The two that
render for themselves have to ask: the Word export passes the active document's answer to
`IDocxExporter`, and a Folio settles every document's answer into a dictionary keyed by path
*before* its first render, so one contributor's self-numbered chapter does not unnumber the
other eleven.

One consequence worth knowing. `ReapplyHeadingNumberingAsync` — which exists because the
Preferences window applies live and calls in on every change — used to guard on a single
`HeadingNumbering` field for the whole workspace. Once two tabs can legitimately disagree,
that field can only be right about one of them, so it is a dictionary keyed by document id
too, written by `RenderAsync` on the way past. A document with no entry has never been
rendered and is skipped: its first render reads whatever is current then.

---

## Scroll synchronization

A custom Markdig extension (`SourceLineExtension`) stamps every block element with
`data-src-line`, the zero-based markdown line that produced it.

The shell builds a monotonic map of `line -> vertical offset` from those attributes and
interpolates between entries. Editor position converts to a fractional line through
`getTopForLineNumber`, and back the same way.

The naive alternative, matching scroll percentage between panes, drifts badly the moment a
document mixes prose with tall content: one diagram is a screenful in the preview and three
lines in the source. Line mapping is immune to that.

A `syncOwner` flag, cleared after two animation frames, stops the two panes from echoing
each other into a feedback loop. The editor's scroll handler ignores everything while the
preview owns the sync, so a real source scroll landing in those two frames is told apart from
the echo by the position `placeSourceFromPreview` sent the editor to, remembered in
`missedSourceScroll`, and synced once ownership clears.

### What the panes are lined up on

A source line and how far down its pane it sits - not the top line. Lining up the tops
guarantees only the top row of each pane, and every row below it drifts by the difference in
height between the panes over that stretch. The source wraps where the preview does not, and
the preview grows a table where the source has a few lines of pipes. A file hard-wrapped a
little wider than the source pane runs nearly twice as tall in the source as in the preview, so
with the tops aligned the line being edited three-quarters of the way down the source sat well
above its block in the preview, or off the top of it.

So the anchor is where the reader is looking:

- **The caret, while it is on screen.** Its line goes at the same fraction of the preview's
  height as it has in the source's. That is the row that has to agree while typing, and every
  caret move - a click, an arrow, Find Next from the find widget - places the preview.
- **A reading line otherwise**, a third of the way down both panes, for wheeling with the caret
  scrolled away. Near the start of the document it rises to meet the top, reaching it at
  `scrollTop` 0, so a document read from its beginning shows its beginning in both panes.

The two disagree by exactly the drift the anchor hides, so switching the moment the caret left
the pane would jump the preview. `caretWeight` hands one over to the other across a band a
quarter of a pane *outside* the edge, where the blend is between the two preview positions they
produce rather than between two lines. Outside and not inside, because arrowing down a long
document keeps the caret on the bottom row, and that row is still the one being edited.

A document *shorter* than its pane never scrolls, while its preview can still run to many
screens, because eleven images are eleven lines of markdown. The caret is always on screen
there, so it is always the anchor, and no separate rule is needed.

The preview's side of the sync reads the same rule from the preview: the caret's block found in
the preview, and the source scrolled to put the caret at the same height. Wherever the caret
alone decides, that is the exact inverse, so wheeling one pane and then touching the other snaps
nothing back.

### The end of the document

The caret needs nothing special. The preview's 60vh of bottom padding lets its last block rise to
wherever the caret is, so arrowing down to the last line leaves the last block level with it.

The reading line does. Both panes go on scrolling after the document has run out, and by
different amounts: a five-line cushion in the editor against 60vh of padding in the preview.
Lined up by the reading line alone, a preview that ran taller than its source over the last
screen still had its last lines below the fold when the source ran out. Carrying the editor's
cushion across in proportion fixed nothing that showed, because the cushion is small: the
preview's scroll bar stopped well short of its bottom, and that looked like a bug.

So over each pane's last screenful of scroll, `endPull` slides the other pane's placement
toward the other pane's bottom, reaching it when this pane reaches its own. Both scroll bars
finish together, whichever pane is wheeled, and at the bottom the preview shows its last lines
with its padding below. It is spread over a screenful rather than spent in the cushion, so the
preview never leaps through its padding on the wheel's last notch, and it is weighted by how far
the source scrolls - wheeling the cushion below a document that fits its pane must not drag the
other pane along, because there the caret is the anchor and it has not moved.

It pulls the caret's placement as well as the reading line's: pulling the reading line alone left
the usual case, a caret on screen after clicking into the text, lined up on the caret, with the
preview's last lines still out of sight. But while the caret has a say, pullToBottom stops
where the caret's line would go above the top of the pane, less a tenth of it. An earlier design
eased the whole preview toward its end with no such limit; with a source much taller than its
preview over the last screenful, that pulled the block being edited off the top of the preview.
Near the end of a document the caret is near the bottom of the pane, so the limit seldom binds.

`scrollBeyondLastLine` is off, and the cushion is `padding.bottom` instead. Monaco's own version
of the option is a whole viewport of blank: the last line can be scrolled to the top of the
pane, so a wheel at the end of a document buys a full screen of nothing with a document still on
show beside it. The reason anyone wants the option is much smaller than what it gives - room to
work on the last line without it sitting on the frame - and a fixed cushion is that room exactly.
The cost is that `scrollToLine` can no longer lift a heading in the final screenful to the very
top of the source pane.

### Keeping the preview's place through a reflow

`scrollTop` counts pixels into one particular layout, and the preview does not keep one layout
for long: the pane changes width whenever the view mode changes, the splitter moves, the outline
panel opens or the window is resized. A paragraph that wrapped over four lines beside the source
takes three across the whole window, so everything below it moves up while the number stays where
it was - the pane has not scrolled and is nevertheless showing somewhere else. Clicking a heading
in the outline and then switching to preview view is where that reads worst: the heading is at
the top because the user asked for it there, and widening the pane slides it off.

So the preview remembers a block rather than a distance. `capturePreviewAnchor` records the last
block starting at or above the fold - the element the top of the pane is inside - together with
how far the pane is scrolled past its top, and `restorePreviewAnchor` measures that same element
again once the new layout has settled and puts the pane back the same distance past it. A heading
lifted to the top is the case where that distance is zero; everything else keeps the partly
scrolled line it had, so nothing jumps that did not need to. The distance is scaled by what the
reflow did to the block's own height, because the block is the thing that reflowed: keeping the
pixel count instead walks the fold down a shortening paragraph, and on a tall one it walks clear
out of the paragraph and into the next, which is the single thing remembering the block was meant
to prevent. Nested blocks share an offset - a
list and its first item - and the later of the two is taken, which is what stops a screenful in
the middle of a long list anchoring to the line the list began on.

The anchor is taken in the preview's own scroll handler rather than read at each reflow, because
a window resize is only announced once it has happened: by then the old layout is gone and there
is nothing left to measure. Map entries carry their nodes, so keeping it current costs a binary
search rather than a walk of the DOM.

`reanchorPreview` decides which rule places the pane, and it is the answer the rest of this
section gives: while the panes are tied together the editor is the stable side and
`syncEditorToPreview` places the preview, so the anchor is consulted only where nothing else
will - the preview on its own, or a split with sync switched off. Both routes into it are
deliberate. `setViewMode` asks a frame after the switch, by which time the new width has been
through a layout pass and Monaco has been laid out, and nothing is seen moving because a frame
requested from there still runs before that layout is painted. The `ResizeObserver` on the
article asks for everything else: a splitter drag, a window resize, a zoom step, an image that
finished decoding.

A node the article no longer holds has been replaced by a re-render, and measures zero wherever
it went, which would send the pane to the top of the document. The line it was built from is
carried beside it for that case, and the map the new DOM produced answers instead.

### Changing the view mode

A view mode change is the one moment both panes move at once. The pane that stays gets the whole
window, so it reflows; the pane that goes is `display: none` and measures zero from then on.
Neither of `reanchorPreview`'s two rules covers that by itself - the editor cannot be asked where
it was once it is hidden, and the preview's pixel count means a different place at the new width.

So the position is read while the old layout is still standing, kept as a line rather than a
distance, and applied once the new one has settled. `captureModeSwitch` runs at the top of
`setViewMode`, before the attribute that changes the grid, and it is the reason the two sync
functions are each split in half: `sourcePlacement` and `previewPlacement` measure a pane,
`placePreviewFromSource` and `placeSourceFromPreview` put the other one under what was measured.
Split them and the measurement can be a frame older than the placement; keep them together, as
they used to be, and it cannot.

Which pane is read is what the mode answers.

Going *into* preview view, the source is what the reader was steering with, so the preview lands
where split view's own rule would have put it at the full width. Not an approximation of that
rule - the same expression, evaluated against the new layout: the caret or the reading line at
the fraction of the pane it had, blended across the handover band, pulled toward the bottom in
the last screenful. That is what makes the switch invisible in the case that matters, where the
two panes were already showing the same thing and one of them is now the only one.

Coming *out* of preview view, the reading was done in the preview, so the source is the side that
gives way and scrolls to meet it, and the preview keeps the place it had. The alternative is what
used to happen: the editor stayed where the reader left it several minutes and a chapter ago, and
the preview snapped back to meet it, throwing away everything read in preview view.

The placement is held for two frames rather than spent by the first caller, because two separate
things ask for the pane to be put back after a switch. `setViewMode` asks a frame later, and the
`ResizeObserver` asks when it sees the article change width - and observer callbacks run *after*
animation frame callbacks, so the second would otherwise overwrite the first a moment later with
the block anchor. Both are answered from the same frozen line instead, which is exactly why the
halves are worth separating: applying one placement twice, against two layouts, lands in the same
place both times. By the second frame the scroll it produced has been through the preview's
scroll handler and the block anchor has been taken from it, so the ordinary rules now agree and
the freeze can go.

What outranks it is anything that deliberately puts a pane somewhere: a heading clicked in the
outline, a result picked in Find All, a jump to either end of the document, a hand on the wheel.
Those arrive *after* the switch by design - the host moves to a view that can show what it is
about to point at, and points at it a message later - so each of them calls `cancelModeSwitch`
first. A frozen line is an inference about what the reader was looking at, and a click is not an
inference.

One thing that looks like a hand on the wheel is not. `setViewMode` asks Monaco to lay the
editor out as soon as the grid has changed, and Monaco answers from inside that call, before it
returns, with its scroll-changed event: the pane has gone `display: none` or come back from it,
with word wrap on every line re-wraps either way, so the scroll height changes and Monaco puts the
top model line back where it was, which changes `scrollTop` too. The editor's scroll handler
could not tell that from a wheel. It canceled the switch and placed the preview under whatever
line the editor had been left on - on the way out of preview view, wherever the reader was a
chapter ago, so the preview scrolled back up to meet it; on the way in, the same cancel left the
carried line unused, and the switch looked right only because the block anchor was carrying it.
`layingOutForModeSwitch` is set for the duration of that one call and the handler lets those
events pass. It is a flag around a synchronous call rather than a check on the event's fields,
because the event does not say why it fired: a re-wrap and a wheel both change `scrollTop`.

One more arrives after the call, once the pane has rendered: Monaco measures the width of the
lines it drew and reports the scroll width it found, and the top line has not moved. While a
switch is settling the handler ignores any event that leaves `scrollTop` alone, because canceling
on one of those put the preview back under the source's rule, a few pixels from where the anchor
had it. Outside that window they are handled as they always were.

With sync switched off none of this happens. The panes are independent, a mode change is not the
moment to tie them together, and each keeps its own place.

### Walking the switch by hand

Nothing automated sees any of this - the shell is exercised only by running the app - so a change
anywhere in this section is checked by walking the table below: six transitions, each with sync
on and off, from each of the ways a position gets set. It takes a few minutes with a long
document that has a tall table or diagram in it to land the fold on.

Set the position, switch, and look at both panes before touching anything else.

| From | To | Sync on | Sync off |
|---|---|---|---|
| Split | Preview | The preview lands where split view's own rule puts it under the editor's anchor line, so if the panes already agreed nothing visibly moves. | The preview keeps the block at its fold, reflowed wider. |
| Preview | Split | The preview keeps the block it was showing, reflowed narrower, and the editor scrolls to meet it. Nothing read in preview view is lost. | The preview keeps its block; the editor stays where it was. |
| Split | Source | The editor keeps its top line at the wider width. | The same. |
| Source | Split | The preview reappears under the editor's anchor line. | The preview reappears on the block it showed before it was hidden. |
| Source | Preview | The preview lands under the editor's anchor line. | The preview reappears on its own block. |
| Preview | Source | The editor scrolls to meet the preview. | The editor stays where it was. |

Run the table from each of these starting positions, because they exercise different halves of
the placement:

- **A heading clicked in the outline.** Puts the block at the top exactly, offset zero: the
  sharpest test of the anchor, and the case this section was written for. In preview view the
  hidden editor cannot follow the click, so the switch back to split has to place the editor from
  the preview and never the other way round.
- **The wheel, stopped part-way through a paragraph.** A fractional offset the reflow has to
  scale.
- **Ctrl+End in either pane.** The end of the document, where the last block has to rise to the
  caret and the end pull is in play.
- **A Find All result.** The editor is centered on a match, and in split view the preview has
  followed it.

And two things that are not positions:

- **Switch twice, fast.** Split to preview to split before anything settles. The second switch's
  placement must not be cleared by the first switch's timer.
- **A document shorter than the pane** with a preview taller than it, such as a page of images.
  The caret carries the position there, and the preview must follow it into preview view.

With the source split, the editor in this table is the active half. Run the Split rows once
more with the bottom half active and the top half scrolled somewhere else: the preview must land
under the bottom half, and the top half must not move.

### Following scrolling instead of the caret

Everything above describes *Follow the caret*, which was the only behavior before Preferences
offered a choice. The default is now *Follow scrolling* (`ScrollFollowMode.Scrolling`, sent in
`applyPreferences`), for a reader who finds the preview moving a step for every arrow key
distracting while the source itself stands still.

In that mode the caret has no say in the placement: `sourcePlacement` and `previewPlacement` both
give it no weight, so either pane is lined up on the reading line alone, and the two stay each
other's inverse. The preview is placed when the source's top line moves and otherwise left where
it is, except that `keepCaretInPreview` moves it the least it can to keep the caret's line
between margins a tenth of the pane from each edge. It works from where the preview is rather
than from a fresh placement, so moving the caret back up after a nudge leaves the preview still,
and it fades out over the caret handoff band beyond the source's edge, so wheeling the caret away
does not pin the preview to it.

What keeps this from jumping is which events place afresh. A fresh placement throws a nudge
away, so only a source scroll that moved the top line, a tab being brought up, and the setting
itself changing do it, and `syncEditorToPreview` nudges after every one. Everything else keeps
the preview's own place and then nudges: a caret move, a scroll event that only changed the
scroll height (Enter, a re-wrap), a re-render after an edit (by the line at the top of the
preview, as with sync off), and every reflow through `reanchorPreview` (by the block anchor).
Leaving split view for preview view keeps the preview's place too, because in this mode that
place is already the one the reader wanted.

---

## Why mermaid runs in an iframe

This is the least obvious thing in the codebase and it is not decorative.

Monaco installs a global AMD `define`. Mermaid's diagram chunks embed several vendored
libraries, and one of them, `fastdom`, tests only:

```js
typeof define == "function" ? define(function () { return c }) : /* CommonJS path */
```

It never checks `define.amd`. With Monaco's loader present it registers an anonymous
module, and Monaco's loader rejects that outright: *"Can only have one anonymous define call
per script file."*

Three fixes were tried and rejected:

1. **Delete `define.amd`.** Fixes KaTeX and dayjs, which do check the marker. Does nothing
   for fastdom, which does not.
2. **Hide `define` while mermaid loads.** Works, until Monaco lazy-loads something in the
   same window and dies on a missing `define`. Monaco's markdown tokenizer fetches a grammar
   for *every fenced code language in the document*, at moments driven by document content
   and scrolling. There is no safe window.
3. **A tolerant `define` shim** that forwards named modules and swallows anonymous ones.
   The anonymous registration is exactly how those bundles publish their exports, so
   swallowing it leaves consumers holding an empty object.

The working answer is to stop the two module systems sharing a page. `webshell/mermaid-frame.html`
is a same-origin frame with no loader in it, so every bundle takes its ordinary browser path.
The shell reaches straight into `iframe.contentWindow` and copies the finished SVG back.

The frame is positioned off-screen rather than hidden, because mermaid measures text to lay
diagrams out and a `display: none` document has no layout to measure.

A consequence worth stating: **preview code highlighting uses highlight.js, not Monaco's
colorizer.** Reusing Monaco would have been one less dependency, but it would put grammar
fetches back on the critical path of the problem above.

---

## Screen and output

**Dark mode is a screen setting.** Everything that leaves the app is light, whatever the
window is showing: print, PDF, Export to HTML, a Folio, Export to Word, Copy as Rich Text,
Copy as PNG, Copy as SVG, a shared review page, the cheatsheet's print, and a diagram
pop-out's print, PDF, HTML file and copies. They land on white paper or in somebody else's
white document, and a dark rendering there is pale text on white.

For most of the page this needs nothing special, because colors come from the stylesheet and
the stylesheet can be told. The print block in `app.css` pins the light palette; the HTML
export, the review page and the Folio write `data-theme="light"`; `RenderedHtmlPackager`
resolves the light `:root` for a clipboard fragment; and `withInlineStyles` flips the page
to light while it measures what to inline. Two things are not reached that way.

**Diagrams.** Mermaid bakes its colors into the SVG it draws, so no rule can recolor a dark
diagram. A light one has to be *drawn* light. `webshell/diagram-output.js` is a second
mermaid, in a sandbox frame of its own, configured light once and never re-themed. While the
app is dark each rendered diagram in the preview carries two drawings: mermaid's dark one,
which the screen shows, and the light one beside it in a hidden `.mq-diagram-output`
wrapper (`attachOutputCopy` in `app.js`). Then:

- **Print and PDF** take the light drawings through `requestPrintHtml`, which waits for the
  last of them and hands the paged engine the preview's markup through `outputMarkup` (decision
  3 below). The classic engine, the fallback, still prints the live page: its print block hides
  the dark drawing and shows the light one, the same way it turns the text light, so nothing on
  screen moves, after `prepareForPrint` has sent the page shape and waited for the last light
  drawing.
- **On paper a diagram is never taller than one page.** The browser cannot split an SVG
  across pages, so the print block sizes it explicitly: page width at most, no wider than
  mermaid drew it, and no taller than one page. The page is given as a *shape*,
  `--mq-print-page-ratio` (printable height over width, from `PrintArea.Ratio`, sent by
  `prepareForPrint`; Letter with one-inch margins otherwise), and the limit is that ratio
  times the column's laid-out width in container units. Not inches: Chromium lays a printed
  page out wider than the paper and scales it down, by a third at least, so an inch in print
  layout is not an inch on paper - a 9in limit printed under six. A diagram straight after a
  heading leaves room for the heading too (`--mq-print-diagram-room`): headings are kept with
  what follows, so a full-page diagram dragged its heading onto a new page and then moved on
  without it, leaving a page with only the heading on it. The block
  is a plain block on paper, not the screen's flex row, and the light drawing's wrapper is a
  plain block too - a first version stepped it out of the layout with `display: contents`,
  and a tall diagram printed an inch wide below a page and a half of empty gray. The pop-out
  applies the same limit through `diagram.css`, with the height set by script before it
  prints.
- **Export to HTML, Copy as Rich Text and the review page** serialize a clone of the preview
  through `outputMarkup`, which puts each light drawing where its dark one was. Only the `<svg>`
  is exchanged, so a review's diagram comment numbers, which live in the same block, survive.
- **Copy as PNG and Copy as SVG** (and the PNGs Word and Copy as Rich Text put where a diagram
  was) take the light drawing by hash with `outputSvgOf`.
- **A Folio** renders its documents off-screen with the light mermaid alone.
- **A diagram pop-out** is handed both drawings, shows the dark one, and prints, exports and
  copies the light one; the paged engine is given the light drawing alone, as a `pre.mermaid`.
- **The cheatsheet** carries both drawings the same way, and hands the paged engine its markup
  with the light ones in place (`requestPrintHtml` in `cheatsheet.js`).

In light mode there is usually one drawing, already the light one, and no wrapper. The exception
is an export theme that differs from the screen's (see *Color themes* below): then the drawing
that leaves the app is a different one in light mode too, and it gets the same wrapper
(`needsOutputCopy` in `app.js`).

**Code highlighting.** The token colors are the color theme's syntax slots. `webshell/syntax.css`
maps highlight.js's classes onto them, in GitHub's groups, and replaced the two GitHub
stylesheets that used to be switched between for light and dark. The slots follow `data-theme`
like every other theme color, so print and `withInlineStyles` need nothing special for code.

Three decisions worth keeping:

1. **Two mermaid instances, not one switched back and forth.** The first attempt re-themed the
   preview's mermaid for each light render and back again. Every other render then had to be
   fenced off from that window, the print had to swap drawings in the live page and back, and
   the pop-out had to do the same with an acknowledgement. Each piece worked; together they
   were the rule spread over three tricks. A separate light instance makes the rule a fact
   about one object.
2. **The author's theme wins.** Light is the *default* for output, not an override. A
   definition that names its own theme, by an init directive or frontmatter config, is drawn
   that way in output too: it was a choice somebody made on purpose. Color themes do put an
   init directive in front of a definition, to give it the theme's colors, but never in
   front of one that names its own theme, and after frontmatter rather than before it,
   because frontmatter has to come first.
3. **Print and PDF are a view of their own, laid out by Paged.js, fed the print markup.** This
   reverses an earlier decision - that print is the live page, not the HTML export printed in
   a hidden view - and keeps every reason that one was made, because what the hidden view is
   given is not the HTML export:
   - It is fed `requestPrintHtml`: the preview's own markup through `outputMarkup`, with the
     light drawings, laid-out math and the "not shown" chips. The export's restored remote
     pictures never reach it, and `print.html` carries the shell's content policy verbatim, so
     a chip's hidden picture is not fetched. *Offline by default* holds.
   - Relative pictures are answered by the preview's own `marqora.document` handler, so a
     picture in the PDF is the one on screen, and nothing is embedded or linked.
   - It is posted to the page as a message, not navigated to, so `NavigateToString`'s limit
     never applies; and it is wrapped in `.mq-preview` under the paper spec, so it paginates
     at the spec's sizes, not a 16px body.

   What it buys is what the live page could not do: true size, page numbers, a cover and
   contents, footnotes at the page foot, a tagged PDF with an outline, and one layout for the
   PDF and the printout. The cheatsheet and a diagram pop-out print through it too, so all
   three agree by construction. The live page remains as the classic engine, the fallback when
   the paged one cannot finish and a Preferences switch for one release (`PagedJobs`).

The cheatsheet's print now waits for its light drawings (`whenOutputReady` in `cheatsheet.js`),
which closes the one gap this section used to record.

---

## Color themes

A color theme decides how Marqora colors markdown: headings, links, callouts, tables, code and
its syntax, lists, quotes, highlights and mermaid diagrams. **One theme is in force for the
whole app**, chosen from the toolbar gallery, `View > Color Theme` or Preferences. It is a
setting, like Light/Dark, not something a document carries: no file is ever written to record
it, and a markdown file looks as it always did in any other editor. Exports use the theme too,
in its light palette, unless Preferences names a different theme for exports.

The page itself is not part of a theme. Every theme draws on the same neutral page and body text
(`--mq-bg` and `--mq-text` in `app.css`), so a theme colors what sits on the page and nothing
prints a page of ink.

### One copy of every document color

Themes live in `PaulTechGuy.MQ.Themes`, a library with no dependencies, one JSON file per theme
under `Themes/`, embedded at build time. The file name is the id. `ThemeCatalog` lists them
Default first and the rest by name, falls back to Default for an id it does not know, and fills
any gap in a theme from Default, logging what it filled. That forgiveness is not for the themes
that ship: the tests hold every one of them to an empty problem list.

`ThemeSlots.cs` is the only place slot ids are written: 68 per mode, each with what it colors
and, for text, what it is read against and the ratio it needs. Everything else is checked
against that list rather than copying it. The stylesheet reads `var(--mq-theme-<slot>)` and
declares none. A test fails if any CSS names a slot that does not exist, and the slot table and
skeleton in `docs/ColorThemes-Authoring.md` are generated from the list
(`build/Update-ThemeSlotTable.ps1`).

That retired the one duplication the app used to check rather than remove. The callout colors
and the highlight yellow were written in `app.css` and again in `Domain/CalloutColors.cs`, for
the Word export, held together by a build script. They are slots now, read by the preview and
Word alike, and the script is gone.

**Every value is opaque `#rrggbb`.** Word's shading has no alpha and the rich-text clipboard
drops `rgba()` and `color-mix()`, so a tint is written already blended over the neutral page.
Because the page is fixed, that blend is exact.

### Getting colors into the page

The host posts every palette in `OnShellReady`, ahead of anything queued, along with the
screen theme and the export theme. So the theme is in place before the first tab opens, and
again on a page rebuilt after a crash. A change afterwards is a small message naming an id.

`webshell/color-theme.js`, shared by the shell and the cheatsheet, writes one `<style>`:

```text
:root                          the screen theme's light palette
:root[data-theme="dark"]       the screen theme's dark palette
@media print { :root, ... }    the export theme's light palette
```

It is keyed on `data-theme`, the same way `app.css` keys its own colors, rather than holding
"the current mode". A mode switch then needs nothing, and that is load-bearing:
`withInlineStyles` measures the clipboard copy after setting `data-theme` to light, and a
current-mode block would have handed it the dark palette. For that moment it also puts the
export theme on screen, because the copy is an export.

It is a stylesheet rather than `style.setProperty` on the root, which is how the accent arrives.
An inline property outranks every rule, so a print block could never re-point it, and the
accent's screen/print pair, multiplied by sixty-odd slots, would have put the whole slot list
into `app.css` twice.

Marqora's teal is not a theme color. It belongs to the app: the outline row, the Find All tint,
the cheatsheet, and the marks the preview draws to talk to the user (find hits, review marks,
focus outlines). The cheatsheet's examples are a different matter: they show the color theme on
screen, so a heading or a callout there looks the way it will in the reader's own documents, and
its print takes the export theme's light palette like every other output. It follows a theme
that is chosen, through `SettingsChanged`, and not the gallery's hover, which previews the main
window alone. Its diagrams take the theme's colors through the same `themedDefinition` the
preview uses, which lives in `color-theme.js` so the two pages cannot drift.

### Diagrams

Mermaid bakes colors into the SVG, so a theme reaches a diagram by changing what mermaid is
given. `themedDefinition` puts `%%{init: {"theme": "base", "themeVariables": {...}}}%%` in front
of the author's definition, built from the eight diagram slots. `base` is the theme mermaid
built to be recolored, and it works out the rest itself. mermaid merges every init directive in
order, later winning (`detectInit`), so whatever else the author set still applies.

Neither mermaid instance is re-initialized for a theme, so the output instance stays "configured
light once" (see above). A theme with no diagram slots, Default, leaves definitions untouched
and keeps mermaid's stock looks, which compute too much to restate through `base`. A definition
that names its own theme is left as written. The screen cache is keyed by the themed definition,
so a theme already seen redraws from it.

A theme or mode change redraws diagrams **in place** (`redrawDiagrams`): each keeps its drawing
until the new one is ready. Redrawing by putting the tab's HTML back turned every diagram into
its definition text for a moment, a different height, and the scroll bar walked up and down
under a reader who had not moved. Gallery previews wait for the pointer to rest (300 ms) before
redrawing, and redraw only when the theme the diagrams show differs from the one in force, so a
preview abandoned early costs nothing.

An author's own light colors on a dark screen (a sequence diagram's `rect rgb(...)` band, a
`\colorbox`) are shown as a deep shade of the same hue by `darkShadeOf`, on screen only. The
band is changed in the screen drawing; the box keeps its color and a dark-only, screen-only rule
in `app.css` overrides it, so print and the clipboard see the author's color.

### Exports

- **Print and PDF** carry the export theme in the stylesheet the paged engine is handed with the
  markup; the classic engine's live page has it in its print block.
- **HTML, Folio, the review page and the clipboard** go through
  `RenderedHtmlPackager.ReadStyles`, which writes the export theme's light palette as a
  column-zero `:root` block. It has to be column zero: that is the only kind of block
  `FlattenCustomProperties` reads when it folds the variables in for Word and Outlook.
- **Word** is handed the export theme. `DocxColors` reads its light palette, and every style
  carries plain colors. In OOXML `themeColor` outranks `val`, and a theme has more colors than
  Word's scheme has slots, so a reference would quietly put the scheme's color back. The
  exception is the hyperlink, whose scheme slot `DocxTheme` sets to the same link color, along
  with accent 1 (the link) and accents 2 to 6 (the callout bars), which Word's own galleries
  start from. Bold and italic take the theme's colors through `RunFormat.EmphasisInk`, which a
  link or code outranks and which is switched off inside quotes and table headers, as in the
  preview.
- **Diagrams** leave the app as their output drawing, in the export theme, whenever that is not
  the drawing on screen: the screen is dark, or the export theme differs.

### The gallery

The toolbar's palette button opens a flyout of cards drawn from each theme's palette in the
mode the window is wearing, so a new theme needs no artwork. Pointing at a card, or reaching it
with the keyboard, calls `SetColorThemeAsync(id, preview: true)`. A preview is never saved and
never becomes the theme a crash-rebuilt page returns to. It holds while the flyout is open, and
the document still scrolls beneath it (`OverlayInputPassThroughElement`), so more of it can be
read in that theme. A click keeps the theme; closing any other way puts the chosen one back.
The previewed card wears a ring in its own link color, and the header names it, because a card
can be half out of view.

The cards wrap and scroll up and down, about three rows at a time, which is all of the themes that
ship: any taller and the gallery would cover the document it is previewing on. The user's own themes come first, under
a heading, and each carries a person mark, so one is known when its heading is out of view. The
menu and Preferences list them first as well. Past a dozen themes there is a filter box.

### Colors an author gives their own words

Text and background color are the one place a document *does* carry color: the author writes
it, as `<span class="mq-red">`, `<span class="mq-bg-yellow">`, or both classes on one span.

**They are theme slots, but shared ones.** The sixteen colors, nine text and seven background,
are slots in `ThemeSlots.cs` marked `Shared`. Their values live once, in
`Shared/text-colors.json`, and `ThemeCatalog` folds them into every theme's palette, so the
preview, print and Word read them through the same `--mq-theme-` variables and `DocxColors` as
any other slot. A theme file that names one is refused. They are shared because a document's
words should not change color when the reader changes theme: "the red bits" has to mean the same
thing on every screen. The tests hold every text color to 4.5:1 on the page, on every background
and on every shipped theme's quote, table and callout fills, in both modes. They also hold the
colors apart from each other.

**Inside a background, the text is the body color** (D1). Not the theme's colors: a theme's
link, italic and heading colors sit near their contrast bar on the plain page already, and no
set of backgrounds distinct enough to tell apart keeps all of them readable. The body color reads
on every background. A text color on the same span wins, and reads on every background too. Word
follows the same rule through `RunFormat`'s `PaletteInk` and `PaletteFill`, and writes the body
color as `auto`.

**The command is text logic, not markup assembly.** `ColorSpan` in `PaulTechGuy.MQ.Editing`
flattens a stretch of a passage into characters, each carrying its two colors, sets the chosen
kind on the selected ones, and writes back one span per run of characters that match. That one
pass recolors in place, splits a phrase and merges neighbors. It nests a span only where flat
runs would cut through other formatting, never across a line break, and a nested span can add or
change a color but never take one away, because the outer one shows through. With no selection,
the caret's phrase is found by a group rule: edges and tags count, the left phrase wins where two
touch, the innermost wins where they nest, spans of the same colors meeting across a line break
are one phrase, and a run of identical wholly colored passages, such as list items, counts as one
phrase.

**A passage is the lines of one paragraph** (`ColorSpan.Passages.cs`). Markdown reads a line
break inside a paragraph as a space, so a span per line left that space uncolored, and a
background showed a gap at every break. A passage joins a paragraph's lines, a quote's at one
depth, and a list item's, footnote's or definition's indented continuations; a lazy continuation,
a new item, a heading or a change of quote depth starts another. It is read as one text with each
line's prefix blanked, so emphasis across a break is seen as one pair. Between two lines' text
lies a gap (trailing space or hard break, the newline, the next prefix), which a run of one color
crosses but a tag never lands in, so the edit always keeps the lines it had.
`InlineMarks.Read` and `LineContents.Of` tell it what a line holds, and
`MarkdownRegionScanner` rules out code, front matter, math and HTML blocks. A selection that
crosses a construct it cannot split is refused, with the reason in `EditResult.Refusal`, which
the view model puts on the status line.

**The UI remembers the last pick.** `AppSettings.LastTextColor` and `LastFillColor` (red and
yellow out of the box) are what the split buttons' main parts, the stripes under their glyphs,
and `Ctrl+Shift+J` / `Ctrl+Shift+G` apply. The router sends `md.color.<kind>:<name>`, and `last`
resolves to the remembered one. None is never remembered.

**The format painter is the same command with both kinds set.** `ColorSpan` takes a
`Recoloring`, the one function that decides each covered character's new colors:
`Recoloring.One` changes one kind for the color command, and `Recoloring.Both` sets both, replacing
what was there, for Paste Format. Copy Format is `IMarkdownEditor.ReadColors`, a read that refuses
plain text so a copy never arms an eraser; it has its own path in the view model because
`RunEditAsync` refuses a read-only document, which a copy may read. The brush's armed state lives
in the view model (`MainViewModel.FormatBrush.cs`) and the page only shows it, through
`setFormatBrush`, and reports a mouse release over the source pane's text as
`formatPainter.brush`. The preview has no such hook, so it can never paint.

### The user's own themes

`%LOCALAPPDATA%\PaulTechGuy\Marqora\themes` holds them, one file each, named by id, in the same
format as the ones that ship. `ThemeLibrary` in `MQ.Repositories` reads the folder and holds the
catalog in force; anything that lives longer than one operation takes the library and asks it for
`Current`.

**A theme of the user's is held to the rules the shipped ones are, by the same code.**
`ThemeRules` states them once: the tests run it over every theme that ships, and the library, the
theme manager and `marqora-cli` run it over every theme that does not. A file that fails is left
out whole, with a sentence for each reason. `ThemeReader` stays forgiving, because a shipped
theme with a fault is better shown than dropped. Nothing records that a file passed: it is
checked each time it is read, so an edit by hand needs no permission and gets no exemption.

**Changes arrive while Marqora runs.** `ColorThemeWatcher` follows the folder. Reading is done on
a pool thread and changes nothing (`ThemeLibrary.Prepare`); putting it in force is done on the UI
thread (`Apply`), and waits while an export is running. An export asks for its colors more than
once, and this is what keeps one file in one set of them, with no theme to pass from step to
step. A theme that worked and then breaks keeps its last good colors for the session, because a
half-saved file is what an editor leaves for a moment on every save.

**An edited theme keeps its id**, so nothing may decide by the id that colors have not changed.
The catalog is posted again with a revision, which is part of every key that says "already
showing", and diagrams are redrawn when a palette in force really differs.

**The id the user chose is not the id in force.** A theme can go and come back. The settings keep
the id as it was chosen, and `ThemeChoice.Resolve` turns the two saved ids into the two themes in
force: a missing screen theme gives Default, a missing export theme gives the screen's. It is the
one place that does, so Word and HTML exports cannot disagree. Preferences shows a line for a
choice whose theme is missing instead of showing Default as though it had been picked.

### The theme manager

`marqora-themes.exe` makes, checks and installs themes. It is a program of its own so that
Marqora does not carry an editor for something most people never edit, and it ships in
Marqora's folder so that the two share every library. Neither references the other. **Manage
Themes...** starts it by its file name (`ThemeManagerProgram`), with `--theme <id>` when the gallery
sends somebody to a theme that was refused; past that they meet in the themes folder and nowhere else: the manager reads Marqora's settings, to wear its Light or
Dark and to say when a theme being deleted is the one in use, and never writes them.

- **Built-in themes are read only, and installed ones are never edited in place.** A change goes
  into a draft (`theme-drafts`, which Marqora does not read), and only a draft that passes every
  check replaces a theme. `ThemeInstaller` checks before writing, writes beside the target, reads
  that back, and swaps it in.
- **`ThemeDesk` is the program; `ManagerWindow` shows it.** The desk has no window in it, which is
  how the tests can compile it in: a WinUI program cannot be referenced by a test project.
- **Suggested colors** keep the hue. `ThemeSuggestions` steps the lightness in OKLab and takes
  the nearest color that passes. *Fix All* does backgrounds first, against colors no theme sets,
  then text against the backgrounds as they stand, and never changes a color set by hand.
- **The preview is the cheatsheet's page** with `webshell/theme-sample.md` in it. While a color is
  dragged only the stylesheet changes; the diagrams are drawn again once it stops
  (`holdDiagrams`). A test holds the sample to showing every slot.
- **`MQ.Ui`** holds what the two windowed programs draw the same way: the button and menu styles,
  the action row and the caption. It knows WinUI and `Domain` only. The application definition is
  `ThemesApp.xaml`, because two programs with an `App.xaml` would publish two different
  `App.xbf` files into one folder.

### Adding a theme

To the ones that ship, that is; for the user's own, see above.

See `docs/ColorThemes-Authoring.md`: the rules, the generated slot table, a prompt for drafting
a theme with an AI, and the steps. The tests check every slot, every value, and contrast in both
modes against what each text slot is read on. They also refuse a text slot that is pure black or
white: those pass every contrast check while discarding the theme's hue, and a broken first
draft of the second batch of themes passed every other test that way.

---

## File dialogs are Win32, not WinRT

`FileDialogService` calls the Windows common dialogs through their COM interfaces
(`IFileOpenDialog` / `IFileSaveDialog` in `Win32Dialogs`), not the WinRT pickers in
`Windows.Storage.Pickers`.

The WinRT pickers do not work in an unpackaged app, and they fail in the worst possible way:
`PickSingleFolderAsync` and its siblings simply never complete. No exception is thrown, so
`try`/`catch` catches nothing and the awaiting code waits forever. The symptom is a menu item
that appears to do nothing at all. This went unnoticed for a while because the app was only
ever exercised through the command line, drag and drop, and session restore.

The Win32 dialogs behave identically packaged or not, need an owner window handle, and are
modal — they run their own message loop, so they are shown on the UI thread and the result
is returned as an already-completed task.

The folder picker is the *open* dialog with `FOS_PICKFOLDERS`; there is no separate folder
dialog class in the modern shell API.

## Threading

Services below the UI use `ConfigureAwait(false)`, which is correct for library code and
means their events can be raised on a thread-pool thread. XAML throws `RPC_E_WRONG_THREAD`
if such an event reaches a bound property.

`IUiDispatcher` is the seam. `MainViewModel` marshals the three events that can arrive from
a background thread — workspace changed, recent files changed, external file change — and
leaves the rest alone. The services stay UI-agnostic and unit-testable.

## Clipboard

Cut, copy and paste are handled by the host, not by Monaco.

The editor's clipboard actions go through `document.execCommand`, which a browser honours
only during a trusted user gesture. A click on the native Edit menu arrives in the WebView
as a bridge message with no user activation attached, so those actions silently do nothing —
while `Ctrl+C` typed in the editor is a real gesture and works, which is what makes the
menu's silence easy to miss.

So the host asks the shell for the current selection, writes it to the Windows clipboard
itself, and pushes text back in for a paste. No browser restriction applies there.

The preview pane holds a selection of its own, quite separate from the editor's, and it is
fetched with its own message so that copying from the preview does not drag the source pane
into view the way an editor command does. Both replies come back as `selectionCopied`,
because the host does the same thing with either one. Every clipboard write in the app —
both panes, the two windows, Copy Full Path — goes through `ClipboardText`.

---

## One place decides what a menu looks like

Every menu in Marqora is a WinUI `MenuFlyout`, and every one of them takes its font,
spacing, background and colors from `App/Themes/Menus.xaml`. Change a value there and the
header menu bar, all three context menus and the two auxiliary windows' menus all follow.

They did not start out that way. There were three menus from three toolkits: WinUI drew the
header bar, Monaco drew a DOM menu for the source pane, and Chromium drew a native one for
the preview. Three could never be made to match, and the third was the worst of them — being
Edge's own menu, it followed Edge's dark mode rather than the app's theme, so it came up
dark in a light window.

Both web-drawn menus are switched off now (`contextmenu: false` for Monaco,
`AreDefaultContextMenusEnabled = false` for the WebView). A right-click is reported over the
bridge as `contextMenu`, carrying the pointer position and what was under it — whether
anything is selected, and any link or image address — and the host puts a flyout up at that
point. What was under the pointer travels with the message rather than being fetched
afterwards, which would race with the next keystroke. Suppressing the browser menu does not
suppress the DOM event, so the page still sees the click.

The preview's **Select in Source** is the largest thing that travels this way. The preview knows
only the line a block starts on, so the message carries each end of the selection as a block, the
selected text, and the text either side of it; `PassageLocator` (Markdown) finds those words
in that block's source with the markup dropped from both sides. Repeats are told apart by counting,
never by nearness, and only while both sides have the same number of them; a table cell is searched
alone. What it cannot find - an equation, an emoji shortcode, raw HTML - becomes the whole block, because a wrong selection is worse than a wide one.
It shares its text reduction with `CriticMarkupWriter`, which differs in taking the markers in: that
one wraps the words, and this one leaves bold text bold when it is typed over. It moves a selection
and writes nothing, and it is hidden during a review.

The third is the tab strip's, and it is the odd one out: it is raised by an ordinary XAML
`ContextRequested` — which also covers the Menu key and a press-and-hold — rather than
arriving over the bridge, and it is fitted to the tab that was clicked rather than to what
the pointer was over. It reaches XAML at all only because the tab rectangles are carved back
out of the caption as passthrough regions; see `BROKEN_TAB_BAR.md`. It selects that tab
before opening, so its items can be the same active-document commands the File menu uses.

### Where the keyboard goes when a menu closes

A `MenuFlyout` holds focus while it is open and hands it back to whatever opened it as it
closes. For the tab strip's `…` list and its context menu that is answered on `Closed`,
which is the earliest moment a restore is not undone.

The header menu bar has no such hook — `MenuBarItem` exposes neither its flyout nor an
event, which is why `OpenMenu` has to expand it through an automation peer — so the rule
there is the other way round: **a command that can be picked from a menu hands the keyboard
back itself**, through `MainViewModel.RestoreDocumentFocusAfterChrome`. Without it the
`MenuBarItem` keeps focus and the arrow keys walk the menu bar instead of the text.

That restore is deferred by one render pass rather than done on the spot, and both halves of
that matter. Several commands finish without ever awaiting — closing a tab with nothing
unsaved in it, copying a path — so a restore made there and then would land while the menu
was still up and be undone as it closed. The ones that *do* await a dialog are covered by
the same call, because they only finish once it has been answered, so nothing is left to
take the keyboard from. One rule covers both, which is the point.

The plain `RestoreDocumentFocus` stays for the surfaces that are not menus — a tab click, a
finished drag, the add button — where running immediately is correct.

Changing the view mode is the one case that does **not** ask `ActivePane` — it sets it. The
pane the keyboard lands in depends only on the mode being switched to:

| switching to | keyboard goes to |
| --- | --- |
| Source | the editor |
| Split | the editor |
| Preview | the preview |

Split is the editing view, so it always means the editor, whichever pane you arrived from.
The alternative — remembering the pane you were last in — puts the keyboard in the preview
when you arrive from preview, and a focused preview shows no caret, so it is indistinguishable
from focus having gone nowhere. Landing somewhere visible beats remembering.

Only the user's own click moves focus. `ApplyViewModeAsync` takes a `takeFocus` flag beside
its `persist` one, and Find All passes false: it drops into split view to show a match, and
stepping the results list has to leave the keyboard in that list or the arrow keys stop
walking it. Switching modes hides a pane, and a pane that goes `display:none` takes the DOM
focus inside it down with it — which is why this is a real restore even when the mode did not
actually change.

Every other restore asks `ActivePane` which pane to go to, so its starting value is
load-bearing rather than an arbitrary seed. It is **Source**. The preview is a focusable
`<article>` with no caret in it, so a session that began in the preview looked exactly like
focus having gone nowhere — and stayed that way, because only clicking into the editor moves
`ActivePane` off its initial value. Side by side is the only case it decides: with one pane
showing, `focusPane` in the shell overrides it with the pane that is actually there, which is
what lets the welcome document open in the preview it asks for.

The styling itself is done two ways, because a menu's appearance comes from two places.
Anything a `Style` can set is set by implicit styles, each `BasedOn` the framework's default
so the control templates stay stock. The rest lives inside those templates in visual states
a style cannot reach — hover and pressed fills, disabled text, the accelerator text, the
separator — and those are reached by overriding the theme resource keys the templates read.
`Menus.xaml` says which is which.

Two things to know before editing it. It must stay merged *after* `XamlControlsResources`,
or every key the framework also defines wins over the one there. And WinUI publishes no
usable default style for `MenuBar` or `MenuBarItem`, so those two get no implicit style —
an implicit style without a `BasedOn` replaces the default outright, template and all, which
for the menu bar means a window that will not open. The header bar names the two font tokens
on its own element in `MainWindow.xaml` instead.

---

## Drag and drop, twice

WinUI 3's `WebView2` in Windows App SDK 2.2 does not expose `AllowExternalDrop`, so the
browser keeps drops that land on the page.

Rather than fight it, both routes are handled:

- **On the window chrome**, the ordinary WinUI `Drop` handler runs.
- **On the preview**, Chromium responds to a dropped file by navigating to its `file://`
  URL. `NavigationStarting` cancels that navigation and hands the path to the view model,
  which opens it as a document.

The same `NavigationStarting` handler is what keeps the WebView pinned to the shell page:
anything that is not the shell is either a document link or unexpected, and neither should
replace the app's own UI.

A third drag starts inside the app: an image row from the folder panel, carrying its path in a
`Marqora.FolderImage` format. **The WebView does not take a drag that starts in the same
process**, so the window takes it, with `DragOver` and `Drop` handlers on `RootGrid` that see
handled events too. The cursor is decided on every mouse move and wants its answer at once, so
`MainViewModel.IsSourcePaneAt` works out the source pane from the view mode and the splitter
position rather than asking the page. That repeats the `.mq-root` grid rule in `app.css`, and
both places say so. Over the source pane the drop is accepted; over the splitter and the preview
it is refused, because the preview never changes the source. On the drop the point goes to the
shell's `insertTextAtPoint`, which asks Monaco for the line and column under it and inserts the
link there as one undoable edit. Browser zoom is off in the preview, so a DIP is a CSS pixel.

The window's own `DragOver` handler leaves anything that is not files alone rather than setting
`None`: the event bubbles up from the WebView, and refusing there would overrule a pane that
had accepted. A picture dragged out of the preview counts as not files, though it carries one for
Explorer or Word to take: Chromium marks every drag that starts in a page, and the window looks for
that mark (`HoldsFilesToOpen`), or it would offer to open the document's own picture.

---

## One instance, and how a second launch reaches it

Double-clicking a markdown file while Marqora is running adds a tab to the window that is
already open. There is only ever one process.

`SingleInstance` runs at the top of `Main`, before `Application.Start`:

1. Read this launch's activation with `AppInstance.GetCurrent().GetActivatedEventArgs()`.
   It has to happen before step 2 - registering the key is what makes a *later* launch able
   to redirect here, and there is nothing left to hand over once that has happened.
2. `AppInstance.FindOrRegisterForKey` claims the key, or returns whoever holds it.
3. If someone else holds it, hand the activation over with `RedirectActivationToAsync` and
   exit. If not, this process is the instance, and subscribes to `AppInstance.Activated`.

None of this needs the app to be packaged, which matters here: Marqora ships unpackaged.

**The deadlock.** `Main` is an STA thread with no message pump yet, and the redirect is a
cross-process COM call. Waiting on it with `Task.Wait` blocks the very apartment the call
has to return through, and the launch hangs. `CoWaitForMultipleObjects` waits while still
dispatching COM, which is the whole reason it exists. The wait is bounded at ten seconds;
on expiry the launch opens its own window rather than dying silently.

**What arrives.** An unpackaged app registered through the registry is activated as
`ExtendedActivationKind.Launch`, and the payload is the raw command line with the executable
still at the front - not a tidy list of files. `SingleInstance` splits it with
`CommandLineToArgvW`, because paths contain spaces and splitting by hand gets that wrong,
then keeps the arguments that name a file that is not this executable. A registered file
activation (`IFileActivatedEventArgs`) is handled too, so adding
`ActivationRegistrationManager` later would need no change here.

**The gap in the middle.** `Activated` has to be subscribed before the host is built, but the
window it feeds does not exist until several hundred milliseconds later, and a second launch
can easily land inside that window. `ActivationRouter` holds anything that arrives early and
flushes it when `App.OnLaunched` supplies a destination. Activations arrive on a thread pool
thread; `MainWindow.OpenFromActivation` marshals to the UI thread itself, because it is the
part that knows which dispatcher.

**Foreground.** Windows gives foreground rights to the process the user last interacted with,
which is the one being redirected *from*. It passes them over with
`AllowSetForegroundWindow` before redirecting, so the receiving window can actually come
forward instead of flashing in the taskbar. `Window.Activate` does not restore a minimised
window on its own, so the presenter is restored first.

**Explorer's side of it.** `build\Register-FileAssociation.ps1` writes the association, and
sets `MultiSelectModel = Player` on the open verb so that selecting several files starts one
process with all of them rather than one process each. The command is `"%1" %*`: `%1` is the
item being opened and `%*` is the rest of the selection. `%*` alone is *not* the file - it
expands to the invocation's parameters, which for a document activation are empty, and the
app launches with nothing to open. `%~`, whose documented meaning is the second item onwards,
is not substituted at all and arrives as the literal string `%~`. Both were measured.

Single-instancing makes the registry setting an optimisation rather than a requirement: ten
processes that each hand over and exit produce the same ten tabs, just more slowly.

**Relative arguments.** `Marqora.exe .` or `Marqora.exe notes.md` means the folder it was
typed in, which the running instance cannot know. `Program.Main` qualifies every argument
against the launching process's working folder before anything else. If none was relative, the
redirect runs as above. If any was, the launch starts one more copy of itself with the absolute
arguments, passes it foreground rights, and exits, and that copy redirects normally. No new
channel between processes, and no gap at startup; the cost is one extra process start, and only
for a relative argument. The receiver refuses an argument that is not fully qualified, which on
its own makes the wrong-folder case impossible. Having qualified them, `Main` moves its own
working folder to the install folder: a process's working folder cannot be renamed, and Marqora
started from `docs\guide\intro.md` would otherwise stop its own folder panel renaming `guide`.

---

## Exporting

In the app, HTML and PDF take the **rendered preview**, not a fresh render of the source.
Diagrams are already inline SVG at that point, math is already laid out by KaTeX and code is
already highlighted, so an export cannot disagree with what was on screen. They ask for it
through `IDocumentRenderer.RenderAsync`, a request and its reply matched by request id - the
bridge is otherwise one-way, and the match keeps an export correct even if other traffic
arrives in between. The preview is one implementation of that interface; the headless host
below is the other, and every export job takes whichever it is handed.

Word is the exception, and the section on it below says why.

Every export that embeds a picture - HTML, Copy as Rich Text, the review page and Word - asks
**`DocumentImages`** (Domain) where it is: the document's folder, contained, or for a review
resumed from its page, the pictures that page carried. One lookup, one containment rule, one
set of reasons for a picture that is not there. The Folio keeps its own planner, and takes a
resumed review through a stand-in; `docs/Folio.md` has that.

**PDF** goes through `CoreWebView2.PrintToPdfAsync` with a print stylesheet. `@media print`
hides the editor pane and the splitter and pins the light palette, which is why the PDF holds
only the preview whatever the app is showing. The built-in header and footer are switched
off; they would print the page title and `https://marqora.assets/shell.html`.

**Printing** takes the same rendered preview through `CoreWebView2.PrintAsync`, with the
settings a `PrintJob` carries — which is the only route on which the browser's header and
footer can be switched off. The dialog in front of it is Marqora's own `PrintDialog` rather
than the Windows one: Windows 11 answers a `PrintDlg` call with its own modern print
experience, themed by the system and handing back settings the app had no way to honour.
`docs/DialogTheming.md` records why, and what `Win32Printers` asks the spooler instead.

**HTML** is assembled by `HtmlExporter`. It reuses `app.css` rather than maintaining a second
stylesheet, which is what keeps exports looking like the preview; it carries a few pane and
splitter rules an exported document has no use for, a fair trade for not having two
stylesheets to keep in step. The rules for the dark screen are the exception, and are taken
out on the way (`RenderedHtmlPackager.WithoutDarkScreen`): every page that leaves is fixed to
light, so they could never apply. The KaTeX and highlight.js themes are included only when the
document actually contains math or code — KaTeX's stylesheet alone is most of the file for a
document with no equations. Local images become data URIs, read by the host rather than by
the page, which sidesteps the CSP and the cross-origin rules entirely. KaTeX's web fonts are
inlined too: the stylesheet refers to them by relative path, which resolves inside the app
but not beside an exported file, and every equation would otherwise fall back to a serif face.

The width is the reader's own `PreviewMaxWidth`, not a measure the export picks. Both exports
answer to it through `ExportLayout`, which states the page rules once — they each used to carry
a copy, and both capped the text at a 46em measure the preview itself had already dropped for
the reason recorded beside `--mq-preview-measure` in `app.css`.

A diagram in an exported page is **click-to-view**, and nothing in the file runs to do it.
`DiagramViewer` wraps each rendered diagram in an anchor linking to itself, so `:target` is the
open state and the browser is what keeps it; the stylesheet rides along only when something was
actually wrapped, the way the math and highlighting themes do. The overlay fits the whole
diagram to the viewport on its own opaque card — opaque because a sequence diagram is nearly
all transparent and a dimmed page reads straight through one. It enlarges as readily as it
shrinks, which is the rule the pop-out window's `fit` uses, so a small diagram grows a great
deal and a large one comes out about the size it already was: it was fitted to the column
before, and fitting all of it on screen is the same constraint. Hence "Click to view" rather
than a promise of magnification. Going past that means zoom and pan, zoom and pan mean script,
and a script is the line an export does not cross — it is what keeps the file safe to mail.
`DiagramViewer` records the rest, including why browser zoom is no substitute and what
`:target` cannot do.

`docs/WordExport.md` is the design in full - the part order, the section and numbering rules,
the traps Word answers with a repair prompt rather than a message, and how to pick testing back
up. What follows here is the shape of it.

**Word** is the one export that does not carry the preview across, and it cannot be: a `.docx`
is WordprocessingML, so there is nothing in an HTML fragment to carry. `PaulTechGuy.MQ.Docx`
parses the markdown again — through the same `MarqoraMarkdownPipeline`, so it reads the
document exactly as the preview does — and walks the tree into Word's own constructs: the
built-in `Heading1`-`Heading6` styles so the navigation pane and a contents field can find the
sections, real numbering definitions, real tables, real footnotes, and OMML equations a reader
can click into. Colors and fonts are theme references rather than literals, which is what lets
Word's Design tab restyle the whole file.

Three things exist only after a browser has drawn them: the SVG mermaid produced, the MathML
KaTeX produced, and the token classes highlight.js produced. They come from a browser of the
export's own, not the preview: the app's `ExportRenderHost` keeps a headless host for its
session and renders the document there, so whatever the preview is doing - catching up with a
keystroke, showing another tab - has no part in the file (CLI-ARC-07). The preview stands in
only if that browser could not be started. `PreviewHarvest` reads all three out of the markup
`RenderAsync` returns, and diagram pictures come back through `DiagramPngAsync` and
`DiagramSvgAsync`, fetched together before the walk begins because the walk is synchronous and
the bridge allows twenty seconds a diagram.

Two details are worth knowing before touching it. The artifacts are matched on the source line
Markdig stamped on each block, **not** on the order they appear in: display math renders as a
`div` while being a `FencedCodeBlock` in the tree, and a fence inside a footnote is relocated to
the end of the document, so a counter would hand blocks somebody else's colors and the counts
would still agree. And every artifact is checked against the tree before it is trusted — the
editor runs ahead of the preview by a debounce interval, so a block edited a moment ago comes
back with the right shape and stale text. Both failures would otherwise be silent, which is why
they are guarded rather than assumed away.

The upshot is the property that makes this export different: it degrades instead of refusing.
No preview, a busy preview, a diagram that would not draw, an equation the converter does not
know — each costs the document that one thing and nothing else. `OpenXmlValidator` runs over a
kitchen-sink document in the tests, because WordprocessingML is a schema *sequence* and Word
answers a wrong child order by offering to repair the file rather than by saying what is wrong.

**A Folio** is the fourth export and the one that takes more than one document: the whole set,
every image it references, and the paths repointed so the copy resolves somewhere other than
this machine. It is a feature rather than a variation, and `docs/Folio.md` covers it — what a
Folio is, why it is an `.html` file that carries its own sources, how the off-screen render
finishes documents that are not on screen, and why `AssetRelocation` could not be reused for it.

**A review** is the fifth, and the one that is not the document but something said about it: the
preview with a reader's comments highlighted and their notes in the margin, carrying the
reviewed source with the comments written in. It is also the one export that keeps what the
others strip - `withoutCommentMarks` takes the marks out of every other copy of the preview, and
print neutralizes them, because print paints the live page. `docs/Review.md` covers it, including
why a document under review is held read-only and the three paths that needed more than that.

---

## Headless rendering

Every export needs a browser to finish its document, and marqora-cli has no window to put one
in. `HeadlessRenderHost` (`WebRender`) is a preview with one tab and no screen: it loads the same
`shell.html`, is told the same color themes and paper spec when the shell reports ready, and
opens a document with the same `openTab` and `activateTab` the live preview gets. What it hands
back is therefore what the app would export for the same document, by construction rather than
by two renders kept in step.

**The host.** A WebView2 controller under a message-only window, kept visible as far as the
browser knows but placed outside its parent's client area: the mode the paged print engine
found to be the one that lays out. It lives on a `RenderThread`, an STA thread pumping messages
through `StaPump`, because WebView2 belongs to the thread that made it and that thread has to
pump; marqora-cli otherwise awaits without a context and wanders between pool threads. It is
always light. A render that does not settle in time comes back `TimedOut` rather than degrading:
the app shows a reader what it has, and a script has nobody to show it to.

**One bridge.** `ShellBridge` is how both hosts make requests of the shell - a render, the
finished markup, a diagram's picture or light SVG, an equation's picture, a document finished
detached for a Folio - each with a request id and an answer matched to it. It speaks through
`IShellTransport`, and `CoreWebView2Transport` is the transport for the live preview's control
and the headless host's controller alike; the preview's transport takes its WebView as a
function because recovering from a shell that stopped responding makes a new one. The shell
cannot tell the two hosts apart, and `tests/PaulTechGuy.MQ.Exporting.Tests` runs its bridge suite
over the real transport against a real headless shell, which is as near the preview as a test
process gets.

**One pipeline, two front ends.** The exports are jobs in `Exporting` - `HtmlExportJob`,
`PdfExportJob`, `WordExportJob`, `FolioPageJob` - each handed its `IDocumentRenderer` per run and
answering with an `ExportOutcome`: what was written, and the report's rows. The app's view model
runs them with the preview or its `ExportRenderHost`, then shows its dialogs and report window;
marqora-cli runs the same jobs with its own host, and turns the rows into findings on standard
error. Neither front end does any of the export's work, which is what lets the CLI's files be
compared byte for byte with the app's: the baseline comparison in
`build/Compare-ExportBaseline.ps1` is how that was shown, format by format.

**The HTML contents list is built from the outline.** Export to HTML can add a contents list,
placed just before the first heading it lists, so a document's title and opening words stay
above it. Word's is a field Word fills in, and the PDF's is built in the browser by
`print.js`, but the HTML one is written in C#, by `HtmlContents`, from the outline a fresh parse
of the document gives. The outline already carries each heading's level, its words, its number
apart from its words, and its anchor, which comes from the same Markdig pass that writes the
heading's `id`. Building it in the shell would have meant a new field through the bridge and both
render hosts for a list this side can already write. Which headings are listed, and how each line
reads, come from `ContentsListing`, which marqora-cli's `toc` uses as well. The page comes from
the live preview and the outline from the text, and those can differ for a moment while the
preview catches up after typing. So an entry whose anchor the page does not carry is left out,
as the PDF's contents leaves out a heading with no `id`. The list's setting, `HtmlExportSetup`,
is kept apart from the paper exports' shared `ExportLayout`: a web page has no cover or running
header, and a contents list asked for in a web page should not change the next Word export.

**A run's browser.** marqora-cli starts its host with the first export of a run and keeps it for
the rest, in a data folder of its own under `%TEMP%\Marqora-cli` named for the process and its
start time, swept when a run that was killed left one behind. The PDF engine prints in that same
browser rather than starting a second. The host counts any request its page makes outside
`marqora.assets` and `marqora.document`; the shell's content policy is what keeps that count at
zero, as it keeps the preview offline.

---

## The formatter

`PaulTechGuy.MQ.Formatting` is its own project for one reason: it is pure. Text and options
in, text out — no UI, no I/O, no async, no state carried between calls. That is what lets it
run on a background thread and be exercised from a test project, or from a one-file
`dotnet run` script, without any of the app around it.

**It works on lines, not on a syntax tree.** Markdig can parse markdown but cannot render it
back as markdown, so a tree-based formatter would have to reconstruct every construct from
scratch — and would rewrite far more of the document than the user asked for. Lines keep the
output close to the input, and a rule that is switched off leaves no trace whatsoever.

A single forward scan classifies every line as text, fence delimiter, fence content, front
matter delimiter or front matter content. Everything downstream trusts that classification
rather than re-deciding for itself what is safe to touch, which is what makes "code is never
altered" a property of the design rather than a promise each rule has to keep.

Format-selection uses the same code path. The lines outside the range are marked frozen and
the whole document is still scanned, because a line cannot be understood on its own: whether
it sits inside a fence decides what may be done to it, and that is only knowable from what
came before. The EOF-newline rule is switched off for a selection — the end of the file is
outside the selection like anything else.

### Rules that need care

Three rules are ambiguous in ways worth recording, because each one is a bug waiting to be
reintroduced:

- **A bullet with no space after it looks exactly like emphasis.** `*text*` at the start of a
  line is not a list. A line whose asterisk has a partner later on is left alone, which is the
  reading a renderer gives it too.
- **A run of dashes under a paragraph is a heading, not a thematic break.** CommonMark says
  the setext reading wins. Getting this backwards silently deletes horizontal rules.
- **An ordered item that jumps forward after a blank line is a new list.** `1. 2. 3.` then a
  blank then `5.` means the author started counting again; renumbering it to `4.` changes what
  the document says. A number that falls *behind* is the familiar `1. 1. 1.` shorthand and
  does get renumbered.

Rules that rewrite inline text run through a helper that skips code spans, so a rule cannot
reach inside `` `a_b_c` `` — and the underscore rules additionally refuse to touch
intra-word underscores, which would otherwise corrupt `snake_case` identifiers.

### Editing rather than reloading

The result is applied through a `replaceText` message that uses Monaco's `pushEditOperations`
against the full model range, bracketed by undo stops. `setValue` would be simpler but throws
the undo stack away, and undo is the first thing anyone reaches for when a formatter surprises
them. The cursor is restored to the same line with its column clamped, since that line may
have grown or shrunk.

---

## Tables

Pipe tables are edited in the source pane: keys that move between cells, menu commands that
add, delete, move, align and sort rows and columns, a table insert with a size, and a paste
that turns spreadsheet cells into a table. The preview takes no part, as with every other edit.

### Markdig decides what a table is

There is one table model, `MarkdownTable` in `PaulTechGuy.MQ.Markdown`, and its rule is that a
block is a table exactly when the preview draws one. That is Markdig's reading, which differs
from the GFM specification in places that matter to an editor: a line of text straight after
the last row turns the *whole* block into a paragraph rather than ending the table; a row
with more cells than the header adds a column; a header and divider of different widths are
still a table; and a table may sit inside a quote or a list. A pipe inside a code span does not
split a cell, and an unclosed backtick is a literal, so a pipe after one does.

`TableModelOracleTests` holds the model to that: it parses each case with the app's own
Markdig pipeline and compares tables, lines and cell texts, and it runs over
`UltimateMarkdownContent.md` to show the model never finds a table the preview does not draw.
Code fences (quoted ones included), front matter, indented code, math and HTML blocks are kept
out before a line is looked at.

Format Document's table rule, the table commands and the color command's cell boundaries all
read tables through this one model, so they cannot disagree about where a cell ends.

### Commands are computed from the whole document

`TableEdits` carries out a command on the table at the caret: it reads the grid, changes it,
lines the result up and writes back only the lines that changed, as per-line edits. A table's
meaning depends on the fences and quotes above it, so table commands ask the shell for the
whole document rather than the lines around the selection. A command the table cannot take
(deleting the header, moving the first column left) is refused with the reason, which the
status bar shows.

Align is the exception in how it writes. It changes only the spaces between pipes and returns
no selection, so Monaco's own marker tracking carries the caret, a selection or a bookmark
through the edit. That is what lets the table line itself up while someone is typing in it.

### The keys run in the shell, against the live text

Tab, Enter, Shift+Enter, Ctrl+Enter and Alt with an arrow are handled in `app.js`, and moving
between cells never leaves the page. What a key itself writes - an empty row, a `<br>` - is
written there too, at the caret as it stands. A round trip to the host would race the next
keystroke: the letter typed straight after Tab would change the document under the request,
the version check would drop the request, and the row would never appear.

The shell reads tables with `webshell/table-cells.js`, a port of the model's reading rules. Two
readers of one format drift, so `table-cells-fixture.json` records the C# model's answers for a
set of cases, a test fails when the model changes and the fixture does not, and
`build/Test-TableCells.ps1` runs the JavaScript reader over the same cases. The port has no
HTML-block or math rules; it reads the lines the caret is on, where those do not arise in
practice, and anything that writes goes back through the C# model.

Alt+Left and Alt+Right, and the align as the caret leaves a changed cell, are host commands:
the shell posts `table.<Command>@<header line>` and the host computes the edit from its model.
A cell's text is remembered as the caret enters it, by a click, an arrow or a table key, and
the align is asked for only when that text has changed, so moving through a table that was
not edited never rewrites it.

Outside a table each key falls through to what it did before - list continuation, list
indent, Monaco's line moves. On a read-only document the keys still move between cells, and
nothing that writes is sent.

### Paste as Table

`TabularPaste` reads tab-separated text as spreadsheets put it on the clipboard: a quoted cell
can hold tabs, line breaks and doubled quotes. The first row becomes the header, line breaks
in a cell become `<br>`, and pipes are escaped. Edit > Paste as Table accepts any text with a
row in it. When the preference turns the same thing on for Ctrl+V, the paste asks for a real
grid - two rows, two columns, every row as wide - because a line of prose that happens to hold
a tab must stay prose; it also runs before the image check, since Excel puts a picture of the
cells beside their text. The shell only guesses (two lines and a tab) and lets the host decide.

Edit > Paste as Table also takes delimited text that is not a spreadsheet's. A row with a tab
between cells, or a copy carrying Excel's own clipboard formats ("XML Spreadsheet", "Csv"), still
pastes at once: Excel's text is tab-separated even for one column, and "Smith, John" in a single
cell must not open a question about commas. Text that splits with confidence on another separator
opens the Convert to Table dialog instead; anything else pastes as one column, as before. Ctrl+V's
paste never opens the dialog.

### Data in and out

**Copy Table As** puts the table at the caret, or the one right-clicked in the preview, on the
clipboard as CSV, semicolon CSV, tab-separated text or Markdown. The format is picked at each copy
from a submenu, never in Preferences; the one used last is remembered, carries the
`Ctrl+Shift+Alt+C` label, and is where the list at the caret starts. It reads and never writes,
so it lives under Edit rather than Format, whose whole menu grays on a read-only document.

`TableExport` (Rendering) is the one implementation, shared with `marqora-cli tables`. It parses
the whole document with the renderer's pipeline and takes the Markdig `Table` on the header line,
because a reference link or a footnote can be defined anywhere in the document. Its cell walker
gives the words the preview shows: `<br>` is a line break, math keeps its TeX, an autolink its
address, an image its alt text, footnote marks are dropped. "Markdown as written" in Preferences
copies the source cells instead.

The text slot holds exactly the chosen format. CSV and tab-separated copies also carry an HTML
table, built from the same walk with a short allowlist (bold, italic, code, strikethrough,
sub/superscript, and links only for http, https and mailto), so a spreadsheet or a letter pastes
cells. A line break in HTML is `<br style="mso-data-placement:same-cell">`; a plain `<br>` makes
Excel split the cell into two rows. The borders are `windowtext`, a system color, so no color is
written in C#. A Markdown copy carries no HTML: Word, Outlook and Teams take HTML when it is
there, and would paste a drawn table to someone who asked for the markdown.

Spreadsheets run a pasted cell that starts with `=`, `+`, `-` or `@` as a formula, and an
`=HYPERLINK` in a copied cell is a live link. The formula guard, on by default, keeps such a cell
as text: an apostrophe before it in CSV and tab-separated text, and `mso-number-format:"\@"` on
the HTML cell, which Excel reads as "text". Excel hides an apostrophe only when one is typed into
a cell; in pasted or imported text it shows. The HTML form shows the cell exactly as written, and
it is the one a spreadsheet takes when both are on the clipboard. Numbers with a sign (`-1,5`,
`-5%`) and cells of only dashes are left alone. The HTML marks some unguarded cells as text too:
ones a spreadsheet would turn into something else, such as `02134`, `1/2` and sixteen-digit IDs.

**Save Table as CSV File** writes the same text, without the HTML, as UTF-8 with a byte order
mark and CRLF after every row. It is on the Edit menu, at the end of each Copy Table As submenu,
and on the preview's right-click over a table, where it saves the table drawn there; it writes a
file, never the document, so the preview may offer it. Its Save dialog always opens on a CSV type,
since the command says CSV, and a save does not change the format a copy repeats.

With two or more body rows selected, the submenu reads "Copy 3 Rows As" and only those rows copy,
under the header. A selection inside one cell never narrows the copy. The preview copies from what
it drew: each document keeps a reference to the text it last rendered, and a right-click on a
table sends the source line of its header, so the copy is the table that was clicked even while
the source is being typed in.

**Convert to Table** makes a table from the selection's lines, the block at the caret, or the
inside of a fence tagged `csv`, `tsv` or `psv`, through a dialog with a live preview.
`DelimitedText` (Markdown) reads every separator, with honest differences: tab follows a
spreadsheet's clipboard quoting, comma and semicolon follow RFC 4180 with spaces allowed around a
quoted field, pipe reads each line as the table model reads a row and drops divider rows, and
aligned columns cut each line where every line has a space, so `ls -l` and `docker ps` read as
they look. The same reader is behind `TabularPaste`.

Detection scores each separator on the first fifty records: the column count most records agree
on, and the share that do. Four in five agreeing on two or more columns is a candidate. Comma
and semicolon drop out when the cells read as sentences, since a paragraph with commas in it
splits evenly enough to fool a count. Ties go tab, pipe, semicolon, comma, aligned: in
`a;1,5;2,25` both comma and semicolon give three cells, and a decimal comma is far commoner than a
semicolon in data. Text where every line has a pipe that splits it is pipe text. One line is only
trusted when nothing else would split it. Below that, the dialog opens on the separator used last.

`TableBlock` (Editing) finds the block by structure: the run of lines in one container, stopping
at headings, rules, tables, fences, math, HTML and front matter. A list of one kind is the whole
list, its markers removed. The table goes back into the container it came from. Quote markers
and a list item's content indent are the only prefixes; indentation outside a container never
is, since four spaces of it would make the table a code block. A blank line follows the table
only where Markdig needs one: a line of text straight after a table would otherwise join it.
Inside any other fence, Convert refuses, because a table there would render as code.

`TableFromDelimited` (Editing) writes the table, and Markdig is the authority on whether it is
one. A test parses every converted fixture with the renderer's pipeline and checks it gets back a
table with the same rows, columns and cell text. Two rules come from that test. A pipe is escaped
except inside a code span, where Markdig keeps it in the cell and a backslash would show. A
backtick that does not close a code span within its cell is escaped, because Markdig gives code
spans precedence over column pipes: one stray backtick in each of two rows pairs up across the row
break, and the whole table becomes a paragraph. A column whose body cells all have one
culture-free number shape is right-aligned.

The edit follows Renumber List: the document is read before the dialog and again after it. The
lines are found where they now are, and the edit is refused only if those lines themselves
changed. Insert > Table from CSV File reads the file's byte order mark; without one it tries strict
UTF-8, then Windows-1252 (the legacy code pages are registered at startup) and says so. It refuses
a workbook (`PK`), a file holding NUL bytes, and anything over 20 MB, before reading it whole.

---

## The outline panel

The rows are a flat `ListView` of the visible headings, for the folder panel's reasons (below).
`OutlineSections` in `Domain` decides everything that does not need a window: which heading sits
under which, the rows a set of collapsed sections leaves, and which heading is which after an edit.
`OutlineTreeList` puts back what a tree says to Narrator.

**What is collapsed** is held per open document in `MainViewModel.Outline.cs`, beside the document's
outline, and written nowhere. A render replaces the outline, so the state is carried across by
`OutlineSections.Match`: the surest evidence first, and equal headings taken in order only last, or
two sections trading places would trade state.

**Sections end at headings the outline does not list.** A heading with no words (a bare `##`, a
picture) is left out of the panel but still closes the section above it; `ClosesLevel` carries that.
A heading in a quote or a list is the other way round: listed, but `IsNested`, so it closes nothing
and has no section of its own.

**One path changes the rows.** `RebuildOutlineRows` applies a difference, and selection changes the
list makes while it does are ignored by the view (`IsUpdatingOutlineRows`). Otherwise folding away
the selected row would read as the user picking another and scroll the document.

## The folder panel

One folder, the root, shown as a tree in the left-hand column above the outline. The logic that
does not need a window is its own library, `PaulTechGuy.MQ.Folders`, with its own tests: the
listing, the tree and the rows it flattens to, the watcher and its coalescer, `.gitignore`
reading, file-name rules, the Recycle Bin policy, launch arguments and image links.

**A flat list, not a `TreeView`.** The tree is a `ListView` of the visible rows, each with a
depth. `FolderTree` flattens the expanded folders, and the view model applies the difference
as inserted and removed ranges, never a replaced list, so focus, scroll and Narrator's place
survive an expand. `TreeView` keeps expansion in its containers, which a virtualized list
recycles. Rows are drawn in code in `ContainerContentChanging`, as Find All's are; that is also
where the automation `Level`, `PositionInSet` and `SizeOfSet` are set, and small peers report
the Tree and TreeItem control types with Expand and Collapse.

**Docked or on the edge.** Each panel, the folder panel and the outline, is in one of two places.
Docked, it is in the left-hand column, stacked when both are, split by a remembered proportion.
On the edge, it is a vertical tab on a strip at the window's far left; a click slides the panel
out over the text, starting past the docked column so it never covers a docked panel. Sliding
out moves the panel's own element into a host with a high `Canvas.ZIndex` and a
`TranslateTransform`, and back again when it slides away; there is one element per panel, never
a copy. There is no closed state, which is what keeps a way back on screen: with both panels
closed the first build showed none. Whether each is pinned is session state. A slid-out panel
slides away on a click outside it, `Escape`, opening a file and picking a heading, each a
preference. A click into the preview or the editor never reaches the window as a pointer event,
because the WebView keeps it, so that one is heard through `SetActivePane`.

**The watcher and its limits.** One recursive `FileSystemWatcher` on the root, its buffer at
64 KB, `LastWrite` subscribed only while the date sort is on. Changes are coalesced before they
reach the tree, and a watcher error refreshes at most once every five seconds, so a busy root
cannot fall into a rescan loop. A look stops at 20,000 entries and says so; at most two probes run
at once, and every probe and walk is canceled when the root changes. A watch that cannot start,
which is common on a share, leaves the panel on Refresh.

**Rename and delete belong to the workspace.** `DocumentWorkspace.RenameAsync` and `DeleteAsync`
do the work on disk, because the workspace already holds the watchers, the read-only marks and
the pins that have to move or go with the file. A rename raises `WorkspaceChange.Renamed`, not
`Saved`: `Saved` means clean, and only the active document runs the tail that re-points the
preview and republishes its links, since that tail activates the tab. Operations on one document
are serialized with a per-document hold that `SaveAsync`, `SaveAsAsync`, `RenameAsync` and
`DeleteAsync` all take, so an autosave cannot land between the recycle and the tab closing and
write the deleted file back. What the workspace does not know about, the view model follows:
recent files, the closed-tab records Reopen Closed Tab uses, and recent folders. The panel lands
its own change on the tree at once rather than waiting for the watcher, whose report then changes
nothing; while a rename box is open the tree holds still, and changes wait until it closes.

**Delete is `SHFileOperationW`**, with `FOF_ALLOWUNDO`, on an STA thread, behind `IRecycleBin`
so the workspace can be tested without a shell. Whether a delete will really be recycled is
decided before asking, by `RecyclePolicy` from the drive's type and its Recycle Bin settings, so
the confirmation can say *permanently* when it will not. The same walk counts the files carrying
the Windows read-only attribute, which the confirmation names but does not enforce.

**Menus.** The panel's right-click menus come from `FolderPanelMenus`, built per row as they open.
It keeps its own `Writes(...)` list rather than the main window's, and *Insert Link in Source* is
the one item on it. That item runs through `RunEditAsync` with `EditGate.Writable`, which drops
`CanFormat`'s focus terms: it is picked with the keyboard in the panel, and `CanFormat` is false
there by design.

---

### Git marks

The folder panel, the status bar and a tab's tooltip say how a file differs from the last commit.
Everything that decides it is in `PaulTechGuy.MQ.Folders`, where it can be tested: `GitRepository`
finds the repository by reading files, `GitProcess` runs Git, `GitComparer` compares,
`GitStatusReader` puts those together into a `GitSnapshot`, and `GitStatusService` decides when.

**Never `git status`.** A repository's own configuration can name programs for Git to run: a file
system monitor, a clean filter, an extension. `git status` runs them, so opening a folder somebody
sent you would run what they put in it. Marqora asks only for listings (`ls-tree`, `ls-files`, and
the configuration as text), with the monitor switched off, and compares the files itself in C#.
`GitProcess` has a fixed list of commands and throws for any other. `GitHostileRepositoryTests`
plants a program in each of those places, proves with `git status` that it is armed, and then
checks that reading the marks does not start it. A new command goes through those tests first.

Git is never looked for until a `.git` has been found, so a folder outside a repository starts no
process. It needs 2.38. The reasons for having no marks are `GitUnread`, and the panel's `…` menu
says which.

What comes of comparing without Git's filters:

- A file under a clean filter (LFS, git-crypt) that has been touched since it was checked out is
  marked modified, because its content on disk is not what the commit holds.
- A change of line endings alone is not marked.
- Deleted files are not shown: there is no row to put a letter on.
- Staged and unstaged look the same.

`GitStatusService` keeps two lanes, one for the panel's root and one for the active document, which
is asked about alone only when the root does not already cover it. A lane runs once at a time, two
seconds apart unless a save asks, and rests for five minutes after two timeouts running. Typing
never asks. It watches the top of the Git folder for commits made elsewhere, and waits for half a
second of quiet, because a commit with a slow hook only settles when `HEAD.lock` goes. The last
answer stands until the next arrives, so the letters do not blink.

## Secondary windows

Every window that is not `MainWindow` derives from `Views/PaletteWindow.cs`. It exists because
three of them were about to carry the same code: the cheatsheet and Find All each had their own
copy of all of it — including the caption color table, written out twice with the same hex
values — and a preferences window would have made a third. What actually differed between them
was a name for the log, a minimum size, and which settings property the placement lands in.

What the base owns is the window itself: a resizable palette that floats above the editor, stays
out of Alt+Tab and the taskbar, paints its caption to match the theme, and remembers where it was
left. Subclasses keep what is genuinely theirs — their content, when they show and hide, and what
they do about a theme change beyond the caption.

There are six: `CheatsheetWindow`, `FindAllWindow`, `PreferencesWindow`, `BookmarksWindow`,
`FolioWindow` and `ExportReportWindow`. They divide into two kinds, and which kind a new one is
decides how it is built. The first four are **kept and hidden**, because what is in them is worth
coming back to — the last search, the scroll position, a page of settings, a filtered list. The
last two are **built per use and closed**, because each describes one particular thing that has
already happened, and stale advice about a share or an export that has since been done again is
worse than no window.

**The splash screen is the one exception, and it is deliberate.** `SplashWindow` derives from
`Window` directly, because everything the base owns is wrong for it. It has no owner, because it
is up before the main window exists. It remembers no placement, because it always opens in the
middle of the display the main window is about to open on. And it has no caption to theme,
because it has no caption. It is shown from `App.OnLaunched` after the settings load and before
`MainWindow` is built, waits for its first frame (at most 600 ms) so the build that follows on
the same thread does not leave an empty frame on screen, and stays on top of the main window as
that comes up. It closes once it has been shown for 2.5 seconds and the main window is up, or at
a click. A click that comes before the main window exists is remembered rather than acted on:
closing the app's only window would end the process on its way in. It takes no keys, so typing
at once reaches the editor underneath. Its design is fixed rather than following Light/Dark; its
gradient is Marqora's teal darkened in code, not a second set of hex values, and every fact it
shows is read from where it is already kept (`AppVersion`, `AboutDialog`, `ProjectLinks`).
*Preferences > Files > Show the splash screen* turns it off. Do not take it as the model for a
seventh secondary window; it is not one.

The pop-out windows for a diagram or a picture are not secondary windows either. They are the
reader's own windows, in the taskbar and free of the editor; *Image windows* below says why.

`BookmarksWindow` is the one that never goes stale, and so never has to say so. Its rows are not
a snapshot: they are the bookmarks store, which the source pane reports into as the text moves,
rebuilt at most every 250 ms and changed in place so the list does not jump while someone types.
A row goes to a bookmark by its id, never by the line it shows, so a row that is a moment behind
still lands on the right line. What it cannot see from the store, whether a closed file can still
be found, is looked up in the background whenever it comes to the front.

**Placement is the base's job, not the subclass's.** `SavedPlacement` and `StorePlacement` are the
two abstract members, and they are the whole of what a window has to say about where it lives;
`RestorePlacement`, `CapturePlacement` and `TrackPlacementChanges` do the rest. The stored
property follows the nullable-plus-`[JsonIgnore]`-companion pattern that `CheatsheetPlacement`
and `FindAllPlacement` use, for the reason under *Persistence*: a property initializer does not
run for a key absent from the file.

**A default size is a design size.** `DefaultFolioWindow` and the rest say what a window needs at
100% display scale, while Windows places windows in physical pixels and content grows with the
scale. `RestorePlacement` multiplies a default by the scale of the display the main window is on,
then holds the result to that display's work area, in `WindowSizing`. A size someone chose by
dragging is already physical and stands as it is. A window nobody can resize has no chosen size, so
it is scaled at every opening and moved if it would run off the display. The minimums are not
scaled: they are only the floor for dragging.

`SurfaceBrush` and `ApplyTitleBarTheme` are how a code-built surface gets a color. That is not
convenience — a theme resource looked up in code resolves against the *application's* theme,
which is the operating system's rather than the one the user chose in Marqora, and Find All
below records what that cost.

### Nothing in the app is modal

There is no `EnableWindow`, no owner-disabling and no modal helper anywhere in Marqora, and every
palette window is modeless — Preferences included, which is the one most people assume
blocks.

`EnsureOwned` is not modality and should not be mistaken for it. It sets `GWLP_HWNDPARENT`, which
keeps a window above the main one and minimizes it alongside; input still reaches the editor.

So a window whose content can go stale says so rather than preventing it. Find All is the worked
example: it watches `IWorkspaceService.Changed`, marks its results out of date and offers to run
again, because reshuffling rows under the reader would be worse than letting them ask. Any later
window built on a snapshot of the workspace — a share preflight, an export set — has the same
problem and should take the same answer.

`ExportReportWindow` is the case that paragraph predicted, and it took the same answer with one
addition. Its rows carry **line numbers from the document as it was exported**, and a row is
clickable: picking one takes the caret there. An edit underneath it does not only make the list
out of date, it makes every row an invitation to land the caret in the wrong place. So the first
real edit to that document fades the rows, shows the amber notice, and **stops them navigating at
all** — a row that cannot be trusted does not offer. The alternatives were both refused here:
locking the editor while the window is up would impose a read-only state nobody asked for, and
real modality is the cost above.

The app does have a read-only state now — see *Read-only documents* below — and it does not
change this decision. That one is a mark the user puts on a document and takes off again, on
their own initiative and for as long as they choose. A window silently freezing whatever
document it happened to open over is the opposite thing wearing the same name.

Real modality would be a first for the app, and it is not free: the owner has to be disabled and
re-enabled around the window's whole lifetime, and an exception escaping in between leaves the
main window permanently dead with no way back but killing the process.

---

## Image windows

A picture in the preview opens in a window of its own on a double-click, or from **Open Image**
and **Open Image Maximized** on the preview's right-click menu. This is how the pieces
fit.

**Not a secondary window.** `ImageWindow`, like `DiagramWindow`, derives from `Window` and not
from `PaletteWindow`. A pop-out is something the reader arranges, perhaps on a second monitor and
behind the editor. It belongs in the taskbar and Alt+Tab, has no owner, and remembers no
placement. Each opens cascaded from the main window (`PopOutCascade`, shared by both kinds) and
sized to what it shows. `ImageWindow` shares the caption theming and
the surface brush with the palettes, through `WindowChrome.cs` in `MQ.Ui`, which `PaletteWindow` now
calls too. `DiagramWindow` predates it and still themes itself.

**From the preview to a picture.** The page posts `imageActivated` with the picture's address,
and the host raises `IPreviewHost.ImageActivated`. `MainViewModel` hands the address to
`Domain/PreviewPictures.Resolve`, which turns it into one `PreviewPicture`:
- a file under `https://marqora.document/` becomes its path on disk;
- a review's picture held in memory, or a `data:` address, becomes its bytes;
- anything else (a web address, a link) becomes nothing, and no window opens.

The picture's `Key` is the lowercase path, or a hash of the bytes. `ImageWindowService` keeps one
window per key, so the same file double-clicked from any tab brings its existing window forward.

**The preview never changes the source, and this adds nothing that does.** Neither menu item is
registered with `Writes(...)`, and nothing on the window's own menu writes: the file is read,
copied to the clipboard, or handed to another program.

**One native image, its own view math.** The window shows plain pixels in one `Image` and
applies its own scale and offset, rather than using a `ScrollViewer`, so that the wheel zooms
toward the pointer and fitting is shrink-only. Real size is one picture pixel per screen pixel
(`RealScale` is `1 / RasterizationScale`). A picture over 24 megapixels is first decoded at
screen size and decoded in full only once it is zoomed past that. Actual Size by name (Ctrl+0,
**100%** or the menu) also grows the window to fit the picture, within the work area; that is
the one time an open window resizes itself.

**SVG is drawn by a web view and shown natively.** `SvgImageSource` leaves out text and
arrowheads, which is most of a labeled diagram, so `Views/SvgRasterizer` draws the drawing with
the preview's engine. It holds a one-pixel, invisible `WebView2` that draws the SVG on a canvas
and hands back PNG bytes. The window then shows those as it would a photo, and draws again at
the shown size when the zoom settles. Three fences keep that engine off the network:
- `SvgExternalReferences.Strip` removes every outside reference first;
- the drawing is loaded as an image, which runs no script and loads nothing;
- every request the web view makes is answered in `WebResourceRequested`, from memory for the
  page, its script and the drawing, with a 403 for anything else. The page's content policy
  names only those, and navigation and new windows are cancelled.

**What the file records, and only that.** `Domain/ImageFactsReader` and `Domain/ExifReader` read
each format's own fields from the bytes (PNG `pHYs`, `tRNS`, `acTL` and `eXIf`; JPEG JFIF and
EXIF; GIF blocks; the BMP header; WebP chunks). They do not ask `BitmapDecoder`, which reports
96 or 72 DPI for a file that records none and so cannot say when there is no DPI. The title
shows the DPI only when the file has one. The info panel shows nothing that was not read from
the file, and a location is shown as coordinates, never as a link.

**Following the file.** A window with a file watches it through `IFileWatcherFactory`. A change
is compared byte for byte, then decoded again. The zoom is kept when the size is the same, and
the picture is refitted when it is not. A removal keeps the last picture, marks the title
*(deleted)* and grays Open in Default App. A picture that cannot be decoded still opens, with
its facts and the two file buttons.

**Copy Image** goes through `ClipboardImage.SetAsync`, the same path as a copied diagram: one
bitmap, flattened onto white, because a copy is output and output is light. A photo is turned
first, so it pastes as it is shown. An SVG is drawn at its shown size, capped at 8192 pixels.

---

## The cheatsheet window

The second window in the app, and the second WebView2. It shows `webshell/cheatsheet.md`
rendered through the same Markdig pipeline as the preview, so the reference cannot disagree
with the renderer it documents.

It has its **own page** rather than being another view inside `shell.html`. That means no
Monaco, no editor, no tab machinery and no AMD loader are ever created for it, and its CSP
can drop `unsafe-eval`, which only Monaco needed. The one thing shared with the preview is
`app.css` — that is what makes a heading or a table look identical in both. Mermaid still
runs in the same off-screen frame the preview uses, so there is one diagram engine with one
set of options rather than a second copy that could drift.

**Closing it hides it.** Rebuilding a WebView costs the better part of a second and would
throw away the scroll position, and this is a window users dismiss and recall constantly.
`AppWindow.Closing` is cancelled and the window hidden instead; only application exit truly
closes it. That has a consequence worth stating: a hidden window is still an open window, and
WinUI keeps the process alive until every window is closed, so `MainWindow`'s closing handler
must close the cheatsheet or the app would linger invisibly after its last window went away.

### Why the toggle asks "can you see it?"

The menu item lives on the main window, so by the time it is invoked the main window is in
front and the cheatsheet never is. A rule phrased in terms of focus would make the hide
branch unreachable. A plain visible/hidden flip has the opposite failure: it hides a window
buried behind the editor, and the menu appears to have done nothing.

The question that actually matters is whether the user can see the cheatsheet right now.
Windows has no "is this obscured" call, so `CheatsheetService` asks the shell what sits at a
spread of points across the window with `WindowFromPoint`, resolving each hit to its root
with `GetAncestor`. If any point comes back as the cheatsheet, it is visible and the user is
dismissing it; otherwise they are asking for it. Nine samples is enough to tell "buried
behind the editor" from "sitting beside it", which is the only distinction being drawn.

The menu item's tick is bound to the window's actual visibility, sourced from
`AppWindow.Changed`, not to the command — so dismissing the cheatsheet with its own close
button unticks the menu too.

The caption is colored by hand from the theme. Left alone Windows draws it in the user's
accent color, which on a window that is almost entirely one document reads as a stripe of
unrelated color. The main window sidesteps this by extending its content into the title bar;
this one is too small to give up the caption, so the caption is painted instead.

---

## Find All

`Ctrl+F` is Monaco's own find bar and always was. Find All is a different question — "where
does this appear?" rather than "take me to the next one" — and it is answered in C#, not in
the editor.

**The search never crosses the bridge.** A search of the tabs has every text in memory already:
`IWorkspaceService.Documents` holds a `MarkdownDocument` per tab with its full `Text`.
Searching all of them is therefore a loop over strings this process already has, with no
round trip to the WebView and nothing to ask Monaco for. `PaulTechGuy.MQ.Finding` does the
work, which is why it can be a plain library with no dependency on the UI and 37 tests
holding its line and column numbers in place.

The workspace's copy trails the editor by the 160ms text debounce. That cannot matter here:
reaching this window and typing a term takes far longer than the debounce, unlike `Ctrl+B`,
which fires one keystroke after typing and does have to ask the editor for fresh text.

**Matching is line by line**, so a pattern cannot span a line break even in regular-expression
mode. A results list is a list of lines and a match covering three of them would have no row
to sit on; the trade is that `^` and `$` anchor per line without `Multiline` entering into it.
Line breaks are counted as the editor counts them — CRLF, LF and a bare CR each end one — so
a file with mixed endings still reports the numbers shown in the gutter. The finder never
splits a document into an array of lines: it walks spans and materializes a string only for
lines that hold a match, shared across every match on that line.

Two ceilings keep a loose search from taking the window down with it: 5,000 matches, and one
second per regular expression per line. The finder collects one match *past* the ceiling and
throws it away, which is the difference between "exactly five thousand" and "more than we
will show".

### Searching a folder

The third scope is the folder panel's folder, or one below it through *Find in Folder...*.
`FolderFindSource` hands the finder its documents one at a time: `DocumentFinder.Find` takes an
`IEnumerable`, so one file is in memory at once, and nothing past the match ceiling is read.

`MarkdownFolderWalk` reads the disk for itself, because the panel's tree knows only the folders
somebody has expanded. It keeps the panel's rules and order: folders first, natural name order,
always-hidden folders not entered, `.gitignore`d files included. It differs in three ways. A link
below the start is not followed, since one pointing back up would never end. A folder that cannot
be read is counted rather than passed over in silence. And it stops at 100,000 entries, because a
panel can be pointed at a drive.

A file with a tab is searched as the tab has it, and that is asked *before* the rules that pass
over a file: online-only, over 16 MB, unreadable. None of those may leave out text that is already
in memory. Whatever is passed over is counted into the status line by `FindSummary`, because "no
matches" means little if three files were never read. An online-only file is skipped because
reading it downloads it, and nobody asked for that.

`FindScopes` holds the choice. Whether a folder is searched is its own setting, `FindInFolder`,
and not a third `FindScope` name: an older version cannot parse an enum name it does not know, and
answers a settings file it cannot parse by starting again from defaults. The folder asked for by
*Find in Folder...*, and the tabs `Ctrl+Shift+H` falls back to, last until something else is picked
and are never stored.

**Only a click or Enter opens a file.** Selection shows a match in a file that has a tab and does
nothing for one that has not, or walking the list would open forty tabs. So the list has item
clicks on, and Enter is taken in `PreviewKeyDown`: with item clicks on, a row takes Enter as a
click and `KeyDown` never sees it. On a file with no tab, Enter leaves the keyboard in the list, as
a click does, so the keyboard alone can open one and walk on; Enter again goes to the text. It acts when the key
is let go: on the press, a held key went on repeating in the text and typed over the match. A double-click is noted when reported and acted on when the
button comes up, as in the Bookmarks window, because the release would otherwise pull the keyboard
back to the row.

Handing the keyboard over also has to survive XAML's memory. It can still have the WebView down as
focused after Windows took the keyboard from it, and focusing what is already focused does nothing.
So when the main window is not in front, `FocusWebView` goes to the panel around the WebView first
and then to the WebView, which makes it a real change.

Opening takes as long as the disk does, and always brings the file forward. `FindPicks` keeps the
newest pick, so a slow file picked first does not end up over the match picked after it, and files
are opened one at a time so that a double-click cannot make two tabs of one file. A file that will
not open is reported on the main window's status line, never in a dialog, which would come up
underneath this window.

**Replace All is not offered for a folder**, since it would rewrite files nobody has open and no
`Ctrl+Z` would bring back. The button is down, and a line beneath it says why and offers the tabs.

### Results are a snapshot, and are checked before they are used

Re-running the search on every keystroke would reshuffle the rows under the reader; clearing
them would be worse. So the list stays put and says it is out of date, sourced from
`IWorkspaceService.Changed` — and because documents are immutable records whose edits
allocate a new string, reference equality on the text is an exact, free version stamp.

`FindSnapshot` keeps that record. For a folder it also follows each file as it is opened, closed,
saved elsewhere or renamed, since each opening gives it a new document id. A closed tab's rows lead
nowhere and are grayed; a closed file is still in its folder, so its rows go on working. The rows
are stale only when the text they came from is no longer what the file or the tab holds.

Opening another folder in the panel keeps the rows too, since they still open their files. The scope
button has changed to the new folder by then, so the same notice names the folder the rows are from,
until the next search or until the panel goes back.

That leaves the real hazard: a row recorded line 40, the user deleted a paragraph above it,
and line 40 is now something else entirely. Selecting the recorded position blindly is how a
results list quietly starts lying. `MainViewModel.Locate` checks the recorded text is still
at the recorded position — one line, almost always true — and only when it has moved searches
that document again for the same text, taking the occurrence nearest the original line.

### Getting the editor there

`IPreviewHost.SelectRangeAsync` is the one new bridge message, and it carries a document id
that the shell treats as a **guard rather than an address**: if the tab on screen is not that
one, the request is dropped. Results outlive tab switches, so a pick can arrive aimed at a
document the editor has already left.

Which makes ordering the whole problem. Workspace changes are applied through
`_workspaceChain`, so `_workspace.Activate(id)` has not switched anything by the time it
returns — a selection sent straight afterwards would reach the shell before the tab did and
be dropped by that guard, and the click would appear to do nothing. The reveal is therefore
queued onto the same chain, behind whatever the activation put there.

Selecting a row does not take the keyboard; `Enter` and double-click do. That is what lets
the arrow keys walk the list with the editor following along, which is most of the value of
having a list at all.

### Stepping the results

`F3` and `Shift+F3` move the selection through the list while the window has focus, which is
the same pair the editor steps its own find with. There is no collision: which one they mean is
settled by what has focus, exactly as `Ctrl+F` already is — the main window's accelerators live
on its own tree and the shell's live inside the WebView, so neither can be reached from a
focused palette.

They step *matches*, skipping the document headings, and the arrow keys still walk every row.
That difference is deliberate. A heading is inert — `ActivateSelectedMatch` only answers to a
match row, so selecting one shows nothing — and if `F3` landed on one it would spend a keystroke
doing nothing at every document boundary. "Next row" and "next match" are different questions,
and the list is one place where both are worth asking. Stepping wraps at either end, and moves
the selection only: showing the match in the editor is already what a selection change does, and
it deliberately leaves the keyboard in the window so the keys keep working.

### Going to the first result on its own

`FindSelectFirstResult`, off by default, is the preference on the Editor page under FINDING.
When it is on, `SearchAsync` assigns the first `FindMatchRow` to `SelectedItem` once the
results are on screen, and moves focus to that row's container.

The assignment is made **outside the `_isPopulating` guard on purpose**. Everything the
feature has to do - activate the document the match is in, split the panes if the preview had
them to itself, select the match in the source - is already what `OnResultSelectionChanged`
does for a click, so the setting reaches all of it by making a selection the handler is
allowed to see. A second path to the editor would be a second thing to keep in step with
`Locate` and the workspace chain.

Two consequences follow from it being exactly a click rather than something gentler. A search
scoped to all open tabs **can change which tab you are on**, because the first match is
usually not in the document you were reading; that is the behavior, not a rough edge. And
focus lands on the row rather than on the list, so the arrow keys walk on from that match
rather than from wherever the list last had focus - `ContainerFromItem` returns null until the
list has been laid out, hence the `UpdateLayout` before it and the list itself as a fallback.

The window reads the preference from `ISettingsService.Current` at the point of use, so a Find
All window that is already open picks up a change on its next search with nothing to notify.

### Three things only running it revealed

None of these fail to compile, and none of them are visible in a diff. They are worth knowing
before building a fourth window or a second code-built list.

**`PrepareContainerForItemOverride` is not routed into a managed subclass of a WinUI
control.** Overriding it on a `ListView` subclass compiles, and never runs: every row drew
itself as the record's own `ToString`, which is a dump of its properties. The results list
fills its rows from `ContainerContentChanging` instead — the documented hook for code-built
content in a virtualised list, and a plain event with no composition in the way. The row
records also carry a readable `ToString` now, so the failure mode next time is a plain line
of text rather than a wall of braces.

A **code lookup of a theme resource resolves against the application's theme**, which is the
operating system's, not the one the user chose in Marqora. `Application.Current.Resources
["ApplicationPageBackgroundThemeBrush"]` painted a black page under light controls on a
machine with a dark desktop and Marqora set to light. The cheatsheet window does the same
lookup and gets away with it only because a WebView covers every pixel of the result. Find
All writes its surface and highlight colors out per theme instead, the way the caption
colors already were.

**The accent overrides in `App.xaml` did not reach a second window's tree.** An
`AccentButtonStyle` button came up in the user's Windows accent rather than Marqora's teal,
which was then the one color in the app that was nobody's choice — so Find All used a plain
button. Both halves have since stopped being true: the teal override was removed from
`App.xaml` deliberately, and the user's accent is now what the tab strip, the change notice and
every dialog already wear. Find All's button takes `MqStyles.PrimaryCommandButton` today, and
the comment above it in `FindAllWindow.BuildQuery` records the same reversal.

### Replace All

`Ctrl+Shift+H` is the same window with one more row. The toggle at the left of the search box
folds a *Replace with* box in and out, the way the editor's own find widget does it, and
everything above it — the term, the three switches, the scope, the results already on screen —
is the same question either way. That is the whole reason it is a mode and not a second
window, and why turning it on re-runs nothing.

**The matches are found twice, deliberately.** `DocumentFinder` walks a line as a span and
reports `ValueMatch`, which is an index and a length: no groups, which is exactly what lets it
leave a line that does not match unallocated. A replacement of `$1` needs `Match.Groups`, and
`Match` needs a real string, so `DocumentReplacer` runs its own scan. What the two share is the
*definition* of a match — line splitting, the whole-word rule, the regex options and the time
budget are all `internal` on `DocumentFinder` and called from the replacer, because a replace
that disagreed with the find that listed the matches would be the worst bug available here:
the user confirms against the count the find reported. A test asserts the two totals agree.

Substitution itself is `Match.Result`, which already implements `$1`, `${name}`, `$&` and `$$`.
It cannot fail — every sequence it does not recognize comes through as literal text — so there
is no error path for the replacement box, only for the pattern. In literal mode the replacement
is inserted exactly as typed, because there is no pattern for a `$` to refer back to. That
asymmetry is the one place the two modes part company, and the help icon beside the box says
which mode it is talking about.

**Nothing new goes over the bridge.** Each document's whole new text is built in C# first — one
forward pass over ascending, non-overlapping matches — and then pushed through the same
`replaceText` message the formatter has always used, one document at a time. `replaceAllText`
in the shell already addresses a tab by id rather than through the live editor, and models are
created when a tab opens rather than when it is shown, so a background tab is reachable without
switching to it. Nothing downstream has to reason about positions shifting as edits land.

**It asks first, and the question has to be visible.** `MainViewModel.OnReplaceAllRequested`
confirms before it writes anything, the way `FormatAllDocumentsAsync` does for the same
"rewrite every open document" shape. But a `ContentDialog` is drawn in one window's popup root,
and a palette is *owned* by the main window, so it always floats above it: a prompt anchored to
the main window would have opened underneath Find All, invisible, with the app waiting on an
answer nobody could see. `IDialogService.ConfirmAsync` therefore takes a `DialogAnchor`, and
`WindowContext` keeps a small registry of the palettes that can raise one. It names the window
rather than passing a `XamlRoot`, which is what keeps the interface free of the UI framework.

**Replace All finds first, always.** It began life disabled until a search had been run, which
meant the button the shortcut promised was dead on arrival and the fix — press a *different*
button — was written down nowhere. A disabled WinUI control shows no tooltip, so the
explanation could not live on the button either. It now runs the search itself and then
confirms, which is also what keeps it honest: the list is rebuilt moments before the scan, so
what is on screen is what gets rewritten. That closes a whole family of drift. Editing the term
without re-searching, changing an option or the scope, or editing a document all used to leave
the rows describing one thing while a replace did another; none of them survive a listing that
is refreshed on the way past.

The one bit that matters is whether the search *finished*. `SearchAsync` returns a `bool`,
false for nothing typed, nothing open, a pattern that would not compile, no matches — and for a
search overtaken by a newer one. That last case is the dangerous one and the reason the return
value exists: `SearchAsync` opens by cancelling whatever is in flight, and a keystroke in the
window (`F5`, `Enter` in either box, a pick from the history) can cancel the replace path's own
search part-way. The cancelled call returns quietly without touching the list, so a Replace All
that ignored the answer would rewrite whatever the *previous* search happened to leave behind.

**What gets replaced is what was listed, not what is open.** `SearchedDocuments` rebuilds the
set from the snapshot rather than calling `Gather`. `Gather` reads the live workspace, and the
live workspace is not what the list describes — with the scope on the active tab it would reach
whichever tab is in front rather than the one searched, and with the scope on every tab it
would sweep in a document opened since. Tab activation is not something the window marks stale
(`NoteWorkspaceChange` ignores any document outside the searched set), so nothing else was
going to catch it.

Two refusals remain, both about not rewriting something unseen. A search that hit the
5,000-match ceiling is refused rather than confirmed: the finder stops scanning *documents* at
the ceiling, so what came back covers an arbitrary part of the workspace, and listing that much
is useful where rewriting it is not. And an empty search term does nothing but say so and put
the keyboard back in the box — the one case the button genuinely cannot act on, answered with a
sentence rather than with gray.

Between the question and the answer, a file watcher or another tab can still move a document,
so each one is checked again immediately before it is written — reference equality on the
immutable `Text`, the same free version stamp the window uses to know its own results have gone
stale. A document that moved is skipped and said so in the status line, rather than having a
rewrite computed before the dialog opened dropped on top of it.

The question itself has to carry more than a count. The dialog is anchored to the Find All
window, which means it dims the list behind it — the rows it is describing are the one thing
that cannot be read while deciding. So when a single document is affected it is named rather
than counted, which is what makes replacing in the active tab safe to confirm after switching
tabs. And an empty replacement box removes every match instead of changing it, which no count
can say, so the dialog says *deleted* in that case. The shortest route to it takes no typing at
all — select a word, `Ctrl+Shift+H`, Replace All — which is exactly why it is worth spelling
out.

Undo is per document, which is what the confirmation promises. That needed a fix in the shell:
`editor.pushUndoStop` only exists for the editor, and the editor is only ever attached to the
active tab, so a background tab used to take the bare edit and Monaco was free to fold it into
whatever edit element that model already had open — one `Ctrl+Z` could have taken back the
rewrite *and* the last thing typed there. `model.pushStackElement` on both sides is the model's
own version of the same thing. Format All had the same latent gap and is fixed by the same
line.

---

## Read-only documents

A document can be marked read-only. The mark is Marqora's own and is remembered by path in
`document-locks.json`, so it survives closing the tab, quitting and coming back next week. It
is deliberately **not** the file's read-only attribute: nothing here reads or writes what
Windows keeps, and a marked document is one this app refuses to write rather than one the
operating system would.

It exists because of autosave. `AutoSaveAsync` writes every dirty document that has a file and
runs `FormatBeforeSaveAsync` first, so without a mark a single stray keystroke in a reference
document reformats the whole file onto disk with no prompt — and autosave's only failure path
is a log line. `Ctrl+Shift+H` across every open tab is the other way that happens.

### Monaco's readOnly is asymmetric, and it takes undo with it

The option is real but it is not the guarantee, and reaching for it alone would produce
something worse than nothing. In the vendored bundle it is option 104:

- `CodeEditorWidget.executeEdits` begins `if(!this._modelData||this._configuration.options.get(104))return!1`.
  So it **is** blocked — and `applyEdits` in `app.js` used to ignore that return, meaning every
  host-computed authoring edit would have vanished silently. It now checks and logs.
- `model.pushEditOperations` is a *model* API and ignores the option entirely. `replaceAllText`
  uses it, deliberately including background tabs — so the formatter, Replace All, heading
  renumbering and a reload all go straight through it.
- **Undo and redo are blocked too**, by the same option: `if(!(!i.hasModel()||i.getOption(104)===!0))return i.getModel().undo()`,
  and `pushUndoStop` alongside them.

That last one is the interesting constraint, and the first answer to it was wrong. `readOnly`
was applied **only while the document was clean**, so that marking one with unsaved edits in it
would not take undo away from work somebody might still need. It produced a worse trap than the
one it avoided: undoing until the buffer matched the file made the document clean, the editor
locked on that transition, and **redo went with it** — so the edits could not be brought back at
all. Losing undo is a nuisance; losing work is not.

So the mark applies at once, dirty or not. `MarkdownDocument.IsReadOnly` is the single predicate,
and the editor and the buffer are both told it — one answer for both, so a keystroke is refused
in both places or taken in both. Letting one hold text the other does not is the failure that
would be worse than having no mark at all.

Unsaved edits in a marked document are therefore held exactly where they are: not written, and
not undoable. Taking the mark off hands the document back with its edits intact, and Save As
carries them out to a new file. Both are one click away, and the status line names the second
when the mark goes on over unsaved work.

### Where the guarantee actually lives

Not in `CanSave`. That only feeds `SaveCommand.CanExecute`, and the accelerators call `Execute`
directly — `RunEditAsync`'s comment says so in as many words — while the tab menu reads
`tab.IsDirty` rather than the command. So `CanSave` grays a menu item and nothing more.

The guarantee is three refusals, each of which **answers** rather than returning quietly:

- `DocumentWorkspace.SaveAsync` stops short of `WriteAsync`, which also keeps it from arming the
  watcher-suppression window or raising `Saved`. It returns false, because every caller
  announces a save the moment it returns and "Saved notes.md" over an untouched file is the one
  thing this must never print.
- `DocumentWorkspace.ApplyEdit` refuses on `RefusesEdits` and answers, because a caller that
  pushed the same text into the editor and had only the buffer refuse it would leave the two
  holding different documents.
- `MainViewModel.SaveDocumentAsync` guards ahead of `FormatBeforeSaveAsync`, so a document about
  to refuse a write is not reformatted on the way to refusing it.

Everything above those is for the message rather than the promise: each command that changes
text calls `RefuseIfReadOnly` first, so the user is told which of the things they just asked for
did not happen. `AutoSaveAsync` filters marked documents out before the formatter runs, and
Replace All excludes them in `FindAllWindow.SearchedDocuments` — *before* the confirmation is
composed, or the dialog would promise twelve documents and quietly rewrite eleven.

### What a mark does not stop

Reload and auto-reload, which read rather than write; `ReloadCoreAsync` assigns through
`with { … }` and never calls `ApplyEdit`, which is what makes that safe. Select All and Copy,
because copying text out is most of what reading a locked document is for — which is why Cut and
Paste moved to `CanAlterText` and Select All stayed on `CanEditText`. Cut degrades to a copy and
says so, since the shell writes the selection to the clipboard before it is asked to delete it.

Save As is the way out, and clears the mark as it goes: the copy lands somewhere else, unmarked,
and the original is untouched. Saving *onto* a marked file is refused whichever command asks.

A document whose file has been **deleted** stands its mark down — `IsReadOnly` is false while
`External` is `Missing`. `IsDirty` counts a missing file as unsaved precisely so the buffer can
be written back over it, and leaving the mark in force there would take away the only way back.

### The close prompt is a deadlock fix

A dirty marked document is offered **Save As** and Discard rather than Save. `ConfirmDiscardAsync`
calls `SaveAsync()` directly rather than through the command, so `CanSave` never runs; the save
would be refused, the document would stay dirty, the method would return false and the tab would
refuse to close. Every tab goes through it on the way out and a false answer cancels the
shutdown — so the plain version makes the app impossible to exit.

### What path keying costs

The key is the full path, resolved through `File.ResolveLinkTarget` so a junction, a symlink and
a `subst` drive do not each get their own mark, and compared case-insensitively like every other
path in the app. Rename or move a file outside Marqora and its mark is left behind, because
there is nothing left to match it against. That is a real limit and the app says so rather than
letting the guard lapse in silence: marks whose file has gone are dropped on load and the count
is reported.

Pruning asks whether the *volume* answers before it asks whether the file exists. The obvious
version — drop anything missing at startup — would unlock a whole shareful of reference
documents the first time Marqora opened away from the network.

A rename or delete made from the folder panel is different: the workspace knows both paths, so
the marks and pins under a renamed file or folder move with it. A delete is refused while a
mark is under it, and takes the pins under it with it. A rename made anywhere else still leaves
its mark behind.

---

## Persistence

`JsonFileStore<T>` has two properties that matter for a desktop app that can be killed at
any moment:

- **Writes are atomic.** Temp file, then `File.Replace`. A crash mid-write cannot truncate
  the real file.
- **Reads never throw.** Missing, empty or corrupt yields the caller's default; an
  unreadable file is renamed `.corrupt` and the app starts normally.

Serialization uses a source-generated `JsonSerializerContext`, so there is no startup
reflection and the layer stays trim-friendly. Derived members such as
`WindowPlacement.HasPosition` carry `[JsonIgnore]`; they are computed, not state.

**Adding a setting has a trap worth knowing about.** A property initializer does not run for
a key that is absent from the file, so any settings file written before the property existed
leaves it `null` — including reference types declared non-nullable. It has caught two
properties so far, `OpenDocuments` and `CheatsheetWindow`, the second as a
`NullReferenceException` the first time the cheatsheet was opened on an existing install. The
pattern in `AppSettings` is to declare the stored property nullable and read it through a
`[JsonIgnore]` companion that supplies the default — `DocumentsToRestore` and
`CheatsheetPlacement`. New reference-typed settings should follow it.

`SettingsService` writes behind a 750 ms debounce. Window resizes, splitter drags and zoom
steps mutate settings many times a second, and every change would otherwise be a disk write.
`FlushAsync` runs on shutdown so nothing is lost.

`FileWatcher` coalesces events over a 300 ms quiet period, because saving from another
editor usually arrives as a burst of Changed, Deleted and Created events from a
write-then-rename.

---

## Web assets

`webshell/` sits outside the C# project directory on purpose. The WinUI resource indexer
walks the project folder and reads Monaco's content-hashed file names, such as
`worker-BIZPAL9O.js`, as resource qualifiers, warning about each one. Keeping the tree
outside the project and copying it with an explicit MSBuild target avoids that, and skips
evaluating several thousand items that need nothing more than a copy.

`build/Get-WebAssets.ps1` pins exact versions and prunes what is not needed: source maps,
and KaTeX fonts in formats WebView2 will never request. The vendor bundle is git-ignored.

At runtime the folder is mapped to `https://marqora.assets` through a WebView2 virtual host.
A real origin is required: `file://` would put the page in an opaque origin, which blocks
the module and worker loads Monaco needs. The document's own folder is mapped separately to
`https://marqora.document` with `DenyCors`, so relative images resolve without granting user
content any access to the shell's origin.

The shell's Content-Security-Policy lists no network origin at all. The preview cannot phone
home even if a document asks it to.

---

## Saying so, rather than leaving a blank box

The policy above has a cost, and for a long time the user paid it without being told. A
document referencing a picture over the web rendered a broken-image glyph and nothing
explained it: `app.js` leaves an absolute URL exactly as written, the policy kills the fetch,
and `LinkChecks` deliberately skipped anything with a scheme. The reader concluded the app was
broken.

Two neighbouring shapes were worse than silent. `C:\pics\shot.png` matched the old scheme test —
a drive letter is one character and a colon — and was waved through as somebody else's URL.
And `../shared/logo.png` was reported as *"No image at…"* about a file sitting happily on the
disk one folder over, which sent people looking for something that was never lost.

**One pass, not a second checker.** The obvious shape was a `MediaChecks.cs` beside
`ImageChecks.cs`, and it is the wrong one: it would overlap `LinkChecks` on every relative path
and draw two marks on one reference. Classification belongs where resolution already happens,
so `LinkChecks.Run` now asks `MediaTarget.Classify` what kind of place a target is and answers
accordingly. `MediaTarget` itself is pure and lives in Domain, because "what kind of target is
this" has one answer whether or not the document was ever saved.

**Loads, not navigations.** Only something the renderer fetches by itself is marked. A link is
never marked however far away it points — nothing happens until a click, and a click works. Get
that line wrong and a README's dozen ordinary links light up, which is the fastest possible way
to have the whole rule switched off.

**A fourth claim, and its own mark.** Red is wrong, amber is broken, gray is incomplete — and
this is none of them. The address is valid, the file is there, the author meant it, and on
GitHub it renders. So it wears dotted violet, and earns a tick in the overview ruler in the
same violet.

> The tick was left out of the first cut, reasoning that a README's row of build badges would
> stripe the ruler and cost the amber ticks the only thing they are good for, which is being
> rare enough to notice. That was the wrong fix for a real problem. Without a tick, the only way
> to find one of these in a thousand-line document is to scroll the whole file looking for an
> underline — and a mark nobody can find explains nothing, which is the entire defect this
> feature exists to close. The separate color is the right fix: a ruler tick has no texture, so
> dotted and wavy are identical at two pixels wide and hue is the only thing that can say which
> claim a tick is making. `editorError.foreground` carries `--mq-blocked` into Monaco — a free
> color slot, since `StyleChecks` is the only source of markers and reports Hint, never Error.
>
> `--mq-blocked` started as an alias of `--mq-important`, one violet being better than two to
> keep in step. That lasted until it had to be read: the callout violet is dark enough that a
> hairline underline and a two-pixel tick both pass for black on white. They are separate values
> now, because they answer different questions — one fills a block in the preview, the other
> draws a hairline in the source pane.

**The ruler has three lanes, and this uses the left one.** Everything had been in the right lane,
so two findings a few lines apart landed on the same few pixels and whichever was drawn second
won outright — a misspelling on line 887 hid a blocked picture on 889 completely, with nothing on
screen to say a second mark existed. Blocked pictures moved to the left lane, which fixed that
pair and left spelling and the link findings sharing the right.

> **One lane each now, which spends the whole ruler.** Blocked left, link findings center,
> spelling right — three categories, three lanes, and no mark this app draws can hide another at
> any distance. Spelling stays put rather than taking the free lane, and that is the part worth
> defending: the center is not really free, because Monaco's find matches and word-occurrence
> highlights draw there. Whoever takes it gets a lane that floods the moment the Find widget
> opens or a word is selected — and misspellings are the numerous kind, the kind somebody scans
> the ruler for, and the kind whose ticks get clicked one after another, which selects a word,
> which fills the center. Handing them the contested lane would have been a lane they could not
> use at the one moment they were being used. Alt text rides in the center as a fourth color,
> the only passenger: it can lose to a broken link, which is the cheapest pair to lose, and it
> can hide neither a misspelling nor a blocked picture.
>
> A fifth category would have nowhere to go. `OverviewRulerLane.Full` exists but overlaps
> everything, so the next one needs a filter — show one category at a time — rather than a lane.

**The ticks are painted for their own size.** They take `--mq-tick-*` colors rather than the
squiggle tokens — the same discovery `--mq-blocked` made alone, now applied to the rest. A squiggle
is several pixels tall with the text it marks beside it, a tick is two pixels on empty background
with nothing to compare against, and the two want different numbers. `--mq-danger` and
`--mq-warning` have relative luminances of 0.15 and 0.16 — under words they read as red and
amber, as ticks they read as two dark smudges. The ruler pair separates by lightness as well as
hue and both clear 3:1 against their background. Only two exist: blocked was already tuned, and
gray beside three hues needs no tuning.

**Raw HTML needed its own reader.** `ReadLinks` walks `LinkInline`, so `<img>` and `<iframe>`
reached no check at all — and pinning a width is exactly why people reach for the tag.
`MarkdownMediaReader` follows `MarkdownAnchorReader`: read from the parsed tree, and HTML
inside a code fence costs nothing to exclude because the parser already decided it is an
example. It marks the address rather than the whole tag, since a tag can carry two of them and
two underlines over one span means only one of them can be right-clicked. That also gives the
repairs something to replace, which an attribute otherwise lacks — `LinkTargetSpan` reads
`](url)` syntax and would find nothing.

> A tag split across lines is deliberately not reported. Every column here is an offset into
> one line, so a tag opening on one line and carrying its address on the next produced a column
> past the end of the opening line — an underline drawn in empty space. Silence is the right
> failure: a mark in the wrong place explains nothing and costs the reader their trust in the
> marks that are right.

**Two things are never done, and both are load-bearing.** A web address is never fetched here,
not even to build a hover thumbnail — nobody asked for it, and a fetch the reader did not ask
for is the thing the mark exists to say never happens. (A Folio *does* fetch, when the author
ticks the box in its preflight and after it has named the sites. That is the same rule, not an
exception to it: the difference is a decision somebody made.) And a UNC path is never probed,
because `File.Exists` on a share
blocks until the other machine answers and this runs while somebody is typing; what can be said
without asking is that it is not beside the document, which is the part that decides whether it
appears.

---

## Output size

A self-contained unpackaged build starts at roughly 247 MB. Three things were removed to
bring it to about 178 MB, none of which Marqora can reach at runtime.

One thing was since added back: `DocumentFormat.OpenXml`, about 8 MB across its own assembly,
its framework and `System.IO.Packaging`. That is a real cost and it was weighed against the
alternative, which was writing a `.docx` by hand - a zip of a dozen XML parts against a schema
Word validates strictly and repairs silently. The SDK is the only part of the build that exists
to serve one feature; it earns it by being the difference between a Word file and something
Word offers to repair.

**The Windows App SDK is referenced by component, not by metapackage.** `Microsoft.WindowsAppSDK`
also pulls in `.AI`, `.ML` and `.Widgets`, which carry `onnxruntime.dll` and `DirectML.dll`:
about 42 MB of machine-learning runtime. `Directory.Packages.props` names Base, Foundation,
InteractiveExperiences, WinUI, DWrite and Runtime instead. None of those depends on the AI
components, so the payload is never restored rather than being deleted afterwards. Bump the
component versions together when upgrading.

**Non-English WinUI resources are excluded.** WinUI ships the strings for its built-in
controls, context menus and screen-reader announcements as `.mui` files, one folder per
language: 86 folders for an app whose own text is English only.

> Be careful here. English is itself a `.mui` rather than being baked into
> `Microsoft.ui.xaml.dll`, so `en-us` and `en-GB` must survive. Excluding *every* language
> leaves the stock controls with no strings at all.
>
> The exclusion goes through `MicrosoftWindowsAppSDKFilesExcluded`, an item the SDK
> subtracts from its payload list inside `AddMicrosoftWindowsAppSDKPayloadFilesFromComponents`.
> It exists solely for consumers to populate, which makes it the supported hook. Filtering
> `None` or `ReferenceCopyLocalPaths` instead does not work: the SDK creates those items
> inside that target, after the point where such a filter would run.

**Monaco's unused language workers are pruned during restore.** Monaco carries language
services for TypeScript, CSS, HTML and JSON, roughly 16 MB. Marqora only ever creates
markdown models, and a language worker is fetched only when a model of that language exists.

> `build/Get-WebAssets.ps1` removes only the payloads under `vs/assets` and `vs/language`.
> The small AMD wrappers sitting directly in `vs/` (`ts.worker-<hash>.js` and friends) are
> static dependencies of `vs/editor/editor.main` and must stay, or the editor fails to load
> at all. The core `editor.worker` is kept as well; that one is genuinely used.

## Testing

One project under `tests/` for each library, run with `dotnet test`. xUnit v3 and Shouldly; `Directory.Build.props`
recognizes anything under `tests/` and turns on the test SDK, so a new one needs no wiring beyond
a reference to the project it exercises. The export tests are the exception to "no UI": they
start a real headless browser (*Headless rendering*), so they need the WebView2 runtime and a
desktop, and a collection apiece keeps them to one browser at a time.

**Fakes are hand-written.** `NSubstitute` is pinned in `Directory.Packages.props` and used by
nothing: a fake with a name and a doc comment saying what it stands in for reads better than a
mock built line by line at the top of each test, and it can carry the small amount of behavior a
test actually needs. `tests/PaulTechGuy.MQ.Services.Tests/Fakes.cs` is the pattern, and the fake
spelling engine is the clearest example — it doubles as the second implementation of
`ISpellingEngine`, which is the cheapest proof that the seam is real.

What the seams buy:

- `MarkdigMarkdownRenderer` is synchronous and takes only a logger. Give it markdown, assert
  on the HTML.
- `AppPaths` has a second constructor taking a data root and an install root, so repository
  tests can point at a temp directory.
- `Markdown` and `Spelling` reference nothing they cannot be handed, so both test without a
  language pack installed or a file on disk.
- `SettingsService`, `RecentFilesService` and `DocumentService` depend only on interfaces.
- `MainViewModel` depends on interfaces throughout, including `IUiDispatcher`, `IDialogService`
  and `IPreviewHost`, so it can be exercised with no UI thread and no WebView.

The gap worth naming: **the composition root is not tested**, and it has bitten once. A
null-object registration won a `TryAdd` race against the real one and silently disabled a feature
that looked implemented. `SpellingRegistrationTests` pins what one layer must *not* register,
which is the cheap half of that lesson; the wiring as a whole is still only exercised by running
the app.

---

## Things deliberately left out

- **Tab tear-out**, dragging a tab into its own window. `TabView` supports it, but it needs
  a second window hosting its own WebView and a way to move an editor model between them.
- **MSIX packaging.** The app is unpackaged and self-contained, so there is no certificate
  to manage. File associations would need registry entries; the seam is there when wanted.
- **Trimming the vendor bundle further.** Monaco's language workers are around 9 MB and are
  never fetched, because only markdown models are ever created. They could be deleted from
  the restore script, at the cost of a bundle that no longer matches the upstream package.
