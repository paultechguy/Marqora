// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.App.Views;

/// <summary>One shortcut, as it is shown and as it is copied.</summary>
internal sealed record Shortcut(string Action, string Keys);

/// <summary>A titled run of shortcuts.</summary>
internal sealed record ShortcutGroup(string Name, IReadOnlyList<Shortcut> Shortcuts);

/// <summary>
/// Every shortcut the app answers to, for Help, Keyboard Shortcuts.
///
/// Written out here rather than gathered from the accelerators at runtime: the real
/// bindings live in three places — the window's accelerators, Monaco's own, and the menus —
/// and several of them are the same command reached by different routes. A list that
/// reflected the wiring would describe the plumbing rather than what a person can press.
///
/// It does have to be kept in step by hand. RegisterAccelerators in MainWindow and
/// HOST_SHORTCUTS in webshell/app.js are the other two halves - the chrome's keyboard and
/// the WebView's; change either and change this.
/// </summary>
internal static class KeyboardShortcuts
{
    public static IReadOnlyList<ShortcutGroup> Groups { get; } =
    [
        new("Menus",
        [
            new("Focus the menu bar", "Alt"),

            // Listed in the order the bar shows them, so this reads left to right the way the
            // menus do. The letters are the Word ones and did not move when the bar was
            // reordered - Alt+O is Format wherever Format happens to sit.
            new("File menu", "Alt+F"),
            new("Edit menu", "Alt+E"),
            new("View menu", "Alt+V"),
            new("Insert menu", "Alt+I"),
            new("Format menu", "Alt+O"),
            new("Tools menu", "Alt+T"),
            new("Review menu", "Alt+R"),
            new("Help menu", "Alt+H"),
        ]),

        new("Files",
        [
            new("New tab", "Ctrl+N or Ctrl+T"),
            new("Open...", "Ctrl+O"),
            new("Open folder...", "Ctrl+Shift+O"),
            new("Save", "Ctrl+S"),
            new("Save all", "Ctrl+Shift+S"),
            new("Save as...", "Ctrl+Alt+S"),
            new("Close tab", "Ctrl+W or Ctrl+F4"),
            new("Close all tabs", "Ctrl+Shift+W"),
            new("Reopen closed tab", "Ctrl+Shift+T"),
            new("Move a document up or down in a Folio", "Alt+Up or Alt+Down"),
            new("Print...", "Ctrl+P"),
            new("Preferences...", "Ctrl+,"),
        ]),

        new("Tabs",
        [
            new("Select tab 1 to 8", "Ctrl+1 ... Ctrl+8"),
            new("Select last tab", "Ctrl+9"),
            new("Next tab", "Ctrl+Tab"),
            new("Previous tab", "Ctrl+Shift+Tab"),
        ]),

        new("Clipboard",
        [
            new("Cut", "Ctrl+X"),
            new("Copy", "Ctrl+C"),
            new("Paste", "Ctrl+V"),
            new("Copy as rich text", "Ctrl+Shift+C"),
            new("Copy the table at the caret as CSV, TSV or Markdown", "Ctrl+Shift+Alt+C"),
        ]),

        new("Editing",
        [
            new("Find", "Ctrl+F"),
            new("Find next", "F3"),
            new("Find previous", "Shift+F3"),
            new("Find all", "Ctrl+Shift+F"),
            new("Replace", "Ctrl+H"),
            new("Replace all", "Ctrl+Shift+H"),
            new("Go to line", "Ctrl+G"),
            new("Go to reference, and back again", "F12"),
            new("Go to the next use of a footnote, link target or abbreviation", "Shift+F12"),
            new("Undo", "Ctrl+Z"),
            new("Redo", "Ctrl+Y"),
            new("Select all", "Ctrl+A"),
            new("Format document", "Shift+Alt+F"),
            new("Correct the misspelling at the cursor", "Ctrl+."),
            new("Suggest an image or file path", "Ctrl+Space"),
        ]),

        new("Bookmarks",
        [
            new("Toggle bookmark", "Ctrl+F2"),
            new("Next bookmark", "F2"),
            new("Previous bookmark", "Shift+F2"),
            new("Next bookmark in all files", "Alt+F2"),
            new("Previous bookmark in all files", "Shift+Alt+F2"),
            new("Clear bookmarks in document", "Ctrl+Shift+F2"),
            new("Show bookmarks", "Alt+7"),
        ]),

        new("Formatting",
        [
            new("Bold", "Ctrl+B"),
            new("Italic", "Ctrl+I"),
            new("Strikethrough", "Ctrl+Shift+X"),
            new("Text color, the last one picked", "Ctrl+Shift+J"),
            new("Background color, the last one picked", "Ctrl+Shift+G"),
            new("Format painter: copy the colors at the cursor", "Ctrl+Shift+E"),
            new("Format painter: paint them onto the selection", "Ctrl+Shift+P"),
            new("Inline code", "Ctrl+`"),
            new("Link", "Ctrl+K"),
            new("Link to a heading in this document", "Ctrl+R"),
            new("Code block", "Ctrl+Shift+K"),
            new("Blockquote", "Ctrl+Shift+."),
            new("Bullet list", "Ctrl+Shift+8"),
            new("Numbered list", "Ctrl+Shift+7"),
            new("Renumber list as 0s, 1s or 1, 2, 3", "Ctrl+Shift+9"),
            new("Increase heading level", "Ctrl+Shift+]"),
            new("Decrease heading level", "Ctrl+Shift+["),
            new("Increase list indent", "Tab or Ctrl+]"),
            new("Decrease list indent", "Shift+Tab or Ctrl+["),
        ]),

        // Inside a pipe table only, and only with Table editing keys on in Preferences; outside
        // a table each key keeps the meaning it has everywhere else.
        new("Tables",
        [
            new("Next cell, adding a row after the last", "Tab"),
            new("Previous cell", "Shift+Tab"),
            new("Cell below, adding a row after the last; on an empty last row, leave the table", "Enter"),
            new("Line break inside a cell", "Shift+Enter"),
            new("Insert a row below", "Ctrl+Enter"),
            new("Move the row up or down", "Alt+Up or Alt+Down"),
            new("Move the column left or right", "Alt+Left or Alt+Right"),
        ]),

        new("View",
        [
            new("Source only", "Alt+1"),
            new("Split", "Alt+2"),
            new("Preview only", "Alt+3"),

            new("Split the source, or close the split", "Ctrl+\\"),
            new("Even the source halves", "Ctrl+Shift+\\"),
            new("Move to the next pane, or the previous", "F6 / Shift+F6"),

            new("Dock the outline, or move it to the window edge", "Alt+4"),
            new("Go to the outline, and back", "Alt+Shift+4"),
            new("Collapse or expand a section in the outline", "Left / Right"),
            new("Leave the outline", "Escape"),

            new("Dock the folder panel, or move it to the window edge", "Alt+6"),
            new("Go to the folder panel, and back", "Alt+Shift+6"),

            new("Heading numbers off and on, for this document only", "Alt+5"),
            new("Number this document from heading 1, 2 or 3", "Alt+Shift+1 / 2 / 3"),

            new("Spell check", "F7"),

            new("Word wrap", "Alt+Z"),
            new("Zoom the active pane", "Ctrl+= / Ctrl+- / Ctrl+0"),
            new("Zoom both panes", "Ctrl+Shift+= / Ctrl+Shift+- / Ctrl+Shift+0"),
        ]),

        new("Review",
        [
            new("Start or end commenting", "Ctrl+Shift+R"),
            new("Comment on the text selected in the preview", "Ctrl+Shift+M"),
            new("Save the comment being written", "Ctrl+Enter"),
            new("Cancel the comment being written", "Esc"),
            new("Comment text: bold, italic, underline", "Ctrl+B / Ctrl+I / Ctrl+U"),
            new("Comment text: highlight", "Ctrl+Shift+H"),
            new("Comment text: inline code", "Ctrl+`"),
            new("Comment type: Info, Suggestion, Needs reply, Important, Critical", "Ctrl+1 to Ctrl+5"),
            new("Edit a comment", "Double-click it in the preview"),
        ]),

        new("Help",
        [
            new("Markdown cheatsheet", "Ctrl+F1"),
        ]),
    ];

    /// <summary>
    /// The groups that answer to a quick-filter term, in the order they are declared, with
    /// any group nothing survives in left out entirely. A term found in a group's name keeps the
    /// whole group.
    ///
    /// A group is rebuilt around its surviving rows rather than emptied, so a filtered list
    /// keeps the shape of the unfiltered one: the headings still standing say what the rows
    /// under them are for.
    /// </summary>
    public static IReadOnlyList<ShortcutGroup> Filter(string? term)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return Groups;
        }

        string needle = term.Trim();
        List<ShortcutGroup> kept = [];

        foreach (ShortcutGroup group in Groups)
        {
            // A term naming the group keeps all of it: "table" finds the table keys, though
            // none of them says "table", because Tab and Enter mean that only inside one.
            if (group.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                kept.Add(group);
                continue;
            }

            IReadOnlyList<Shortcut> matches = [.. group.Shortcuts.Where(s => Matches(s, needle))];

            if (matches.Count > 0)
            {
                kept.Add(group with { Shortcuts = matches });
            }
        }

        return kept;
    }

    /// <summary>
    /// Whether a shortcut answers to a filter term.
    ///
    /// The keys count as well as the action, so "tab" finds the tab commands and "ctrl+shift"
    /// finds everything bound behind that modifier - which is the question a person usually
    /// arrives with: what else is on this chord.
    ///
    /// Ordinal rather than culture-aware, for the reason OutlineNavigation.Matches gives: a
    /// filter box is judged on being predictable while the letters are still arriving, and
    /// culture-aware comparison brings ignorable characters with it, under which an
    /// apparently non-empty term matches every row.
    /// </summary>
    private static bool Matches(Shortcut shortcut, string term) =>
        shortcut.Action.Contains(term, StringComparison.OrdinalIgnoreCase)
        || shortcut.Keys.Contains(term, StringComparison.OrdinalIgnoreCase);
}
