// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// Whole blocks dropped in at the caret: fences, tables and rules, each with the blank
/// lines markdown needs around them.
/// </summary>
internal static class BlockInsert
{
    private const string _fence = "```";

    public static EditResult CodeBlock(EditContext context)
    {
        TextRange selection = Selections.Normalize(context);

        // With something selected the fence goes around it, which is the usual reason for
        // reaching for this on an existing document.
        if (!selection.IsEmpty)
        {
            string? last = context.LineAt(selection.End.Line);
            string? above = selection.Start.Line > 0 ? context.LineAt(selection.Start.Line - 1) : null;
            string? below = context.LineAt(selection.End.Line + 1);

            string opening = (NeedsAir(above) ? "\n" : string.Empty) + _fence + "\n";
            string closing = "\n" + _fence + (NeedsAir(below) ? "\n" : string.Empty);

            return new EditResult(
                [
                    new TextEdit(TextRange.At(new TextPosition(selection.Start.Line, 0)), opening),
                    new TextEdit(
                        TextRange.At(new TextPosition(selection.End.Line, last?.Length ?? selection.End.Column)),
                        closing),
                ],
                null);
        }

        // Otherwise an empty fence, with the caret on the line between the two rails.
        return Insert(
            context,
            selection.Start.Line,
            [_fence, string.Empty, _fence],
            body => TextRange.At(new TextPosition(body + 1, 0)));
    }

    /// <summary>The largest table Insert Table makes, so a slip of the keyboard cannot make a huge one.</summary>
    public const int MaxTableColumns = 20;

    /// <inheritdoc cref="MaxTableColumns"/>
    public const int MaxTableRows = 100;

    /// <summary>The table put in when no size is asked for: three columns, one row.</summary>
    public static EditResult Table(EditContext context) => Table(context, 3, 1);

    /// <summary>
    /// A table <paramref name="columns"/> wide with <paramref name="rows"/> empty rows under the
    /// header, lined up as it goes in, so the table keys can carry on from it straight away.
    /// </summary>
    public static EditResult Table(EditContext context, int columns, int rows)
    {
        TextRange selection = Selections.Normalize(context);
        int width = Math.Clamp(columns, 1, MaxTableColumns);
        int height = Math.Clamp(rows, 1, MaxTableRows);

        List<IReadOnlyList<string>> cells =
        [
            [.. Enumerable.Range(1, width).Select(c => $"Column {c}")],
            .. Enumerable.Range(0, height).Select(_ => (IReadOnlyList<string>)[.. Enumerable.Repeat(string.Empty, width)]),
        ];

        IReadOnlyList<string> block = MarkdownTable.Write(string.Empty, cells, []);

        // Leave the first heading selected so it can be typed straight over.
        return Insert(
            context,
            selection.Start.Line,
            block,
            body => new TextRange(new TextPosition(body, 2), new TextPosition(body, 10)));
    }

    public static EditResult HorizontalRule(EditContext context) =>
        Insert(context, Selections.Normalize(context).Start.Line, ["---"], _ => null);

    /// <summary>
    /// Puts <paramref name="block"/> in as whole lines ahead of <paramref name="at"/>,
    /// padding with blank lines wherever it would otherwise weld itself to a neighbour.
    /// The callback receives the document line the block itself starts on, once any
    /// padding above has been accounted for.
    /// </summary>
    internal static EditResult Insert(
        EditContext context,
        int at,
        IReadOnlyList<string> block,
        Func<int, TextRange?> selection)
    {
        List<string> lines = [];

        if (at > 0 && NeedsAir(context.LineAt(at - 1)))
        {
            lines.Add(string.Empty);
        }

        int offset = lines.Count;
        lines.AddRange(block);

        if (NeedsAir(context.LineAt(at)))
        {
            lines.Add(string.Empty);
        }

        return new EditResult(
            [new TextEdit(TextRange.At(new TextPosition(at, 0)), string.Join("\n", lines) + "\n")],
            selection(at + offset));
    }

    /// <summary>
    /// True when a neighbouring line holds text, and so needs a blank line between it and
    /// the block. A line off the end of the window is the end of the document, which needs
    /// nothing.
    ///
    /// Shared with <see cref="SnippetInsert"/>, which replaces a span rather than inserting at
    /// one and so cannot call <see cref="Insert"/>, but wants this decided the same way.
    /// </summary>
    internal static bool NeedsAir(string? line) => line is not null && line.Trim().Length > 0;
}
