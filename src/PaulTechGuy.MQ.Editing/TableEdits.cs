// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// The table commands: lining a table up, and changing its rows, columns, alignment and order.
///
/// Every command reads the table through <see cref="MarkdownTable"/>, works on its cells as a
/// grid, and writes the whole table back lined up. What leaves here, though, is not the whole
/// table. The new lines are matched to the old ones, and a row whose cells did not change gets
/// edits only to the spaces around its cells. That matters most for <see cref="TableCommand.Align"/>,
/// which runs while someone is typing: the edits never touch a cell's text, so the editor carries
/// the caret, a selected cell, a bookmark or a spelling mark through them where they were, and
/// Align returns no selection of its own to put anywhere. A row whose shape changed - a column
/// added, outer pipes written, a divider redrawn - is replaced from its first changed character to
/// its last; a row added or removed is a line put in or taken out.
/// </summary>
internal static class TableEdits
{
    internal const string NotInTable = "The caret is not in a table.";
    internal const string HeaderStays = "The header row stays at the top of the table.";
    internal const string HeaderNeeded = "A table keeps its header row.";
    internal const string OneColumnNeeded = "A table keeps at least one column.";
    internal const string AlreadyFirstRow = "The row is already the first under the header.";
    internal const string AlreadyLastRow = "The row is already the last in the table.";
    internal const string AlreadyFirstColumn = "The column is already the first.";
    internal const string AlreadyLastColumn = "The column is already the last.";
    internal const string NothingToSort = "The table has fewer than two rows to sort.";

    /// <param name="tableLine">
    /// The line whose table to act on, when it is not the caret's: Align is asked for after the
    /// caret has left a cell, and may already be below the table.
    /// </param>
    public static EditResult Apply(TableCommand command, EditContext context, int? tableLine)
    {
        TextPosition caret = context.Selection.Start;
        int index = (tableLine ?? caret.Line) - context.FirstLine;

        if (index < 0 || index >= context.Lines.Count || MarkdownTable.At(context.Lines, index) is not { } table)
        {
            return EditResult.Refused(NotInTable);
        }

        int rowIndex = index - table.HeaderLine;
        int column = tableLine is null || caret.Line == tableLine
            ? ColumnAt(table.Rows[rowIndex], caret.Column)
            : 0;

        // The grid holds the header and the body rows, without the divider.
        int textRow = rowIndex <= 1 ? 0 : rowIndex - 1;
        int columns = table.ColumnCount;
        List<List<string>> grid = [.. table.Texts.Select(r => Padded(r, columns))];
        List<TableAlignment> alignments = [.. table.Alignments, .. Enumerable.Repeat(TableAlignment.None, Math.Max(0, columns - table.Alignments.Count))];
        List<int> origins = [.. Enumerable.Range(0, grid.Count)];
        (int Row, int Column)? target = command == TableCommand.Align ? null : (textRow, column);

        switch (command)
        {
            case TableCommand.Align:
                break;

            case TableCommand.InsertRowAbove:
                if (textRow == 0)
                {
                    return EditResult.Refused(HeaderStays);
                }

                grid.Insert(textRow, Padded([], columns));
                origins.Insert(textRow, -1);
                break;

            case TableCommand.InsertRowBelow:
                grid.Insert(textRow + 1, Padded([], columns));
                origins.Insert(textRow + 1, -1);
                target = (textRow + 1, column);
                break;

            case TableCommand.DeleteRow:
                if (textRow == 0)
                {
                    return EditResult.Refused(HeaderNeeded);
                }

                grid.RemoveAt(textRow);
                origins.RemoveAt(textRow);
                target = (Math.Min(textRow, grid.Count - 1), column);
                break;

            case TableCommand.MoveRowUp:
                if (textRow == 0)
                {
                    return EditResult.Refused(HeaderStays);
                }

                if (textRow == 1)
                {
                    return EditResult.Refused(AlreadyFirstRow);
                }

                Swap(grid, textRow, textRow - 1);
                Swap(origins, textRow, textRow - 1);
                target = (textRow - 1, column);
                break;

            case TableCommand.MoveRowDown:
                if (textRow == 0)
                {
                    return EditResult.Refused(HeaderStays);
                }

                if (textRow == grid.Count - 1)
                {
                    return EditResult.Refused(AlreadyLastRow);
                }

                Swap(grid, textRow, textRow + 1);
                Swap(origins, textRow, textRow + 1);
                target = (textRow + 1, column);
                break;

            case TableCommand.InsertColumnLeft:
            case TableCommand.InsertColumnRight:
                int at = command == TableCommand.InsertColumnLeft ? column : column + 1;

                foreach (List<string> row in grid)
                {
                    row.Insert(at, string.Empty);
                }

                alignments.Insert(at, TableAlignment.None);
                target = (textRow, at);
                break;

            case TableCommand.DeleteColumn:
                if (columns == 1)
                {
                    return EditResult.Refused(OneColumnNeeded);
                }

                foreach (List<string> row in grid)
                {
                    row.RemoveAt(column);
                }

                alignments.RemoveAt(column);
                target = (textRow, Math.Min(column, columns - 2));
                break;

            case TableCommand.MoveColumnLeft:
            case TableCommand.MoveColumnRight:
                int other = command == TableCommand.MoveColumnLeft ? column - 1 : column + 1;

                if (other < 0)
                {
                    return EditResult.Refused(AlreadyFirstColumn);
                }

                if (other >= columns)
                {
                    return EditResult.Refused(AlreadyLastColumn);
                }

                foreach (List<string> row in grid)
                {
                    Swap(row, column, other);
                }

                Swap(alignments, column, other);
                target = (textRow, other);
                break;

            case TableCommand.AlignColumnNone:
            case TableCommand.AlignColumnLeft:
            case TableCommand.AlignColumnCenter:
            case TableCommand.AlignColumnRight:
                alignments[column] = command switch
                {
                    TableCommand.AlignColumnLeft => TableAlignment.Left,
                    TableCommand.AlignColumnCenter => TableAlignment.Center,
                    TableCommand.AlignColumnRight => TableAlignment.Right,
                    _ => TableAlignment.None,
                };
                break;

            case TableCommand.SortAscending:
            case TableCommand.SortDescending:
                if (grid.Count < 3)
                {
                    return EditResult.Refused(NothingToSort);
                }

                List<int> order = Sorted(grid, column, command == TableCommand.SortDescending);
                grid = [grid[0], .. order.Select(r => grid[r])];
                origins = [0, .. order];
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, null);
        }

        IReadOnlyList<string> written = MarkdownTable.Write(table.Rows[0].Prefix, grid, alignments);
        int firstLine = context.FirstLine + table.HeaderLine;
        List<TextEdit> edits = Rewrite(context, table, written, origins, firstLine);

        if (edits.Count == 0 && target is null)
        {
            return EditResult.None;
        }

        return new EditResult(edits, target is { } t ? SelectionAt(written, t.Row, t.Column, firstLine) : null);
    }

    /// <summary>The column the caret is in: the cell whose stretch holds it, the first before them, the last after.</summary>
    internal static int ColumnAt(TableRow row, int caretColumn)
    {
        for (int c = 0; c < row.Cells.Count; c++)
        {
            if (caretColumn <= row.Cells[c].End)
            {
                return c;
            }
        }

        return Math.Max(0, row.Cells.Count - 1);
    }

    private static List<string> Padded(IReadOnlyList<string> row, int columns) =>
        [.. row, .. Enumerable.Repeat(string.Empty, Math.Max(0, columns - row.Count))];

    private static void Swap<T>(List<T> list, int a, int b) => (list[a], list[b]) = (list[b], list[a]);

    /// <summary>
    /// The body rows' order, sorted by one column and stable. Numbers sort as numbers when every
    /// filled cell in the column is one; otherwise text, in the reader's own language and
    /// ignoring case. Empty cells go last whichever way the sort runs.
    /// </summary>
    private static List<int> Sorted(List<List<string>> grid, int column, bool descending)
    {
        List<int> body = [.. Enumerable.Range(1, grid.Count - 1)];
        bool numeric = body.All(r => grid[r][column].Length == 0 || TryNumber(grid[r][column], out _));

        IOrderedEnumerable<int> filledFirst = body.OrderBy(r => grid[r][column].Length == 0 ? 1 : 0);

        if (numeric)
        {
            Func<int, double> key = r => TryNumber(grid[r][column], out double n) ? n : 0;

            return [.. descending ? filledFirst.ThenByDescending(key) : filledFirst.ThenBy(key)];
        }

        StringComparer comparer = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);

        return [.. descending
            ? filledFirst.ThenByDescending(r => grid[r][column], comparer)
            : filledFirst.ThenBy(r => grid[r][column], comparer)];
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// The edits that turn the table's old lines into the written ones. Each written line knows
    /// which old line it came from, or that it is new; matching those up says which lines are
    /// edited in place, which are taken out, and which are put in.
    /// </summary>
    private static List<TextEdit> Rewrite(EditContext context, MarkdownTable table, IReadOnlyList<string> written, List<int> origins, int firstLine)
    {
        List<string> old = [.. table.Rows.Select(r => context.Lines[r.Line])];

        // A grid row r is written at line r, or r + 1 past the divider; the same for old lines.
        static int LineOf(int gridRow) => gridRow == 0 ? 0 : gridRow + 1;

        List<string> oldKeys = [.. Enumerable.Range(0, old.Count).Select(i => "o" + i)];
        List<string> newKeys = ["o0", "o1"];

        for (int r = 1; r < origins.Count; r++)
        {
            newKeys.Add(origins[r] < 0 ? "n" + r : "o" + LineOf(origins[r]));
        }

        IReadOnlyList<LineEdit> script = LineDiff.Of(oldKeys, newKeys);
        var edits = new List<TextEdit>();
        int i = 0;

        while (i < script.Count)
        {
            if (script[i].Kind == LineChange.Same)
            {
                edits.AddRange(LineEdits(firstLine + script[i].Old, old[script[i].Old], written[script[i].New]));
                i++;
                continue;
            }

            int insertBefore = script[i].Old;
            var removed = new List<int>();
            var added = new List<string>();

            while (i < script.Count && script[i].Kind != LineChange.Same)
            {
                if (script[i].Kind == LineChange.Removed)
                {
                    removed.Add(script[i].Old);
                }
                else
                {
                    added.Add(written[script[i].New]);
                }

                i++;
            }

            if (removed.Count > 0 && added.Count > 0)
            {
                edits.Add(new TextEdit(
                    new TextRange(new TextPosition(firstLine + removed[0], 0), new TextPosition(firstLine + removed[^1], old[removed[^1]].Length)),
                    string.Join("\n", added)));
            }
            else if (removed.Count > 0)
            {
                // The header is never removed, so there is always a line above to join onto.
                int above = removed[0] - 1;

                edits.Add(new TextEdit(
                    new TextRange(new TextPosition(firstLine + above, old[above].Length), new TextPosition(firstLine + removed[^1], old[removed[^1]].Length)),
                    string.Empty));
            }
            else
            {
                int above = insertBefore - 1;
                var end = new TextPosition(firstLine + above, old[above].Length);

                edits.Add(new TextEdit(new TextRange(end, end), "\n" + string.Join("\n", added)));
            }
        }

        return edits;
    }

    /// <summary>
    /// The edits that turn one row into its written form. When the two have the same cells and
    /// differ only in the spaces around them, each gap is grown or shrunk at its pipe end, away
    /// from the cell's text. Otherwise the row is replaced from its first difference to its last.
    /// </summary>
    internal static IEnumerable<TextEdit> LineEdits(int line, string old, string written)
    {
        if (old == written)
        {
            yield break;
        }

        if (MarkdownTable.ReadRow(old) is { } a
            && MarkdownTable.ReadRow(written) is { } b
            && SameShape(a, b))
        {
            for (int c = 0; c < a.Cells.Count; c++)
            {
                TableCell before = a.Cells[c];
                TableCell after = b.Cells[c];

                if (before.Text.Length > 0)
                {
                    foreach (TextEdit edit in Gap(line, before.Start, before.TextStart - before.Start, after.TextStart - after.Start, atStart: true))
                    {
                        yield return edit;
                    }
                }

                int oldTrailing = before.Text.Length > 0 ? before.End - before.TextEnd : before.End - before.Start;
                int newTrailing = after.Text.Length > 0 ? after.End - after.TextEnd : after.End - after.Start;

                foreach (TextEdit edit in Gap(line, before.End, oldTrailing, newTrailing, atStart: false))
                {
                    yield return edit;
                }
            }

            // Anything after the last pipe is trailing space, which the written row does not have.
            int tail = a.Pipes[^1] + 1;

            if (tail < old.Length)
            {
                yield return new TextEdit(new TextRange(new TextPosition(line, tail), new TextPosition(line, old.Length)), string.Empty);
            }

            yield break;
        }

        int prefix = 0;

        while (prefix < old.Length && prefix < written.Length && old[prefix] == written[prefix])
        {
            prefix++;
        }

        int suffix = 0;

        while (suffix < old.Length - prefix && suffix < written.Length - prefix
            && old[old.Length - 1 - suffix] == written[written.Length - 1 - suffix])
        {
            suffix++;
        }

        yield return new TextEdit(
            new TextRange(new TextPosition(line, prefix), new TextPosition(line, old.Length - suffix)),
            written[prefix..(written.Length - suffix)]);
    }

    private static bool SameShape(TableRow a, TableRow b) =>
        a.Prefix == b.Prefix
        && a.HasLeadingPipe && b.HasLeadingPipe
        && a.HasTrailingPipe && b.HasTrailingPipe
        && a.Cells.Count == b.Cells.Count
        && a.Cells.Zip(b.Cells).All(p => p.First.Text == p.Second.Text);

    /// <summary>
    /// Grows or shrinks a run of spaces from <paramref name="width"/> to <paramref name="wanted"/>,
    /// at the end of the run next to the pipe: the start of a leading gap, the end of a trailing one.
    /// </summary>
    private static IEnumerable<TextEdit> Gap(int line, int edge, int width, int wanted, bool atStart)
    {
        if (wanted > width)
        {
            var at = new TextPosition(line, edge);

            yield return new TextEdit(new TextRange(at, at), new string(' ', wanted - width));
        }
        else if (wanted < width)
        {
            int cut = width - wanted;
            int from = atStart ? edge : edge - cut;

            yield return new TextEdit(new TextRange(new TextPosition(line, from), new TextPosition(line, from + cut)), string.Empty);
        }
    }

    /// <summary>Where the caret goes after a command: the target cell's text selected, or just inside an empty cell.</summary>
    private static TextRange SelectionAt(IReadOnlyList<string> written, int gridRow, int column, int firstLine)
    {
        int lineIndex = gridRow == 0 ? 0 : gridRow + 1;
        TableRow row = MarkdownTable.ReadRow(written[lineIndex])!;
        TableCell cell = row.Cells[Math.Min(column, row.Cells.Count - 1)];
        int line = firstLine + lineIndex;

        if (cell.Text.Length == 0)
        {
            return TextRange.At(new TextPosition(line, Math.Min(cell.Start + 1, cell.End)));
        }

        return new TextRange(new TextPosition(line, cell.TextStart), new TextPosition(line, cell.TextEnd));
    }
}
