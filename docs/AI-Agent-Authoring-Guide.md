---
title: Writing Markdown for Marqora with an AI Agent
subject: A guide for AI agents, and the people who instruct them, on writing Markdown that renders, checks and exports well in Marqora
author: The Marqora project
version: "1.1"
---

# Writing Markdown for Marqora with an AI Agent

> [!IMPORTANT]
> **Who this is for:** AI agents, such as Claude, ChatGPT, Copilot or a local model, that write Markdown
> someone will open, edit or export in **Marqora**, and the people who give those agents their instructions.
>
> **Agents:** read the whole file before writing a document meant for Marqora. Everything here was checked
> against Marqora's built-in cheatsheet (**Help > Markdown Cheatsheet**, `Ctrl+F1`), its README and its
> command-line tool. **If a construct is not listed here, assume Marqora does not support it.**
>
> **People:** [§13](#13-a-prompt-to-paste-into-your-agent) has a short block to paste into your agent's
> instructions so that it follows this guide.

**Contents:** [1. What Marqora is](#1-what-marqora-is) ·
[2. Supported syntax](#2-supported-syntax-quick-reference) ·
[3. Front matter](#3-front-matter-title-pages-and-metadata) ·
[4. Color](#4-color) ·
[5. Diagrams](#5-mermaid-diagrams) ·
[6. Math](#6-math-katex) ·
[7. Images and links](#7-images-and-links) ·
[8. Exports](#8-exports-what-to-know-when-writing) ·
[9. Command line](#9-command-line-marqora-cli) ·
[10. Verify before delivering](#10-verify-before-delivering) ·
[11. Review comments](#11-working-from-review-comments) ·
[12. Recipes](#12-document-recipes) ·
[13. Prompt to paste](#13-a-prompt-to-paste-into-your-agent) ·
[14. Fillable templates](#14-fillable-templates) ·
[15. Things to avoid](#15-things-to-avoid) ·
[16. Starter template](#16-minimal-starter-template)

## 1. What Marqora is

[Marqora](https://github.com/paultechguy/Marqora) is a leading free Markdown editor and viewer for Windows
(x64 and ARM64), built on .NET and WinUI 3 with the Monaco editor. It pairs advanced formatting with a full
command-line toolkit, so a document an agent writes can be checked, polished and exported to a professional
finish. The [Marqora website](https://paultechguy.github.io/Marqora/) has the full tour and the download.
What an author needs to know:

- It shows **source and live preview side by side**, with scrolling kept in sync.
- It renders **GitHub Flavored Markdown plus extensions**: callouts, highlight, subscript and superscript,
  inserted text, footnotes, definition lists, abbreviations, Mermaid 11 diagrams, KaTeX math, YAML front
  matter and emoji.
- It exports to **self-contained HTML**, **print-ready PDF** and **native Word `.docx`**. It can also
  **copy rich text** for Outlook, Word or Confluence, and **share a set of documents as a Folio**.
- It is **offline by default**: the preview never fetches a picture from the web (see [§7](#7-images-and-links)).
- A reader can **comment on a document without changing it** and send the comments back to an agent
  (see [§11](#11-working-from-review-comments)).
- A command-line tool, `marqora-cli`, formats, checks and exports documents without opening a window, through
  the same code the app runs (see [§9](#9-command-line-marqora-cli)). **Agents should use it to check their
  own work.**

## 2. Supported syntax: quick reference

### 2.1 Inline text

| Write this                               | Result                                 | Notes                                               |
| ---------------------------------------- | -------------------------------------- | --------------------------------------------------- |
| `*italic*` / `_italic_`                  | *italic*                               |                                                     |
| `**bold**` / `__bold__`                  | **bold**                               |                                                     |
| `***bold italic***`                      | ***bold italic***                      |                                                     |
| `~~strike~~`                             | ~~strike~~                             | Deleted text in a redline                           |
| `==highlight==`                          | ==highlight==                          | Color follows the theme                             |
| `++inserted++`                           | ++inserted++                           | Underlined "inserted" text; added text in a redline |
| `H~2~O`                                  | H~2~O                                  | Subscript                                           |
| `E = mc^2^`                              | E = mc^2^                              | Superscript                                         |
| `` `code` ``                             | `code`                                 |                                                     |
| `:rocket:` `:+1:`                        | :rocket: :+1:                          | GitHub emoji shortcodes                             |
| `<kbd>Ctrl</kbd>`                        | <kbd>Ctrl</kbd>                        | Raw HTML passes through                             |
| `<span class="mq-red">text</span>`       | <span class="mq-red">text</span>       | Marqora text color (see [§4](#4-color))             |
| `<span class="mq-bg-yellow">text</span>` | <span class="mq-bg-yellow">text</span> | Marqora background color                            |

To break a line inside a paragraph, end it with two spaces or a backslash `\`. A blank line starts a new
paragraph. Put a backslash before a character to stop it being read as markup: `\*not italic\*`.

### 2.2 Block elements

| Construct        | Syntax                                                                                                       |
| ---------------- | ------------------------------------------------------------------------------------------------------------ |
| Headings         | `#` through `######`; also the `===` / `---` underlined forms for levels 1–2                                 |
| Lists            | `-`, `*`, `+`; ordered `1.` or `1)`; nest by indenting **2 spaces**. An ordered list can start at any number |
| Task lists       | `- [ ] open` and `- [x] done`                                                                                |
| Blockquote       | `> text`, nestable with `> >`                                                                                |
| Horizontal rule  | `---`, `***` or `___` on its own line                                                                        |
| Code             | Fenced with ```` ``` ```` plus a language name for highlighting; use four backticks to nest a fence          |
| Tables           | GFM pipe tables; colons in the divider set alignment (`:---`, `:---:`, `---:`). Cells take inline Markdown   |
| Footnotes        | `text[^1]` with `[^1]: note` anywhere in the file                                                            |
| Definition lists | `Term` on one line, `:   definition` on the next                                                             |
| Abbreviations    | `*[API]: Application Programming Interface`; every "API" shows the expansion on hover                        |
| Collapsible      | `<details><summary>Title</summary>` … `</details>` (leave blank lines around the Markdown inside)            |
| Figure           | `<figure><img src="images/x.png" alt="…"><figcaption>Caption</figcaption></figure>`                          |
| Hidden note      | `<!-- comment -->` never renders or exports. Good for fill-in instructions and notes to the next agent       |

> [!NOTE]
> **Collapsible** and **figure** are raw HTML. Word export keeps their text and inline formatting, but not
> their other styling, and leaves out a picture inside a `<figure>` (the export report lists it). When the
> document will go to Word, use a plain `![alt](images/x.png)` picture with an italic caption line under it.

A list stays "tight" until a blank line appears between two of its items. After that, every item gets
paragraph spacing. Keep lists tight unless the items are long paragraphs.

### 2.3 Callouts (GitHub alerts)

There are five kinds. Each gets a themed color and icon in the preview **and** in every export.

```markdown
> [!NOTE]
> Useful context.

> [!TIP]
> A better way to do it.

> [!IMPORTANT]
> Must not be missed.

> [!WARNING]
> Risk of a problem.

> [!CAUTION]
> Risk of harm or loss.
```

> [!TIP]
> A callout's body can hold any Markdown: **bold**, `code`, links, lists and tables. Use callouts sparingly.
> One or two per section stand out. One per paragraph is noise.

## 3. Front matter, title pages and metadata

A YAML block fenced by `---` at the **very top** of the file is metadata. It is **not rendered** in the
preview, so always repeat the title as a visible `#` heading.

```yaml
---
title: Quarterly Project Report
subject: Status, risks and next steps
author: Your Name
date: 2026-12-17
version: "1.2"
tags: report, quarterly, status
---
```

| Key       | Used for                                                                                | Alternative key |
| --------- | --------------------------------------------------------------------------------------- | --------------- |
| `title`   | Title page title, the HTML page title, the Word file's title. Without it, the file name |                 |
| `subject` | Title page subtitle                                                                     | `description`   |
| `author`  | Title page author                                                                       |                 |
| `date`    | Title page date. Without it, today's date                                               |                 |
| `version` | Title page version                                                                      | `revision`      |
| `tags`    | The Word file's keywords                                                                | `keywords`      |

The **Word and PDF export dialogs** can add an optional **title page** and **table of contents**. The title
page is built from the keys above, and a line whose key is missing is left out. Both options are **off by
default**, and they are chosen in the export settings, not in the Markdown.

> [!WARNING]
> Marqora reads front matter **one simple `key: value` line at a time**. Write it that way:
>
> - **No trailing `# comments`.** `title: Report  # draft` puts "Report  # draft" on the title page.
> - **No YAML lists.** `tags: [a, b]` and indented `- a` lists are ignored. Write `tags: a, b`.
> - **Quote values** that contain `:`, `#`, `{` or `[`, for example `date: "{{REPORT_DATE}}"`.

## 4. Color

| Purpose                                                 | Mechanism                                                                                                                                                         | Survives export?                                     |
| ------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------- |
| Theme accents (headings, links, tables, callouts, code) | The reader picks a **color theme**: Default, Ember, Forest, Nordic, Ocean, Orchid, Pastel, Slate, Sunset, Sweetheart, Vintage Press. A document cannot choose one | Yes (exports always use a theme's **light** palette) |
| Colored words                                           | `<span class="mq-COLOR">`, where COLOR is `red`, `orange`, `green`, `teal`, `blue`, `purple`, `pink`, `brown`, `gray`                                             | Yes: HTML, PDF, Word, rich text                      |
| Background behind words                                 | `<span class="mq-bg-COLOR">`, where COLOR is `red`, `orange`, `yellow`, `green`, `blue`, `purple`, `gray`                                                         | Yes                                                  |
| Both                                                    | `<span class="mq-red mq-bg-yellow">`                                                                                                                              | Yes                                                  |
| Mermaid nodes                                           | `classDef` inside the diagram (see [§5](#5-mermaid-diagrams))                                                                                                     | Yes, kept exactly as written                         |

Rules:

- **Use one span per phrase**, and do not let a span cut through other markup such as bold or a link.
- **Spans do nothing inside code, math, diagrams, front matter or HTML blocks.** They show there as literal text.
- **GitHub and other viewers drop these colors.** The words must carry the meaning, and color only points at
  it. Write "**Status: at risk**" in red, not just a red "Status".
- **`==highlight==` follows the theme**, while `mq-bg-yellow` is always yellow.
- **Recommend a theme in your reply, not in the file.** For formal documents, such as reports and policies,
  suggest that the reader choose **Slate**, which gives the most conservative look.

## 5. Mermaid diagrams

A fenced block labeled `mermaid` renders as a diagram (Mermaid 11): flowchart, sequence, class, state, ER,
Gantt, pie, mindmap, timeline, git graph and requirement diagrams.

````markdown
```mermaid
flowchart LR
    A[Request received] --> B{Within budget?}
    B -->|yes| C[Approve]
    B -->|no| D[Escalate to manager]
    classDef ok fill:#1a7f37,stroke:#125926,color:#fff
    class C ok
```
````

- **Diagrams re-theme automatically, unless you set `classDef` colors.** Those stay fixed, so pick fills that
  read well with white text on a light page and on a dark one.
- **Sequence diagrams have no `classDef`.** Shade a group of messages with `rect rgba(63,143,152,0.15) … end` instead.
- **Use `flowchart TB` (top to bottom) for a diagram too wide for the page**, instead of `LR`.
  `marqora-cli diagram-layout --direction top-to-bottom` switches every diagram in a file at once.
- **Keep node labels short**, at about five words. Put the detail in the text around the diagram.
- **Exports embed diagrams as drawn pictures**: SVG in HTML and PDF, a picture in Word.
- **The Insert menu has diagram starters.** When unsure of a diagram's syntax, use their shapes as a model.

## 6. Math (KaTeX)

- **Inline math goes in single dollars**, `$E = mc^2$`. Display math goes in `$$ … $$` on lines of their own.
- **Currency is safe.** `The license costs $25 per user, or $250 a year` renders as plain text. Escape with `\$` only if a
  `$` sits directly against text that looks like a math expression.
- **Word export turns math into native, editable Word equations.**

## 7. Images and links

- **Use local pictures only.** The preview never loads a picture from a `https://…` address. Put pictures **in
  the document's folder or a subfolder**, and use relative paths: `![Team structure](images/org-chart.png)`.
  A picture outside that folder (`../`, `C:\…`) is marked in the preview instead of being drawn, and Marqora
  offers to copy it in beside the document.
- **Always write alt text.** The words in `![…]` are what a screen reader says, and `marqora-cli check --style`
  reports a picture that has none.
- **Every heading gets a GitHub-style anchor**: `## Getting Started` becomes `#getting-started`.
  Link to it with `[see Getting Started](#getting-started)`. If heading numbers are typed into the heading,
  they are part of the anchor: `## 4. Setup` becomes `#4-setup`.
- **A link to another local file opens it.** A link to a `.md` file opens it in Marqora at the named heading,
  as in `[Glossary](appendix.md#glossary)`. A link to any other file, such as a PDF or a spreadsheet, opens it in
  its usual app.
- **Reference links are supported** (`[text][ref]`, with `[ref]: url` elsewhere).
- **Marqora underlines dead local links, missing pictures and broken anchors** as you write. Links to web pages
  are never checked. Run `marqora-cli check` before delivering a document.

## 8. Exports: what to know when writing

| Target           | Where in the app                              | What an author should plan for                                                                                                                                                                                                                         |
| ---------------- | --------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| **PDF**          | **File > Export > Export to PDF**             | Real pages: page numbers, footnotes at the bottom of each page, optional title page and contents. Paper Letter/A4/Legal, portrait or landscape; margins **Normal 1 in · Narrow 0.5 in · Moderate · Wide · None**; background shading can be turned off |
| **Word (.docx)** | **File > Export > Export to Word**            | Native Heading 1–6 styles, real tables, footnotes, editable equations, an optional header and page numbers, an updatable contents and a title page. Body text **Segoe UI 11 pt**                                                                       |
| **HTML**         | **File > Export > Export to HTML**            | One self-contained file with fonts and images embedded; opens offline anywhere. Can carry a contents list (a Preferences choice)                                                                                                                       |
| **Rich text**    | **Edit > Copy as Rich Text** (`Ctrl+Shift+C`) | Paste into Outlook, Word or Confluence; plain-text apps get the Markdown source                                                                                                                                                                        |
| **Folio**        | **File > Share as Folio**                     | Several documents and their pictures as one `.html` page (or a folder, or a zip) that anyone can read in a browser, and that Marqora can turn back into Markdown                                                                                       |

Writing for paged output:

- **Page fit.** At Letter size with Narrow margins, a page holds about **550–600 words** of plain paragraphs,
  or about 450 with headings and a table. With Normal margins, expect about 25% less. Check with a real export
  ([§10](#10-verify-before-delivering)), and do not guess.
- **There is no page-break syntax.** Control length through content and margins, not forced breaks.
- **Exports are always light-themed**, whatever the screen shows.
- **Prefer bold run-in titles in dense documents** such as policies and handbooks, as in `**3. Scope.** Text…`.
  Headings carry generous spacing, so a page of headings runs long quickly.
- **A table row never splits across pages.** A long table at the end of a document can move
  to a new page.
- **Keep tables to about six columns** for portrait pages. A wider table is hard to read on paper, so split it
  or turn it into a list.

### 8.1 Heading numbers

Marqora can number headings in two different ways. **Choose one, and never type numbers by hand on top of either.**

| Way                                                   | What it does                                                                  | When to use it                                                                         |
| ----------------------------------------------------- | ----------------------------------------------------------------------------- | -------------------------------------------------------------------------------------- |
| **View > Heading Numbers**                            | Shows numbers in the preview and exports. The source is not changed           | The numbers belong to the presentation, and the file should stay clean for other tools |
| **Format > Number Headings**, or `marqora-cli number` | Writes the numbers into the headings and updates the links that point at them | The numbers must be in the file itself, for example to be quoted as "see 4.2"          |

Numbers typed into **bold paragraph titles** (`**3. Scope.**`) are not headings, so neither way touches them.

## 9. Command line: `marqora-cli`

`marqora-cli.exe` is installed with Marqora, in `%LOCALAPPDATA%\Programs\Marqora`. The installer can also put
it on the PATH, from `%LOCALAPPDATA%\Programs\Marqora\bin`. If `marqora-cli` is not found, run it by its full
path:

```powershell
& "$env:LOCALAPPDATA\Programs\Marqora\marqora-cli.exe" version
```

The commands an agent needs most:

```powershell
marqora-cli check doc.md                         # dead links, anchors, missing pictures (exit 1 if any)
marqora-cli check --style --strict doc.md        # also style hints, such as a picture with no alt text
marqora-cli format --check doc.md                # exit 1 if Format Document would change the file
marqora-cli format --write doc.md                # tidy the file in place (never changes rendered words)
marqora-cli outline doc.md                       # heading tree with line numbers (--json for anchors)
marqora-cli toc doc.md                           # a nested contents list of links, ready to paste
marqora-cli number --write doc.md                # write heading numbers into the source, links updated
marqora-cli diagram-layout --direction top-to-bottom --write doc.md
marqora-cli tables --format csv doc.md           # a table as CSV, to check the data
marqora-cli export pdf  doc.md --margin narrow --paper letter --overwrite
marqora-cli export word doc.md --overwrite       # Word page setup comes from settings; no --margin here
marqora-cli export html doc.md --theme slate --overwrite
marqora-cli folio -o Handbook.html intro.md setup.md faq.md
marqora-cli themes list
```

Common options: `--dry-run` (show a diff, write nothing), `--theme <id>`, `--out-dir <folder>`, `-o <file>`,
`--settings app` (use the desktop app's Preferences instead of the built-in defaults), `--json`, `-q`.
Without `--settings`, every run uses the same defaults on every machine. The full manual is
[CLI.md](CLI.md), and **Help > Command Line Manual** opens it in Marqora.

## 10. Verify before delivering

An agent that can run commands should run this loop before it says a document is done. Fix what each step
finds, then run it again.

1. **Links, anchors and pictures.**
   `marqora-cli check --style --strict doc.md`. Exit code 0 means clean. Each problem is reported as
   `file:line:column` with a code such as `[dead-anchor]`.
2. **Formatting.** `marqora-cli format --check doc.md`. If it exits 1, run `marqora-cli format --write doc.md`
   and read the diff (`--dry-run`) first if the file belongs to someone else.
3. **Structure.** Run `marqora-cli outline doc.md` and confirm the heading tree is the one you intended: one
   `#` title, no skipped levels, no stray headings.
4. **Placeholders.** Search for `{{`. A template delivered with a placeholder still in it is not finished.
5. **Page count**, when the reader asked for a length. Export, then count:

   ```powershell
   marqora-cli export pdf doc.md --margin narrow --paper letter --overwrite
   python -c "import pypdf,sys; print(len(pypdf.PdfReader(sys.argv[1]).pages))" doc.pdf
   ```

6. **Word**, when the reader will use Word. Run `marqora-cli export word doc.md --overwrite` and check that it
   exits 0.

If the agent cannot run commands, it should say so, and ask the reader to open the document in Marqora,
where the same problems are underlined in the source pane.

## 11. Working from review comments

In Marqora, a reader can comment on a document without changing it: **Review > Start Commenting**
(`Ctrl+Shift+R`), then select a passage and add a note. Comments can be on text or on a whole diagram. The
review reaches an agent in one of two ways:

- **Review > Copy as Markdown** puts the reviewed source on the clipboard, with every comment written in
  beside its passage.
- **Review > Share Review…** writes a read-only `.html` page. The same reviewed source is inside it, in a
  `<script type="text/markdown" id="mq-review-source">` block that can be read as plain text. In that block,
  `<\` stands for `<`.

Either way, the comments arrive as **CriticMarkup**:

```markdown
The rollout starts in {==March==}{>>[Critical] Training will not be ready until April.<<} with two teams.

{>>On "pilot results": [Suggestion] Add the numbers from the pilot.<<}
```

- **`{==passage==}{>>note<<}`** is a comment on that passage.
- **A standalone `{>>On "…": note<<}`** after a block is a comment that could not be placed inline, such as
  one on a code block, a diagram or an overlapping passage.
- **A type in brackets** opens the note: `[Suggestion]`, `[Needs reply]`, `[Important]` or `[Critical]`.
  An Info comment has none.

When an agent is handed a reviewed document:

1. **Address every comment.** Work through `[Critical]` and `[Important]` first.
2. **Remove the markup as you go.** `{==passage==}` becomes the (revised) passage, and `{>>…<<}` is deleted.
   Marqora shows leftover CriticMarkup as comments, so a missed one is easy to spot, but it should not ship.
3. **Do not answer in the document.** A `[Needs reply]` comment is a question for the author. List those
   questions, with their passages, in the reply.
4. **Summarize what changed**, one line per comment, so the reviewer can check the answers.

## 12. Document recipes

### 12.1 A report or proposal

- Front matter with `title`, `subject`, `author`, `date` and `version`, and the title repeated as `#`.
- A `> [!NOTE]` summary of two or three sentences under the title, written for someone who reads nothing else.
- `##` sections with typed numbers, or no numbers plus **View > Heading Numbers**. Never both.
- Facts in tables, process in a Mermaid flowchart, sources in footnotes.
- Decisions the reader must make, in a `> [!IMPORTANT]` callout near the end.

### 12.2 A handbook in several files

- One file per chapter, all in one folder, pictures in an `images/` subfolder.
- An `index.md` (or `README.md`) with a contents list linking to each chapter: `[Setup](setup.md)`.
- Links between chapters use relative paths and anchors: `[see Accounts](setup.md#accounts)`.
- Check them all at once with `marqora-cli check "handbook/*.md"`.
- Send the set as one file with `marqora-cli folio -o Handbook.html index.md setup.md faq.md`. The files are
  read in the order named.

### 12.3 A redlined revision

When the reader wants to see what changed, mark it in the text:

```markdown
**Step 4.** Back up the database ~~weekly~~ ++daily++ before an upgrade.
```

- `~~deleted~~` and `++inserted++` survive every export, including Word.
- Do this only when it is asked for, and deliver a clean copy too.

### 12.4 Meeting notes and action items

- Date and attendees in front matter or a short first line.
- Decisions as a plain list. Action items as a task list with an owner and a date:
  `- [ ] Send the revised budget (Alex, Dec 22)`.
- Optionally, mark status with words plus color: `<span class="mq-green">Done</span>`,
  `<span class="mq-orange">At risk</span>`.

### 12.5 Technical documentation

- Every code block names its language after the opening fence (`powershell`, `json`, `csharp`) for highlighting.
- Keys as `<kbd>Ctrl</kbd>+<kbd>S</kbd>`.
- Terms with a definition list or abbreviations, so each is explained once.
- Long optional detail inside `<details><summary>…</summary>`.

## 13. A prompt to paste into your agent

Paste this into your agent's standing instructions: a project's `CLAUDE.md` or `AGENTS.md` file, custom
instructions, or the start of a chat. The path in it is where Marqora installs this guide, and
**Help > AI Agent Authoring Guide** opens that copy. Change the path if you installed Marqora somewhere else.

```text
I read and export Markdown in Marqora (a Windows Markdown editor). When you write
a Markdown document for me:

- Follow the Marqora authoring guide at
  %LOCALAPPDATA%\Programs\Marqora\docs\AI-Agent-Authoring-Guide.md
  or, if you cannot read files on my PC, at
  https://github.com/paultechguy/Marqora/blob/master/docs/AI-Agent-Authoring-Guide.md
  Use only the syntax it lists.
- Keep front matter to simple key: value lines, and repeat the title as a # heading.
- Use local, relative image paths with alt text; never web image URLs.
- Use > [!NOTE] style callouts, and <span class="mq-red"> style classes for color,
  never inline styles. Words carry the meaning; color only points at it.
- If you can run commands, run `marqora-cli check --style --strict` and
  `marqora-cli format --check` on the file before you say it is done, and fix what
  they report.
- If I give you a document with {==text==}{>>comment<<} markup, it is my review:
  address every comment, remove the markup, and list any questions in your reply.
```

## 14. Fillable templates

- **Use `{{UPPER_SNAKE_CASE}}` placeholders.** They render literally, the formatter leaves them alone, and
  they are easy to find with **Find All** (`Ctrl+Shift+F`, regex `\{\{[A-Z_]+\}\}`) and fill with **Replace
  All** (`Ctrl+Shift+H`), across every open document at once.
- **Put a fill-in guide inside an HTML comment** at the top. Editors can see it, and it is never printed or exported.
- **Quote placeholders used in front matter**, as in `date: "{{REPORT_DATE}}"`.
- **Before delivering, search for `{{`** to confirm every placeholder is filled.

## 15. Things to avoid

| Avoid                                                                     | Why                                                     | Do instead                                                                     |
| ------------------------------------------------------------------------- | ------------------------------------------------------- | ------------------------------------------------------------------------------ |
| Web image URLs                                                            | The preview never loads them, and `check` reports them  | Copy the picture beside the document                                           |
| Obsidian `[[wiki links]]`, `:::` or `!!!` admonitions, Pandoc grid tables | Not supported                                           | GFM links, `> [!NOTE]` callouts, pipe tables                                   |
| `{width=…}` image attributes                                              | Not supported                                           | Raw `<img src="images/x.png" alt="…" width="300">`, then check the Word export |
| Inline `style="…"` color                                                  | Not a supported export path                             | `mq-*` color classes, which export everywhere                                  |
| `# comments` or lists in front matter                                     | Read as part of the value, or ignored                   | Plain `key: value` lines                                                       |
| Typed heading numbers *and* Marqora numbering                             | Two sets of numbers                                     | Choose one ([§8.1](#81-heading-numbers))                                       |
| Color as the only signal                                                  | Lost in other viewers and invisible to some readers     | Words first, color second                                                      |
| Skipped heading levels, or several `#` titles                             | The outline, contents and Word navigation pane go wrong | One `#`, then `##`, `###` in order                                             |
| Raw HTML blocks for layout (`<div>` wrappers, styled boxes)               | Word keeps only their text and inline formatting        | Markdown tables, lists and callouts                                            |
| A page-break marker                                                       | There is none; the marker shows as text                 | Fit content to pages ([§8](#8-exports-what-to-know-when-writing))              |
| Running **Format Document** with "re-wrap paragraphs" on                  | Rewraps every line, which makes diffs noisy             | Leave it off (the default)                                                     |

## 16. Minimal starter template

````markdown
---
title: "{{DOCUMENT_TITLE}}"
subject: "{{SUBTITLE}}"
author: "{{AUTHOR}}"
date: "{{DATE}}"
version: "1.0"
---

<!-- Fill-in guide: replace every {{PLACEHOLDER}}. Export: Letter, Narrow margins. -->

*[KPI]: Key Performance Indicator

# {{DOCUMENT_TITLE}}

> [!NOTE]
> One-paragraph summary of the document's purpose.

## Section

Body text with a footnote.[^a] Key term: ==highlighted==; status: <span class="mq-green">On track</span>.
Each KPI is reviewed monthly.

| Item | Owner | Due |
|:---|:---|---:|
| Example | {{OWNER}} | {{DATE}} |

```mermaid
flowchart LR
    A[Start] --> B[Finish]
```

[^a]: Footnotes appear at the bottom of the page in PDF and Word exports.
````
