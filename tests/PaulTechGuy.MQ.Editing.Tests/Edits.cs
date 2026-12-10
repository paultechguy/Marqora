// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Abstractions.Editing;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// Runs a command the way the editor does and hands back the resulting document.
///
/// The apply step here is a small stand-in for the one in the web shell: edits are
/// addressed against the document as it was before any of them ran, so they are applied
/// back to front. Going through it in the tests means the edits are proven to compose,
/// not just to look right individually.
/// </summary>
internal static class Edits
{
    private static readonly IMarkdownEditor Editor = new MarkdownEditor();

    public static EditContext Caret(string document, int line, int column) =>
        Selection(document, line, column, line, column);

    public static EditContext Selection(string document, int startLine, int startColumn, int endLine, int endColumn) =>
        new(
            document.Split('\n'),
            0,
            new TextRange(new TextPosition(startLine, startColumn), new TextPosition(endLine, endColumn)));

    /// <summary>The document after running <paramref name="command"/>.</summary>
    public static string Run(EditContext context, MarkdownEditCommand command) =>
        Apply(context, Editor.Apply(command, context));

    /// <summary>The document after Insert Table with a size.</summary>
    public static string RunInsertTable(EditContext context, int columns, int rows) =>
        Apply(context, Editor.InsertTable(context, columns, rows));

    /// <summary>The document after a color command.</summary>
    public static string RunColor(EditContext context, ColorKind kind, string? name) =>
        Apply(context, Editor.ApplyColor(kind, name, context));

    /// <summary>What a color command decided, unapplied, for its refusal and where it leaves the caret.</summary>
    public static EditResult Color(EditContext context, ColorKind kind, string? name) =>
        Editor.ApplyColor(kind, name, context);

    /// <summary>The text a color command left selected.</summary>
    public static string SelectedAfterColor(EditContext context, ColorKind kind, string? name) =>
        Selected(context, Editor.ApplyColor(kind, name, context));

    /// <summary>The document and selection a color command produced, to carry on from.</summary>
    public static EditContext ThenColor(EditContext context, ColorKind kind, string? name)
    {
        EditResult result = Editor.ApplyColor(kind, name, context);

        return new EditContext(Apply(context, result).Split('\n'), 0, result.Selection ?? context.Selection);
    }

    /// <summary>What a table command decided, unapplied.</summary>
    public static EditResult Table(EditContext context, TableCommand command, int? tableLine = null) =>
        Editor.ApplyTable(command, context, tableLine);

    /// <summary>The document after a table command.</summary>
    public static string RunTable(EditContext context, TableCommand command, int? tableLine = null) =>
        Apply(context, Editor.ApplyTable(command, context, tableLine));

    /// <summary>The text a table command left selected.</summary>
    public static string SelectedAfterTable(EditContext context, TableCommand command) =>
        Selected(context, Editor.ApplyTable(command, context, null));

    /// <summary>What the format painter's copy reads at the caret or selection.</summary>
    public static ColorReading ReadColors(EditContext context) =>
        Editor.ReadColors(context);

    /// <summary>What the format painter's paste decided, unapplied, for its refusal.</summary>
    public static EditResult Paint(EditContext context, DocumentColors colors) =>
        Editor.ApplyColors(colors, context);

    /// <summary>The document after the format painter's paste.</summary>
    public static string RunPaint(EditContext context, DocumentColors colors) =>
        Apply(context, Editor.ApplyColors(colors, context));

    /// <summary>The document after inserting a snippet.</summary>
    public static string RunSnippet(EditContext context, string body) =>
        Apply(context, Editor.Insert(body, context));

    /// <summary>The document after inserting one or more images.</summary>
    public static string RunImages(EditContext context, params string[] references) =>
        Apply(context, Editor.InsertImages(references, context));

    /// <summary>Where the caret ended up after an image insert, as a column on its line.</summary>
    public static int CaretAfterImages(EditContext context, params string[] references) =>
        Editor.InsertImages(references, context).Selection?.Ordered.Start.Column ?? -1;

    /// <summary>
    /// Where the caret ended up after a snippet insert. Both coordinates matter for a snippet
    /// that captured text, because the block it lands in is as tall as what it took.
    /// </summary>
    public static TextPosition CaretAfterSnippet(EditContext context, string body) =>
        Editor.Insert(body, context).Selection?.Ordered.Start ?? new TextPosition(-1, -1);

    /// <summary>
    /// The text a snippet insert writes, without applying it.
    ///
    /// For the one context <see cref="Apply"/> cannot replay: a window that starts partway down
    /// a document addresses its edits in document coordinates the window does not hold.
    /// </summary>
    public static string TextFromSnippet(EditContext context, string body) =>
        string.Concat(Editor.Insert(body, context).Edits.Select(e => e.Text));

    /// <summary>The document after Renumber List.</summary>
    public static string Renumber(EditContext context, ListNumbering numbering) =>
        Apply(context, Editor.RenumberList(numbering, context));

    /// <summary>What the Renumber List prompt would be shown for this caret or selection.</summary>
    public static OrderedListSummary? DescribeList(EditContext context) => Editor.DescribeOrderedList(context);

    /// <summary>What the toolbar would show for this selection.</summary>
    public static MarkdownMarkState Describe(EditContext context) => Editor.Describe(context);

    /// <summary>The text the command left selected, for checking where the caret ended up.</summary>
    public static string Selected(EditContext context, MarkdownEditCommand command) =>
        Selected(context, Editor.Apply(command, context));

    /// <summary>The same, for a snippet.</summary>
    public static string SelectedAfterSnippet(EditContext context, string body) =>
        Selected(context, Editor.Insert(body, context));

    /// <summary>
    /// The document and selection a command produced, together, so a test can carry on
    /// from where it left the caret — which is what pressing a toggle twice does.
    /// </summary>
    public static EditContext Then(EditContext context, MarkdownEditCommand command)
    {
        EditResult result = Editor.Apply(command, context);
        string text = Apply(context, result);

        return new EditContext(text.Split('\n'), 0, result.Selection ?? context.Selection);
    }

    private static string Selected(EditContext context, EditResult result)
    {
        if (result.Selection is not { } selection)
        {
            return string.Empty;
        }

        string[] lines = Apply(context, result).Split('\n');
        TextRange ordered = selection.Ordered;

        if (ordered.Start.Line != ordered.End.Line)
        {
            return string.Join("\n", lines[ordered.Start.Line..(ordered.End.Line + 1)]);
        }

        string line = lines[ordered.Start.Line];

        return line[Math.Min(ordered.Start.Column, line.Length)..Math.Min(ordered.End.Column, line.Length)];
    }

    private static string Apply(EditContext context, EditResult result)
    {
        List<string> lines = [.. context.Lines];

        IEnumerable<TextEdit> ordered = result.Edits
            .OrderByDescending(e => e.Range.Ordered.Start.Line)
            .ThenByDescending(e => e.Range.Ordered.Start.Column);

        foreach (TextEdit edit in ordered)
        {
            TextRange range = edit.Range.Ordered;
            string head = lines[range.Start.Line][..range.Start.Column];
            string tail = lines[range.End.Line][range.End.Column..];

            lines.RemoveRange(range.Start.Line, range.End.Line - range.Start.Line + 1);
            lines.InsertRange(range.Start.Line, (head + edit.Text + tail).Split('\n'));
        }

        return string.Join("\n", lines);
    }
}
