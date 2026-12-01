# Outline sections: collapse and move

A lightweight plan for two outline features: collapsing a section, and moving one from the
keyboard, a menu or by dragging. Written 2026-11-24 against `dev` at `a20f53d`, and revised the
same day after a one-agent adversarial review, logged in section 7.

Collapse is moderate and safe, and ships first. Move is larger than it looks: it rewrites the
document, and most of its cost is making sure it cannot do so wrongly (section 4.3). Drag is last,
because the menu and keyboard commands are complete without it.

**Status, 2026-11-25: collapse is built; moving is dropped.** Paul decided moving sections is too risky
and complicated for how much it is wanted. Everything here about moving (D4 to D9, 4.2 to 4.7, WP-3
to WP-7) is kept as the record of why, and is not to be built without a new decision.

---

## 1. Paul's answers, 2026-11-24

1. **A move may start from the outline: agreed.** The `CLAUDE.md` sentence on where text changes
   start gains *or the outline, for moving a section*. The same commands are in the Format menu,
   and moving is grayed in Preview view.
2. **Levels never change: agreed, and numbers the author wrote are updated** (D7, section 4.6).
3. **Links from other files: move and say so** (D9, section 4.7). Links inside the document are
   repointed. When a move changes an anchor, the status line says links from other files may be
   affected. There is no prompt, and other files are not searched.
4. **Refusing a move for a good reason: agreed.**

---

## 2. What a section is

A heading and everything to just before the next heading at the same level or above, or the end
of the document. Boundaries come from **every top-level heading**, including those the outline does
not list because they have no words (`# <img src="logo.svg">`, a bare `##`). A heading inside a
quote, list or container is part of the section around it: it has no section of its own, and
cannot be collapsed or moved.

---

## 3. Decisions

| # | Decision | Why |
|:--|:---|:---|
| D1 | Collapse state is in memory per open document, starts expanded, and is never saved | Nothing is stored per document |
| D2 | A typed filter ignores collapse; clearing it restores the collapsed rows | A match hidden by collapse would look like no match |
| D3 | The highlight goes to the nearest listed heading above the caret and expands nothing | What the depth limit does today, with the same code |
| D4 | A section may land only where the heading after the gap is at its level or above, or at the end | No other heading changes parent. Up and Down between siblings always satisfy it |
| D5 | Moving needs: no typed filter, not Preview view, not read-only (which includes under review), a top-level heading | Gaps must be certain, undo must have an editor, and the read-only rule |
| D6 | One move is one Ctrl+Z | As every other command |
| D7 | Section numbers the author wrote in headings are brought up to date by the move, in the same Ctrl+Z | Paul, 2026-11-24. A section numbered 4 sitting second is wrong |
| D8 | A move that fails the check in 4.3 is refused, with a reason | Better refused than wrong |
| D9 | A move that changes an anchor goes ahead, and the status line says links from other files may be affected | Paul, 2026-11-24. Few documents have such links, a prompt would appear on most moves in a numbered document, and Ctrl+Z undoes it |

---

## 4. Design

### 4.1 Collapse

- **Rows.** A chevron for a section with listed subsections; the same space without one, so text
  lines up. The list stays flat, with collapsed descendants left out.
- **One row-diff path** for collapse, edits and moves, replacing today's clear-and-refill. Headings
  compare with their line number, so any newline above the last heading currently rebuilds every
  row. Row line, number and expansion become observable, which makes the row class and its
  template mutable. The folder panel's row changes are the pattern.
- **Rows, shown headings and selected index change together,** under the guard that already marks
  a selection as the panel's own; then the index is set; then the highlight is recomputed. Removing
  the selected row must not scroll the document.
- **Mouse.** Clicking the chevron toggles and does not go to the heading. It must take the press
  before the row does, and the tap handler must ignore it, because that handler hears handled
  events.
- **Keyboard.** Right expands, then goes to the first child; Left collapses, then goes to the
  parent. Going to a row scrolls the document, as Up and Down do today.
- **Right-click menu**, new to the outline: Collapse or Expand, Collapse All, Expand All, then the
  move items. Shift+F10 and the Menu key open it.
- **Keeping state through edits,** undo and reload. Match old and new headings that are unique by
  (level, text) first; then equal ones in order; then a single unmatched heading between matched
  neighbors, which is a rename. Anything else is expanded.
- **Narrator.** Tree, level, position, expand and collapse. The folder panel's list and peers are
  tied to its own row type, so this is a second set or a shared one.

### 4.2 Move

- **Move Section Up and Down,** in the row's menu and the Format menu. Before the previous sibling,
  or after the next. In the Format menu they act on the section holding the caret.
- **Alt+Up and Alt+Down** as accelerators scoped to the outline list, as the Folio window does.
  Focus stays on the moved row so the key repeats. Monaco's own Alt+Up is untouched.
- **Drag (last).** A line shows the gap, indented to the section's level; where D4 forbids it there
  is no line. Gaps only, no *drop onto*. The gap after a collapsed row is after its whole section.
  The list scrolls at its edges; Escape, a tab switch or a rebuild cancels. The package carries a
  private format and no text, so the WebView is not a target, and `CanReorderItems` stays off.
- **Hidden subsections,** collapsed or beyond the depth limit, move with their section and keep
  their state.
- **After a move** the source shows the heading in its new place, with the caret on it.

### 4.3 The safety check

Parse the live text, move the run of lines, parse the result, and accept it only if:

1. **Blocks.** The result's top-level blocks are the original ones, same type and same source text
   ignoring blank lines at the seams, in exactly the expected order. This catches an unclosed
   fence, container or comment swallowing its neighbor. Markdig's synthetic groups for footnotes
   and link definitions are left out: both report line 0 and neither is where it was written.
2. **Links.** The ordered list of link addresses, duplicates kept, is the original list rearranged
   with the sections. Compared **before** repointing. This catches two definitions of one
   reference changing which wins. Footnote text is compared by label.
3. **HTML.** No tag pair spans the gap or either edge of the section. Count only `details`, `div`,
   `section`, `table`, `center`, `ul`, `ol` and `blockquote`, outside comments, scripts and code.
   Any other tag is ignored: `<your-name>` and `List<String>` in prose parse as HTML, and many
   ordinary tags are never closed.
4. **Anchors.** Anchors from the two parses are compared, and in-document links to a renamed one
   are repointed in the same edit. Afterwards every link addresses the same heading as before.

Blank lines are normalized only at the seams the move touches. Final-newline state and line
endings are kept; the whole-document context already carries both.

### 4.4 Plumbing the edit needs

None of this exists today, and the review found the first two would have broken the feature.

| Need | Today | Change |
|:---|:---|:---|
| Never edit the wrong document | The version check does not say which document; each tab has its own model and counter | The context carries a document id; `applyEdits` refuses a mismatch |
| Keep focus in the outline | The host focuses the WebView, the shell focuses the editor, and the pane then clears the outline's focus and dismisses a slid-out panel | A keep-focus option through host and shell on every exit, then focus the moved row |
| Know whether it landed | A stale or refused batch is silent | A result: applied, stale or refused. Status text, matching and focus act only on *applied* |
| Repeat Alt+Up at once | Rows wait for the debounce and a render | On *applied*, take the outline from the check's own parse |
| Gray the commands | `CanWriteFromChrome` raises no changes | `CanMoveSection`, raised from read-only, document, view mode, filter, outline and caret section. It also gates drag start, Alt+Up and the write path |

The section is found again in the live text by its place among headings, its words and its
neighbors; if that is not certain, nothing happens and the status line says so. The move also
drops overlapping requests, as authoring commands do.

### 4.5 Order of the steps

1. Move the lines, and run the safety check (4.3) on that plain move.
2. Work out the new numbers (4.6), or find that the document is not one to renumber.
3. Repoint links and update link text, from **one** map of old target to final target. Each link is
   resolved to the heading it opened before the move and given that heading's final anchor, read
   off the original text, so two anchors that trade places cannot chain.
4. Parse the final text and require **exactly** what was planned: the expected headings, old source
   text plus planned number; the plain move's blocks apart from the planned spans; the plain move's
   links apart from the planned changes.

If step 4 fails with renumbering, the move is made without it and says so. If it fails without,
the move is refused (D8), as it is when a link's new anchor would open some other heading: anchors
are not always unique (*Notes, Notes, Notes 1* gives `notes-1` twice), and a raw `id` can take one.

**The edit.** One batch, one Ctrl+Z: a single replacement from the first changed line to the last,
with numbers and links already in it, so no two edits can overlap. Lines are joined with `\n` only,
because the shell turns each `\n` into the file's ending without looking for a `\r` first.

### 4.6 Renumbering

*Number Headings* cannot be reused: it numbers headings the author left unnumbered, and applies one
punctuation style throughout. Its detector can, but a heading it marks only *agrees with the count*,
and half of them agreeing is enough for it. Renumbering the marked ones alone would turn a correct
document wrong. So:

- **All or nothing.** Numbers change only when the count explains **every** top-level
  heading that starts with a number, and no numbered heading sits under an unnumbered one at or
  below the level counting starts from. Otherwise the section moves, no number changes, and the
  status line says so.
- **What that leaves out,** each moved without renumbering: a document already misnumbered; `1.0`
  chapters over `1.1`; a year or version opening a heading among the numbers; numbering within a
  named parent (*1.1* under *Phase 1*); counts that start at 0 or 2, or that restart in each part
  and have unnumbered headings among them.
- **Not seen as numbers at all:** `1\.`, `**1.**`, `` `3.` ``, a number inside a link, `A.1`, `IV.`,
  *Step 2*, *Appendix B*. These move in silence, as unnumbered headings do.
- **New numbers** come from the count that explained the document, run over the same set of headings:
  its start level, and whether unnumbered headings are counted. The detector has to report which;
  today it is private. If a new number has a different number of parts from the old one, nothing is
  renumbered.
- **Dress is kept:** `2.`, `2)`, `§2`, the spacing after it, and the width of a padded number (`01`
  becomes `02`). A number that does not change is not rewritten.
- **Headings come from Markdig,** top level only. The line scanner also finds headings in comments
  and misses quoted ones, which still take an anchor. The detector accepts a list, so it needs no
  scanner.
- **Link text that starts with the target's old number** gets the new one and keeps the rest:
  `[2.1](#21-scope)`, and `[2. Setup](#2-setup)` as a contents list or Insert Reference writes it.
  The same where the number is one Marqora shows and the link wrote down (`[2.1](#scope)`), from the
  shown numbers before and after. Only inline and full reference links; the text of `[2.1]` is also
  its label, and is left.
- **Plain prose is not touched.** "See section 2.1" without a link cannot be told from a version.
  When numbers changed, the status line says to check for them.
- **Links are found by Markdig's spans,** decoded and compared as a browser would. The line scanner
  serves only raw `href`, and not inside comments.

### 4.7 Links from other files

| Case | What an old link from another file does | How common |
|:---|:---|:---|
| Headings with the same words: *Notes* and *Notes* are `#notes` and `#notes-1` by order | Opens the **other** *Notes* section | Rare |
| Author-written numbers: *2. Setup* becomes *3. Setup*, so `#2-setup` becomes `#3-setup` | Finds no such heading | Most moves in a numbered document |

Number Headings already has the second effect and warns about it. Only a document other files link
*into* is affected, and Marqora does not read other files to find them. Headings with neither
numbers nor twins keep their anchors wherever they move.

**Decided (D9): move and say so.** The notice appears when some heading's own anchor differs before
and after, compared heading by heading, quoted ones included: twins that trade places leave the set
of anchors as it was. It is not shown for a document that has never been saved.

**One status line:** first *numbers were not changed*, or *numbers changed; check any written in the
text*; then the links notice. Example: "Moved Setup up. Numbers changed; check any written in the
text. Links from other files may be affected."

### 4.8 Where the code goes

| Piece | Where |
|:---|:---|
| Extents, legal gaps, collapsed rows, row diff, state matching | `Domain`, beside `OutlineNavigation`, with tests |
| Top-level boundaries | `Rendering`, beside the heading reader |
| Moving text, the check, repointing | `Rendering` |
| Number detector and the new numbers | `Markdown`, which `Rendering` and `Formatting` both reference. The detector moves there from `Formatting` |
| Commands, gates, status | `MainViewModel`, a new partial file |
| Rows, menu, drag | `MainWindow.Outline.cs` |

---

## 5. Work packages

WP-1 and WP-2 were built 2026-11-24 and passed Paul's hand check 2026-11-25 (`OutlineCollapse-Checklist.md`).
Of WP-0, the chevron question is answered by that check; the drag and keep-focus questions belong
to moving and were not asked.

| WP | Work | Done when | Days |
|:--|:---|:---|--:|
| 0 | Observe: chevron press against row selection; drag start against selection; accelerators against the list's arrow keys; keeping focus in a list while the WebView applies an edit | Answers noted here | 1 |
| 1 | Section model, row diff, state matching | Tests pass | 1 |
| 2 | Collapse in the app, with menu and Narrator | Usable on its own | 3 |
| 3 | Edit plumbing: document id, result, keep focus | Two tabs at one version number cannot cross | 1–2 |
| 4 | Move engine, safety check and renumbering | Tests pass, including each rule of 4.3 and 4.6 | 4–5 |
| 5 | Move commands, menus, keyboard | Usable without a mouse | 1 |
| 6 | Drag | Every case in 4.2 | 1–2 |
| 7 | Release notes, Welcome, shortcut lists, Architecture, the rule's sentence; one short checklist for Paul | Hand check passes | ½ |

Twelve to fifteen days, of which collapse (WP-0 to WP-2) is about five. Stopping after WP-2, WP-5
or WP-6 leaves something complete. **If WP-0 shows focus cannot be kept, Alt+Up hands focus to the
editor and repeats only from the Format menu;** the rest stands.

**WP-4 documents:** none or one heading; skipped levels; starting at H3; setext; wordless headings;
front matter; preamble; CRLF; no final newline; unclosed fence, `:::` and comment; duplicate
headings with links to both; custom ids; headings in quote and list; duplicate reference
definitions; footnotes; `<details>` spanning the gap, the section and the preamble; generics in
prose; numbered from each level, with skipped and unnumbered headings, years, mixed dress, and named
parents. Property: up then down restores the text, apart from seam blanks. **WP-1 state:** undo and
redo of a move, rename, cut and paste, reload.

---

## 6. Not in this plan

Changing level by dragging; moving several sections; dragging between documents; folding in the
source pane; saving collapse between sessions; repointing links in other files; content icons
(`OutlineCues-Exploration.md`), whose rule for hidden sections already fits collapse.

---

## 7. Review log

One adversarial agent, 2026-11-24: 2 blockers, 10 major, 6 minor. *Checked* means confirmed
independently against the source or by running Markdig; the rest are accepted as reasoning or for
WP-0 to settle.

| # | Finding | Severity | Outcome |
|--:|:---|:---|:---|
| 1 | An edit could land in another tab | Blocker | Accepted; checked. 4.4. Existing exposure in Renumber List noted for the backlog |
| 2 | Focus promise contradicted the edit path | Blocker | Accepted; checked. 4.4, WP-0 and a fallback |
| 3 | Success and failure look the same | Major | Accepted; checked. 4.4 |
| 4 | An unclosed `:::` passed the check | Major | Accepted; checked in Markdig. Check rebuilt on blocks |
| 5 | HTML rule missed spans around the gap | Major | Accepted. 4.3 rule 3 |
| 6 | HTML rule refused ordinary prose | Major | Accepted; checked in Markdig. Short list |
| 7 | Undo moved collapse to the wrong section | Major | Accepted. Matching order changed |
| 8 | Link-set check wrong both ways | Major | Accepted. Ordered list, before repointing |
| 9 | Wordless headings missing from boundaries | Major | Accepted; checked. Section 2 |
| 10 | Gate raised no notifications | Major | Accepted; checked. `CanMoveSection` |
| 11 | In-place collapse left the common rebuild | Major | Accepted; checked. One row-diff path |
| 12 | Three parallel selections could disagree | Major | Accepted. 4.1 |
| 13 | Use accelerators for Alt+Up and Down | Minor | Accepted |
| 14 | Left and Right scroll the document | Minor | Accepted as today's behavior; stated |
| 15 | Narrator support is not reusable as is | Minor | Accepted; checked. In WP-2 |
| 16 | Drag details missing | Minor | Accepted. 4.2 |
| 17 | Cross-document links silently retargeted | Minor | Accepted; section 4.7. Renumbering (after the review) makes it more common |
| 18 | Repeats act on stale rows | Minor | Accepted. 4.4 |

Found while checking, and missed by the review: the block comparison it proposed would misread
footnotes and link definitions, which Markdig gathers into groups at line 0. They are excluded
from rule 1 and covered by rule 2.

The review looked for a counterexample to D4 and found none.

### Second review: sections 4.5 to 4.7

One adversarial agent, 2026-11-25: 2 blockers, 8 major, 4 minor, and a simplification. The sections
were rewritten from it. *Checked* as above.

| # | Finding | Severity | Outcome |
|--:|:---|:---|:---|
| 1 | Renumbering only marked headings makes correct documents wrong | Blocker | Accepted; checked in the detector. All or nothing |
| 2 | *Phase 1* over *1.1* is usually read as a plain count | Blocker | Accepted; checked. Not renumbered |
| 3 | Link text "number plus title" goes stale | Major | Accepted; checked. 4.6 |
| 4 | Insert Reference by number writes Marqora's shown number | Major | Accepted; checked. 4.6 |
| 5 | Changing the text of a shortcut reference breaks it | Major | Accepted. Left alone |
| 6 | The detector does not report how it counted | Major | Accepted; checked. 4.6 |
| 7 | Layering; two heading readers disagree | Major | Accepted; references checked. 4.6, 4.8 |
| 8 | Second check too weak, failure undefined | Major | Accepted. 4.5 |
| 9 | Links the scanner misses or wrongly finds | Major | Accepted; patterns checked. 4.6 |
| 10 | Repointing in two passes; anchors not unique | Major | Accepted. 4.5 |
| 11 | Overlapping edits; line endings doubled | Minor | Accepted; shell code checked. 4.5 |
| 12 | Level edges change a number's depth | Minor | Accepted. 4.6 |
| 13 | Unrecognized numbering gets silence | Minor | Accepted as excluded, and stated |
| 14 | Padding, notice and status left open | Minor | Accepted. 4.6, 4.7 |
| 15 | Cut named-parent renumbering | Simplification | Accepted |
