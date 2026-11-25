# Outline sections: collapse and move

A lightweight plan for two outline features: collapsing a section, and moving one from the
keyboard, a menu or by dragging. Written 2026-11-24 against `dev` at `a20f53d`, and revised the
same day after a one-agent adversarial review, logged in section 7.

Collapse is moderate and safe, and ships first. Move is larger than it looks: it rewrites the
document, and most of its cost is making sure it cannot do so wrongly (section 4.3). Drag is last,
because the menu and keyboard commands are complete without it.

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

Move, then the safety check on the plain move, then renumber, then repoint links. The check runs
before renumbering because renumbering changes heading text on purpose. Afterwards a second parse
confirms the same headings in the same order, differing only in their numbers, and that every link
inside the document still addresses the same heading. All of it is one batch and one Ctrl+Z.

### 4.6 Renumbering

*Number Headings* cannot be reused whole: it numbers headings the author left unnumbered, and
applies one punctuation style throughout. The detector behind it can be.

- **Before the move,** the detector says which leading numbers are the author's numbering. Nothing
  is renumbered in a document it does not call numbered.
- **Those marks travel with their headings.** Detecting again after the move would misread numbers
  that the move has just put out of order.
- **After the move,** only marked headings get a new number, from the same counting the detector
  found: its start level, and whether unnumbered headings count. The detector must report that
  second fact, which it keeps to itself today.
- **Each number keeps its own dress:** `2.`, `2)`, `§2` and the spacing after it. A number that does
  not change is not rewritten.
- **Years, versions and quantities stay,** as do headings the author left unnumbered.
- **Documents numbered within a named parent** (*1.1* under *Phase 1*): siblings are renumbered
  within their parent. Moved under another parent, a section takes the front its new siblings
  use; with none to copy, its number is left and the status line says so. The words *Phase 1* are
  never changed.
- **Links whose text is exactly the old number,** as Insert Reference by number writes, get the new
  number: `[2.1](#21-scope)` becomes `[3.1](#31-scope)`.
- **Plain prose is not touched.** "See section 2.1" without a link cannot be told from a version, or
  a section of another document. When numbers changed, the status line says to check for them.
- **Marqora's own heading numbers** are not in the text and follow by themselves.

### 4.7 Links from other files

| Case | What an old link from another file does | How common |
|:---|:---|:---|
| Headings with the same words: *Notes* and *Notes* are `#notes` and `#notes-1` by order | Opens the **other** *Notes* section | Rare |
| Author-written numbers: *2. Setup* becomes *3. Setup*, so `#2-setup` becomes `#3-setup` | Finds no such heading | Most moves in a numbered document |

Number Headings already has the second effect and warns about it. Only a document other files link
*into* is affected, and Marqora does not read other files to find them. Headings with neither
numbers nor twins keep their anchors wherever they move.

**Decided (D9): move and say so.** The notice appears only when the two parses in 4.3 rule 4 and 4.5
show that an anchor changed, so an ordinary move says nothing about links. It shares one status line
with the reminder in 4.6 when both apply.

### 4.8 Where the code goes

| Piece | Where |
|:---|:---|
| Extents, legal gaps, collapsed rows, row diff, state matching | `Domain`, beside `OutlineNavigation`, with tests |
| Top-level boundaries | `Rendering`, beside the heading reader |
| Moving text, the check, renumbering, repointing | `Rendering` for the parse and check; link rewriting shared with `Formatting`'s |
| Commands, gates, status | `MainViewModel`, a new partial file |
| Rows, menu, drag | `MainWindow.Outline.cs` |

---

## 5. Work packages

WP-1 and WP-2 were built 2026-11-24 and passed Paul's hand check 2026-11-25 (`OutlineCollapse-Checklist.md`).
Of WP-0, the chevron question is answered by that check; the drag and keep-focus questions belong
to moving and are still to be asked.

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

The review looked for a counterexample to D4 and found none. Sections 4.5 to 4.7 were added after it
and have not been reviewed.
