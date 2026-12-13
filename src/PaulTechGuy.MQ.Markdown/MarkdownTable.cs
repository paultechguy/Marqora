// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Markdown;

/// <summary>How a column's cells sit, as the divider row's colons say.</summary>
public enum TableAlignment
{
    None,
    Left,
    Center,
    Right,
}

/// <summary>
/// One cell of a row. <see cref="Start"/> to <see cref="End"/> is the whole stretch between its
/// pipes, spaces included; <see cref="TextStart"/> to <see cref="TextEnd"/> is its trimmed text.
/// Offsets are into the full line, prefix and all, end exclusive.
/// </summary>
public readonly record struct TableCell(int Start, int End, int TextStart, int TextEnd, string Text);

/// <summary>
/// One line of a pipe table. <see cref="Prefix"/> is what comes before the row's content: the
/// indent and any quote markers. <see cref="Depth"/> is how many quotes the line is inside.
/// </summary>
public sealed record TableRow(
    int Line,
    string Prefix,
    int Depth,
    IReadOnlyList<TableCell> Cells,
    IReadOnlyList<int> Pipes,
    bool HasLeadingPipe,
    bool HasTrailingPipe)
{
    /// <summary>Whether every cell is dashes with an optional colon at either end.</summary>
    public bool IsDivider => Cells.Count > 0 && Cells.All(c => MarkdownTable.IsDividerCell(c.Text));
}

/// <summary>
/// A pipe table, read the way Marqora's renderer reads one.
///
/// The renderer is Markdig, not the GFM specification, and the two disagree in places that
/// matter to an editor. A pipe inside a code span stays in the cell. A row with more cells than
/// the header adds a column. A header and divider with different counts are still a table. And
/// a line of text straight after the last row - no blank line, nothing that starts a new block -
/// turns the whole thing back into a paragraph. Each rule here was settled by rendering the case,
/// and the tests hold them against Markdig itself, so an editor built on this never "fixes" a
/// table into something that displays differently.
///
/// The model is conservative where it has to guess: a block it cannot be sure is a table is not
/// one. Missing a table costs an unaligned table; inventing one would rewrite someone's prose.
/// Fenced code (quoted fences too), front matter, math and HTML blocks and indented code are
/// never read.
/// </summary>
public sealed partial class MarkdownTable
{
    private MarkdownTable(IReadOnlyList<TableRow> rows, IReadOnlyList<TableAlignment> alignments)
    {
        Rows = rows;
        Alignments = alignments;
    }

    /// <summary>Every line of the table, in order: the header, the divider, then the body rows.</summary>
    public IReadOnlyList<TableRow> Rows { get; }

    /// <summary>One per divider cell.</summary>
    public IReadOnlyList<TableAlignment> Alignments { get; }

    public int HeaderLine => Rows[0].Line;

    public int DividerLine => Rows[1].Line;

    public int LastLine => Rows[^1].Line;

    /// <summary>How many quotes the table sits inside.</summary>
    public int Depth => Rows[0].Depth;

    /// <summary>The columns the table renders with: the divider's, or the widest row's if that is wider.</summary>
    public int ColumnCount => Math.Max(Alignments.Count, Rows.Where((_, i) => i != 1).Max(r => r.Cells.Count));

    /// <summary>The cells' text, header first, without the divider.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Texts =>
        [.. Rows.Where((_, i) => i != 1).Select(r => (IReadOnlyList<string>)[.. r.Cells.Select(c => c.Text)])];

    /// <summary>The table that holds a line, or null when the line is not part of one.</summary>
    /// <param name="keepOut">Lines the caller will not have read as table rows, on top of the ones the model always keeps out of.</param>
    public static MarkdownTable? At(IReadOnlyList<string> lines, int line, IReadOnlyList<bool>? keepOut = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (line < 0 || line >= lines.Count)
        {
            return null;
        }

        return FindAll(lines, keepOut).FirstOrDefault(t => t.HeaderLine <= line && line <= t.LastLine);
    }

    /// <summary>Every table in a document, top to bottom.</summary>
    public static IReadOnlyList<MarkdownTable> FindAll(IReadOnlyList<string> lines, IReadOnlyList<bool>? keepOut = null)
    {
        ArgumentNullException.ThrowIfNull(lines);

        bool[] mask = KeepOut(lines, keepOut);
        var tables = new List<MarkdownTable>();
        int i = 0;

        while (i + 1 < lines.Count)
        {
            if (TryRead(lines, mask, i, out MarkdownTable? table, out int end))
            {
                if (table is not null)
                {
                    tables.Add(table);
                }

                i = end + 1;
            }
            else
            {
                i++;
            }
        }

        return tables;
    }

    /// <summary>
    /// Reads one line as a table row: its prefix, its pipes and its cells. Null when the line has
    /// no pipe that splits it - a pipe inside a code span or after a backslash does not.
    /// </summary>
    public static TableRow? ReadRow(string text, int line = 0)
    {
        ArgumentNullException.ThrowIfNull(text);

        (string prefix, int depth) = PrefixOf(text);
        List<int> pipes = PipesIn(text, prefix.Length);

        if (pipes.Count == 0)
        {
            return null;
        }

        int contentStart = prefix.Length;
        int contentEnd = text.Length;

        while (contentEnd > contentStart && char.IsWhiteSpace(text[contentEnd - 1]))
        {
            contentEnd--;
        }

        bool leading = pipes[0] == contentStart;
        bool trailing = pipes[^1] == contentEnd - 1 && !(leading && pipes.Count == 1);

        // The boundaries of each cell: the leading pipe (or the start of the content), every inner
        // pipe, and the trailing pipe (or the end of the content).
        var bounds = new List<int> { leading ? pipes[0] : contentStart - 1 };
        bounds.AddRange(pipes.Skip(leading ? 1 : 0).Take(pipes.Count - (leading ? 1 : 0) - (trailing ? 1 : 0)));
        bounds.Add(trailing ? pipes[^1] : contentEnd);

        var cells = new List<TableCell>(bounds.Count - 1);

        for (int b = 0; b + 1 < bounds.Count; b++)
        {
            int start = bounds[b] + 1;
            int end = bounds[b + 1];
            int textStart = start;
            int textEnd = end;

            while (textStart < textEnd && char.IsWhiteSpace(text[textStart]))
            {
                textStart++;
            }

            while (textEnd > textStart && char.IsWhiteSpace(text[textEnd - 1]))
            {
                textEnd--;
            }

            cells.Add(new TableCell(start, end, textStart, textEnd, text[textStart..textEnd]));
        }

        return new TableRow(line, prefix, depth, cells, pipes, leading, trailing);
    }

    /// <summary>The table's lines, padded so the pipes line up, with outer pipes on every row.</summary>
    public IReadOnlyList<string> Aligned() => Write(Rows[0].Prefix, Texts, Alignments);

    /// <summary>
    /// Writes a table: every cell padded to its column's width in editor columns, never narrower
    /// than three, the divider rebuilt from the widths and the alignments, and the cells placed
    /// by them. A row shorter than the widest is filled with empty cells.
    /// </summary>
    /// <param name="prefix">Written at the start of every line: an indent, quote markers, or nothing.</param>
    /// <param name="rows">The header row then the body rows; no divider.</param>
    public static IReadOnlyList<string> Write(string prefix, IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<TableAlignment> alignments)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(alignments);

        if (rows.Count == 0)
        {
            return [];
        }

        int columns = Math.Max(1, Math.Max(alignments.Count, rows.Max(r => r.Count)));
        var widths = new int[columns];

        foreach (IReadOnlyList<string> row in rows)
        {
            for (int c = 0; c < row.Count; c++)
            {
                widths[c] = Math.Max(widths[c], DisplayWidth.Of(row[c].Trim()));
            }
        }

        for (int c = 0; c < columns; c++)
        {
            // Room for the alignment colons, and never narrower than "---".
            widths[c] = Math.Max(widths[c], 3);
        }

        var output = new List<string>(rows.Count + 1) { WriteRow(prefix, rows[0], widths, alignments) };
        output.Add(WriteDivider(prefix, widths, alignments));

        for (int r = 1; r < rows.Count; r++)
        {
            output.Add(WriteRow(prefix, rows[r], widths, alignments));
        }

        return output;
    }

    /// <summary>A divider cell: at least one dash, a colon allowed at either end, nothing else.</summary>
    public static bool IsDividerCell(string text) => DividerCell().IsMatch(text);

    private static string WriteRow(string prefix, IReadOnlyList<string> cells, int[] widths, IReadOnlyList<TableAlignment> alignments)
    {
        var builder = new StringBuilder(prefix).Append('|');

        for (int c = 0; c < widths.Length; c++)
        {
            string value = c < cells.Count ? cells[c].Trim() : string.Empty;
            TableAlignment a = c < alignments.Count ? alignments[c] : TableAlignment.None;
            int slack = widths[c] - DisplayWidth.Of(value);

            string padded = a switch
            {
                TableAlignment.Right => new string(' ', slack) + value,
                TableAlignment.Center => new string(' ', slack / 2) + value + new string(' ', slack - (slack / 2)),
                _ => value + new string(' ', slack),
            };

            builder.Append(' ').Append(padded).Append(" |");
        }

        return builder.ToString();
    }

    private static string WriteDivider(string prefix, int[] widths, IReadOnlyList<TableAlignment> alignments)
    {
        var builder = new StringBuilder(prefix).Append('|');

        for (int c = 0; c < widths.Length; c++)
        {
            TableAlignment a = c < alignments.Count ? alignments[c] : TableAlignment.None;
            int width = widths[c];

            string body = a switch
            {
                TableAlignment.Left => ':' + new string('-', width - 1),
                TableAlignment.Right => new string('-', width - 1) + ':',
                TableAlignment.Center => ':' + new string('-', width - 2) + ':',
                _ => new string('-', width),
            };

            builder.Append(' ').Append(body).Append(" |");
        }

        return builder.ToString();
    }

    /// <summary>
    /// Tries to read a table whose header is line <paramref name="header"/>. True when the lines
    /// there are table-shaped, with <paramref name="end"/> the last of them; the table itself is
    /// null when the block is not one after all, because of what follows it.
    /// </summary>
    private static bool TryRead(IReadOnlyList<string> lines, bool[] mask, int header, out MarkdownTable? table, out int end)
    {
        table = null;
        end = header;

        if (mask[header] || mask[header + 1]
            || ReadRow(lines[header], header) is not { } head
            || ReadRow(lines[header + 1], header + 1) is not { IsDivider: true } divider
            || divider.Depth != head.Depth
            || ListMarker().IsMatch(lines[header], head.Prefix.Length)
            || IsIndentedCode(head))
        {
            return false;
        }

        var rows = new List<TableRow> { head, divider };
        end = header + 1;

        while (end + 1 < lines.Count
            && !mask[end + 1]
            && ReadRow(lines[end + 1], end + 1) is { } row
            && row.Depth == head.Depth)
        {
            rows.Add(row);
            end++;
        }

        if (!EndsCleanly(lines, end + 1, head.Depth))
        {
            return true;
        }

        table = new MarkdownTable(rows, [.. divider.Cells.Select(c => AlignmentOf(c.Text))]);

        return true;
    }

    /// <summary>
    /// Whether the line after a table's last row closes it. A blank line does, and so does
    /// anything that starts a block of its own. Plain text does not: it continues the paragraph,
    /// and Markdig then reads the whole block as a paragraph.
    /// </summary>
    private static bool EndsCleanly(IReadOnlyList<string> lines, int next, int depth)
    {
        if (next >= lines.Count)
        {
            return true;
        }

        (string prefix, int nextDepth) = PrefixOf(lines[next]);
        string content = lines[next][prefix.Length..];

        if (content.Trim().Length == 0)
        {
            return true;
        }

        if (nextDepth != depth)
        {
            // A deeper quote opens a block; a shallower line is a lazy continuation.
            return nextDepth > depth;
        }

        int indent = prefix.Length - QuotePart(lines[next]).Length;

        return indent < 4 && BlockStart().IsMatch(content);
    }

    private static bool IsIndentedCode(TableRow head)
    {
        string whitespace = head.Prefix[QuotePart(head.Prefix).Length..];
        int width = whitespace.Sum(c => c == '\t' ? 4 : 1);

        // Inside a quote the scanner cannot see indented code, so the model looks itself.
        return head.Depth > 0 && width >= 4;
    }

    private static TableAlignment AlignmentOf(string dividerCell)
    {
        bool left = dividerCell.StartsWith(':');
        bool right = dividerCell.EndsWith(':');

        return (left, right) switch
        {
            (true, true) => TableAlignment.Center,
            (true, false) => TableAlignment.Left,
            (false, true) => TableAlignment.Right,
            _ => TableAlignment.None,
        };
    }

    /// <summary>The prefix of a line - quote markers then indentation - and how many quotes it holds.</summary>
    private static (string Prefix, int Depth) PrefixOf(string text)
    {
        string quotes = QuotePart(text);
        int end = quotes.Length;

        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return (text[..end], quotes.Count(c => c == '>'));
    }

    private static string QuotePart(string text) => QuoteMarkers().Match(text).Value;

    /// <summary>
    /// The quote markers a line starts with, as written - each <c>&gt;</c> with the spaces around
    /// it - or empty outside a quote.
    /// </summary>
    public static string QuotePrefix(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return QuotePart(text);
    }

    /// <summary>
    /// The positions of the pipes that split a row. A backslash escapes the character after it,
    /// and a code span - a run of backticks closed by a run of the same length - keeps its pipes.
    /// An unclosed run of backticks is literal, as CommonMark has it, and does not swallow the
    /// rest of the row.
    /// </summary>
    private static List<int> PipesIn(string text, int from)
    {
        var pipes = new List<int>();

        for (int i = from; i < text.Length; i++)
        {
            char ch = text[i];

            if (ch == '\\')
            {
                i++;
                continue;
            }

            if (ch == '`')
            {
                int run = RunLength(text, i);
                int close = ClosingRun(text, i + run, run);

                i = (close >= 0 ? close + run : i + run) - 1;
                continue;
            }

            if (ch == '|')
            {
                pipes.Add(i);
            }
        }

        return pipes;
    }

    private static int RunLength(string text, int at)
    {
        int run = 0;

        while (at + run < text.Length && text[at + run] == '`')
        {
            run++;
        }

        return run;
    }

    /// <summary>Where a run of exactly <paramref name="length"/> backticks starts, from <paramref name="from"/> on, or -1.</summary>
    private static int ClosingRun(string text, int from, int length)
    {
        for (int i = from; i < text.Length; i++)
        {
            if (text[i] != '`')
            {
                continue;
            }

            int run = RunLength(text, i);

            if (run == length)
            {
                return i;
            }

            i += run - 1;
        }

        return -1;
    }

    /// <summary>The lines the model never reads: those the region scanner protects, fences inside quotes, and the caller's.</summary>
    private static bool[] KeepOut(IReadOnlyList<string> lines, IReadOnlyList<bool>? keepOut)
    {
        bool[] mask = MarkdownRegionScanner.FindProtectedLines(lines, includeIndentedCode: true, includeMathAndHtml: true);

        MarkQuotedFences(lines, mask);

        if (keepOut is not null)
        {
            for (int i = 0; i < mask.Length && i < keepOut.Count; i++)
            {
                mask[i] |= keepOut[i];
            }
        }

        return mask;
    }

    /// <summary>
    /// Marks fenced code inside quotes, which the region scanner does not see: its fence test
    /// starts at the line's first character, and a quoted fence starts with <c>&gt;</c>. A quoted
    /// fence also closes when its quote does.
    /// </summary>
    private static void MarkQuotedFences(IReadOnlyList<string> lines, bool[] mask)
    {
        string? fence = null;
        int fenceDepth = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            (string prefix, int depth) = PrefixOf(lines[i]);
            string content = lines[i][prefix.Length..];

            if (fence is not null)
            {
                if (depth < fenceDepth)
                {
                    fence = null;
                }
                else
                {
                    mask[i] = true;

                    if (FenceRun(content) is { } closer
                        && closer[0] == fence[0]
                        && closer.Length >= fence.Length
                        && content.TrimEnd().Length == closer.Length)
                    {
                        fence = null;
                    }

                    continue;
                }
            }

            if (depth > 0 && FenceRun(content) is { } opened)
            {
                fence = opened;
                fenceDepth = depth;
                mask[i] = true;
            }
        }
    }

    /// <summary>The run of three or more backticks or tildes a line opens with, or null.</summary>
    private static string? FenceRun(string content)
    {
        if (content.Length < 3 || content[0] is not ('`' or '~'))
        {
            return null;
        }

        char marker = content[0];
        int length = 0;

        while (length < content.Length && content[length] == marker)
        {
            length++;
        }

        if (length < 3 || (marker == '`' && content[length..].Contains('`', StringComparison.Ordinal)))
        {
            return null;
        }

        return content[..length];
    }

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex DividerCell();

    // Each quote marker may be indented up to three spaces and followed by one optional space.
    [GeneratedRegex(@"^(?:[ ]{0,3}>[ ]?)*")]
    private static partial Regex QuoteMarkers();

    [GeneratedRegex(@"\G(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$)")]
    private static partial Regex ListMarker();

    // What may start a block straight after a paragraph line: an ATX heading, a fence, a
    // thematic break, a quote, a bullet item with content, or an ordered item numbered 1.
    [GeneratedRegex(@"^(?:#{1,6}(?:[ \t]|$)|```|~~~|>|(?:[-*_])(?:[ \t]*(?:[-*_])){2,}[ \t]*$|[-*+][ \t]+\S|1[.)][ \t]+\S)")]
    private static partial Regex BlockStart();
}
