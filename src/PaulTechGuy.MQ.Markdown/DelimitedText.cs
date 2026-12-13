// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace PaulTechGuy.MQ.Markdown;

/// <summary>One separator Convert to Table could split on, as <see cref="DelimitedText.Detect"/> scored it.</summary>
/// <param name="Separator">The separator, or <see cref="DelimitedText.AlignedColumns"/>.</param>
/// <param name="Columns">The column count most records agree on.</param>
/// <param name="Consistency">The share of records with that many cells, from 0 to 1.</param>
/// <param name="Eligible">Whether it splits well enough to be offered as the answer.</param>
public sealed record DelimitedCandidate(char Separator, int Columns, double Consistency, bool Eligible);

/// <summary>What <see cref="DelimitedText.Detect"/> found.</summary>
/// <param name="Candidates">Every separator tried, best first.</param>
/// <param name="Best">The separator to start on, or null when none splits the text.</param>
/// <param name="Confident">
/// Whether <see cref="Best"/> is sure enough to be labeled "(detected)". When it is not, the dialog
/// opens on the separator used last and says the text is one column.
/// </param>
public sealed record DelimitedDetection(IReadOnlyList<DelimitedCandidate> Candidates, char? Best, bool Confident);

/// <summary>Text read into rows of cells, and what was dropped on the way.</summary>
/// <param name="Rows">The records, each a list of cells, as written: not trimmed, not escaped.</param>
/// <param name="DividersDropped">Divider rows (<c>| --- |</c>) left out of pipe text.</param>
public sealed record DelimitedRows(IReadOnlyList<IReadOnlyList<string>> Rows, int DividersDropped);

/// <summary>
/// Reads text split by a separator - tab, comma, semicolon, pipe, any other character, or columns
/// lined up with spaces - into rows of cells, and works out which separator a piece of text uses.
///
/// One reader for Convert to Table, Paste as Table and Insert > Table from CSV File, with honest
/// differences between separators rather than one rule bent to fit all of them:
///
/// - Tab follows what a spreadsheet puts on the clipboard. A cell is quoted only when the quote is
///   its first character and the closing quote is followed by a tab, a line break or the end;
///   <c>5" pipe</c> keeps its quote.
/// - Comma, semicolon and any other character follow RFC 4180, with one leniency: spaces are
///   allowed around a quoted field, as hand-written CSV often has them.
/// - Pipe reads each line as <see cref="MarkdownTable.ReadRow"/> does, so a code span or an
///   escaped pipe stays in its cell, and drops divider rows: pipe text is usually a table that
///   lost its divider, or kept one in the wrong place.
/// - Aligned columns cut each line where every line has a space, which keeps single spaces inside
///   a cell and empty cells in their column - a terminal listing reads as it looks.
/// </summary>
public static class DelimitedText
{
    /// <summary>The separator that means "columns lined up with spaces".</summary>
    public const char AlignedColumns = '\0';

    /// <summary>How many records detection looks at. Enough to see a pattern, cheap on a large file.</summary>
    public const int SampleRecords = 50;

    // Tie order when two separators split equally well. Semicolon ranks above comma: in a;1,5;2,25
    // both give three cells, and a decimal comma inside data is far commoner than a semicolon.
    private static readonly char[] Order = ['\t', '|', ';', ',', AlignedColumns];

    /// <summary>
    /// The text as rows of cells. One line break at the very end is the end of the text, not an
    /// empty last row.
    /// </summary>
    /// <param name="quotes">Whether text in double quotes is one cell. Ignored for pipe and aligned columns.</param>
    /// <param name="skipBlank">Whether blank lines are left out. When kept, each is a row of one empty cell.</param>
    /// <param name="maxRecords">Stop after this many records; null reads them all.</param>
    public static DelimitedRows Read(string text, char separator, bool quotes = true, bool skipBlank = true, int? maxRecords = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        string body = Body(text);

        if (body.Length == 0)
        {
            return new DelimitedRows([], 0);
        }

        int dividers = 0;
        List<IReadOnlyList<string>> rows = separator switch
        {
            '|' => ReadPipes(body, skipBlank, maxRecords, out dividers),
            AlignedColumns => ReadAligned(body, skipBlank, maxRecords),
            _ => [.. Parse(body, separator, quotes, maxRecords)
                .Where(r => !skipBlank || !IsBlank(r))
                .Select(r => (IReadOnlyList<string>)[.. r.Select(c => c.Text)])],
        };

        return new DelimitedRows(rows, dividers);
    }

    /// <summary>
    /// Which separator the text uses, judged on its first <see cref="SampleRecords"/> records.
    ///
    /// For each candidate, the column count most records agree on and the share that do. One is
    /// eligible with two or more columns and four records in five agreeing; comma and semicolon are
    /// not when the cells read as sentences (a median of more than three words), since a paragraph
    /// with commas in it splits evenly enough to fool a count. The best is the most consistent, then
    /// the widest, then the first in the order tab, pipe, semicolon, comma, aligned columns.
    ///
    /// Text where every line holds a pipe that splits it is pipe text whatever the counts say: it
    /// is a table missing its divider. A hint - a fence's tag or a file's extension - wins outright.
    /// </summary>
    /// <param name="hint">The separator a fence tag or file extension names, or null.</param>
    public static DelimitedDetection Detect(string text, char? hint = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        string body = Body(text);
        string[] lines = [.. body.Split('\n').Where(l => l.Trim().Length > 0).Take(SampleRecords)];

        List<DelimitedCandidate> candidates = [.. Order.Select(s => Score(body, s)).OrderByDescending(c => c.Eligible)
            .ThenByDescending(c => c.Consistency)
            .ThenByDescending(c => c.Columns)
            .ThenBy(c => Array.IndexOf(Order, c.Separator))];

        if (hint is { } named)
        {
            return new DelimitedDetection(candidates, named, Confident: true);
        }

        if (lines.Length > 0 && lines.All(l => MarkdownTable.ReadRow(l) is not null))
        {
            return new DelimitedDetection(candidates, '|', Confident: true);
        }

        DelimitedCandidate? best = candidates.FirstOrDefault(c => c.Eligible);

        if (best is null)
        {
            return new DelimitedDetection(candidates, null, Confident: false);
        }

        // The floor: two records agreeing is a pattern; one record is only trusted when nothing
        // else would split it.
        bool confident = lines.Length >= 2 || candidates.Count(c => c.Columns >= 2) == 1;

        return new DelimitedDetection(candidates, best.Separator, confident);
    }

    /// <summary>
    /// Cells written with a separator, a cell quoted when it holds the separator, a quote, a line
    /// break, or space at either end, with its quotes doubled. Rows are joined with CRLF and the
    /// last has no line break after it.
    /// </summary>
    public static string Write(IEnumerable<IReadOnlyList<string>> rows, char separator)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return string.Join("\r\n", rows.Select(r => string.Join(separator, r.Select(c => Quote(c, separator)))));
    }

    /// <summary>A cell as <see cref="Write"/> writes it.</summary>
    public static string Quote(string cell, char separator)
    {
        ArgumentNullException.ThrowIfNull(cell);

        bool needs = cell.Contains(separator, StringComparison.Ordinal)
            || cell.Contains('"', StringComparison.Ordinal)
            || cell.Contains('\n', StringComparison.Ordinal)
            || cell.Contains('\r', StringComparison.Ordinal)
            || (cell.Length > 0 && (char.IsWhiteSpace(cell[0]) || char.IsWhiteSpace(cell[^1])));

        return needs ? "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : cell;
    }

    // ------------------------------------------------------------------ detection

    private static DelimitedCandidate Score(string body, char separator)
    {
        List<(int Raw, int Trimmed, IReadOnlyList<Cell> Cells)> records;

        if (separator == AlignedColumns)
        {
            List<IReadOnlyList<string>> aligned = ReadAligned(body, skipBlank: true, SampleRecords);

            if (aligned.Count < 3 || aligned[0].Count < 2)
            {
                return new DelimitedCandidate(separator, aligned.Count == 0 ? 0 : aligned[0].Count, 0, Eligible: false);
            }

            // Every line is cut at the same places, so every record has the same count; what
            // tells a listing from ragged prose is whether the cells are filled.
            double filled = aligned.Count(r => r.All(c => c.Trim().Length > 0)) / (double)aligned.Count;

            return new DelimitedCandidate(separator, aligned[0].Count, filled, Eligible: filled >= 0.8);
        }

        if (separator == '|')
        {
            records = [.. ReadPipes(body, skipBlank: true, SampleRecords, out _)
                .Select(r => (r.Count, TrimmedCount(r), (IReadOnlyList<Cell>)[.. r.Select(c => new Cell(c, false))]))];
        }
        else
        {
            records = [.. Parse(body, separator, quotes: true, SampleRecords)
                .Where(r => !IsBlank(r))
                .Select(r => (r.Count, TrimmedCount([.. r.Select(c => c.Text)]), (IReadOnlyList<Cell>)r))];
        }

        if (records.Count == 0)
        {
            return new DelimitedCandidate(separator, 0, 0, Eligible: false);
        }

        // The count most records agree on. A record agrees with k when it has at least k cells and
        // nothing past the k-th but empty ones: a trailing separator does not make a new column.
        int[] options = [.. records.SelectMany(r => new[] { r.Raw, r.Trimmed }).Distinct()];
        (int columns, int agreeing) = options
            .Select(k => (k, records.Count(r => r.Trimmed <= k && k <= r.Raw)))
            .OrderByDescending(x => x.Item2)
            .ThenByDescending(x => x.k)
            .First();

        double consistency = agreeing / (double)records.Count;
        bool eligible = columns >= 2 && consistency >= 0.8;

        if (eligible && separator is ',' or ';' && ReadsAsProse(records.SelectMany(r => r.Cells)))
        {
            eligible = false;
        }

        return new DelimitedCandidate(separator, columns, consistency, eligible);
    }

    private static bool ReadsAsProse(IEnumerable<Cell> cells)
    {
        int[] words = [.. cells.Where(c => !c.Quoted && c.Text.Trim().Length > 0)
            .Select(c => c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)
            .Order()];

        return words.Length > 0 && words[words.Length / 2] > 3;
    }

    private static int TrimmedCount(IReadOnlyList<string> cells)
    {
        int count = cells.Count;

        while (count > 1 && cells[count - 1].Trim().Length == 0)
        {
            count--;
        }

        return count;
    }

    // ------------------------------------------------------------------ separated values

    private readonly record struct Cell(string Text, bool Quoted);

    private static string Body(string text)
    {
        string body = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        return body.EndsWith('\n') ? body[..^1] : body;
    }

    private static bool IsBlank(IReadOnlyList<Cell> record) => record.Count == 1 && record[0].Text.Trim().Length == 0 && !record[0].Quoted;

    /// <summary>
    /// Splits text on a separator. Tab reads quotes strictly, as a spreadsheet's clipboard writes
    /// them; every other separator allows spaces around a quoted field.
    /// </summary>
    private static List<List<Cell>> Parse(string body, char separator, bool quotes, int? maxRecords)
    {
        bool lenient = separator != '\t';
        var rows = new List<List<Cell>>();
        var row = new List<Cell>();
        int i = 0;

        while (true)
        {
            Cell cell;
            int start = i;

            if (lenient)
            {
                while (start < body.Length && body[start] == ' ')
                {
                    start++;
                }
            }

            if (quotes && start < body.Length && body[start] == '"' && TryQuoted(body, start, separator, lenient, out string quoted, out int after))
            {
                cell = new Cell(quoted, true);
                i = after;
            }
            else
            {
                int stop = i;

                while (stop < body.Length && body[stop] != separator && body[stop] != '\n')
                {
                    stop++;
                }

                cell = new Cell(body[i..stop], false);
                i = stop;
            }

            row.Add(cell);

            if (i >= body.Length)
            {
                rows.Add(row);

                return rows;
            }

            if (body[i] == '\n')
            {
                rows.Add(row);

                if (rows.Count == maxRecords)
                {
                    return rows;
                }

                row = [];
            }

            i++;
        }
    }

    private static bool TryQuoted(string body, int start, char separator, bool lenient, out string value, out int after)
    {
        var builder = new StringBuilder();
        int i = start + 1;

        while (i < body.Length)
        {
            if (body[i] == '"')
            {
                if (i + 1 < body.Length && body[i + 1] == '"')
                {
                    builder.Append('"');
                    i += 2;
                    continue;
                }

                int end = i + 1;

                if (lenient)
                {
                    while (end < body.Length && body[end] == ' ')
                    {
                        end++;
                    }
                }

                if (end == body.Length || body[end] == separator || body[end] == '\n')
                {
                    value = builder.ToString();
                    after = end;

                    return true;
                }

                break;
            }

            builder.Append(body[i]);
            i++;
        }

        value = string.Empty;
        after = start;

        return false;
    }

    // ------------------------------------------------------------------ pipes

    private static List<IReadOnlyList<string>> ReadPipes(string body, bool skipBlank, int? maxRecords, out int dividers)
    {
        var rows = new List<IReadOnlyList<string>>();
        dividers = 0;

        foreach (string line in body.Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                if (!skipBlank)
                {
                    rows.Add([string.Empty]);
                }
            }
            else if (MarkdownTable.ReadRow(line) is { } row)
            {
                if (row.IsDivider)
                {
                    dividers++;
                    continue;
                }

                rows.Add([.. row.Cells.Select(c => UnescapePipes(c.Text))]);
            }
            else
            {
                rows.Add([line.Trim()]);
            }

            if (rows.Count == maxRecords)
            {
                break;
            }
        }

        return rows;
    }

    /// <summary>
    /// <c>\|</c> as a plain pipe, outside code spans: the cell's own text, which the table writer
    /// escapes again. Inside a code span the pipe is left alone, as the writer leaves it.
    /// </summary>
    public static string UnescapePipes(string cell)
    {
        if (!cell.Contains("\\|", StringComparison.Ordinal))
        {
            return cell;
        }

        var builder = new StringBuilder(cell.Length);
        int i = 0;

        while (i < cell.Length)
        {
            if (cell[i] == '`')
            {
                int run = RunOf(cell, i, '`');
                int close = ClosingRun(cell, i + run, run);

                if (close >= 0)
                {
                    builder.Append(cell, i, close + run - i);
                    i = close + run;
                    continue;
                }

                builder.Append(cell, i, run);
                i += run;
                continue;
            }

            if (cell[i] == '\\' && i + 1 < cell.Length && cell[i + 1] == '|')
            {
                builder.Append('|');
                i += 2;
                continue;
            }

            builder.Append(cell[i]);
            i++;
        }

        return builder.ToString();
    }

    /// <summary>How many times <paramref name="c"/> repeats from <paramref name="start"/>.</summary>
    public static int RunOf(string text, int start, char c)
    {
        int end = start;

        while (end < text.Length && text[end] == c)
        {
            end++;
        }

        return end - start;
    }

    /// <summary>Where a backtick run of exactly <paramref name="length"/> starts, from <paramref name="from"/>; -1 for none.</summary>
    public static int ClosingRun(string text, int from, int length)
    {
        int i = from;

        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                int run = RunOf(text, i, '`');

                if (run == length)
                {
                    return i;
                }

                i += run;
            }
            else
            {
                i++;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------ aligned columns

    /// <summary>
    /// Cuts each line where every line has a space. Tabs are expanded to the next multiple of eight
    /// first and positions are display columns, so wide characters line up as they do on screen.
    ///
    /// A run of such positions is a cut only when at least two lines have text on each side of it:
    /// a column of spaces past the end of most lines, beside one long line, is not a column break.
    /// Needs three non-blank lines; fewer is one column.
    /// </summary>
    private static List<IReadOnlyList<string>> ReadAligned(string body, bool skipBlank, int? maxRecords)
    {
        List<string> all = [.. body.Split('\n').Select(ExpandTabs)];

        if (maxRecords is { } max)
        {
            all = [.. all.Where(l => !skipBlank || l.Trim().Length > 0).Take(max)];
        }

        List<string> lines = [.. all.Where(l => l.Trim().Length > 0)];

        if (lines.Count < 3)
        {
            return [.. all.Where(l => !skipBlank || l.Trim().Length > 0).Select(l => (IReadOnlyList<string>)[l.Trim()])];
        }

        // Each line as display cells: one entry per column, holding whether it is a space.
        List<bool[]> blanks = [.. lines.Select(SpaceMap)];
        int width = blanks.Max(b => b.Length);
        bool[] gutter = new bool[width];

        for (int p = 0; p < width; p++)
        {
            gutter[p] = blanks.All(b => p >= b.Length || b[p]);
        }

        // The runs of gutter columns, inner ones only: spaces before the first text or after
        // the last are not between columns.
        var runs = new List<(int Start, int End)>();
        int q = 0;

        while (q < width)
        {
            if (!gutter[q])
            {
                q++;
                continue;
            }

            int runStart = q;

            while (q < width && gutter[q])
            {
                q++;
            }

            if (runStart > 0 && q < width)
            {
                runs.Add((runStart, q));
            }
        }

        // A run cuts when two or more lines have text in the stretch on each side of it, up to
        // the neighboring run. The stretch, not the one column beside the run: a right-aligned
        // number column has text at its gutter's edge on the widest line only.
        var cuts = new List<int>();
        int segmentStart = 0;

        for (int r = 0; r < runs.Count; r++)
        {
            int nextStart = r + 1 < runs.Count ? runs[r + 1].Start : width;
            int before = blanks.Count(b => HasTextIn(b, segmentStart, runs[r].Start));
            int after = blanks.Count(b => HasTextIn(b, runs[r].End, nextStart));

            if (before >= 2 && after >= 2)
            {
                cuts.Add(runs[r].End);
                segmentStart = runs[r].End;
            }
        }

        var rows = new List<IReadOnlyList<string>>();

        foreach (string line in all)
        {
            if (line.Trim().Length == 0)
            {
                if (!skipBlank)
                {
                    rows.Add([string.Empty]);
                }

                continue;
            }

            rows.Add(Cut(line, cuts));
        }

        return rows;
    }

    private static bool HasTextIn(bool[] map, int from, int to)
    {
        for (int p = from; p < Math.Min(to, map.Length); p++)
        {
            if (!map[p])
            {
                return true;
            }
        }

        return false;
    }

    private static string ExpandTabs(string line)
    {
        if (!line.Contains('\t', StringComparison.Ordinal))
        {
            return line;
        }

        var builder = new StringBuilder(line.Length + 8);
        int column = 0;

        foreach (char c in line)
        {
            if (c == '\t')
            {
                int spaces = 8 - (column % 8);
                builder.Append(' ', spaces);
                column += spaces;
            }
            else
            {
                builder.Append(c);
                column += DisplayWidth.Of(c.ToString());
            }
        }

        return builder.ToString();
    }

    /// <summary>For each display column of the line, whether it is a space.</summary>
    private static bool[] SpaceMap(string line)
    {
        var map = new List<bool>(line.Length);

        foreach (string element in TextElements(line))
        {
            int width = Math.Max(1, DisplayWidth.Of(element));
            bool space = element == " ";

            for (int w = 0; w < width; w++)
            {
                map.Add(space);
            }
        }

        return [.. map];
    }

    /// <summary>The line cut at display columns <paramref name="cuts"/>, each piece trimmed.</summary>
    private static string[] Cut(string line, List<int> cuts)
    {
        var pieces = new List<string>(cuts.Count + 1);
        var current = new StringBuilder();
        int column = 0;
        int next = 0;

        foreach (string element in TextElements(line))
        {
            while (next < cuts.Count && column >= cuts[next])
            {
                pieces.Add(current.ToString().Trim());
                current.Clear();
                next++;
            }

            current.Append(element);
            column += Math.Max(1, DisplayWidth.Of(element));
        }

        pieces.Add(current.ToString().Trim());

        // A short line ends before the last cuts: its missing cells are empty.
        while (pieces.Count < cuts.Count + 1)
        {
            pieces.Add(string.Empty);
        }

        return [.. pieces];
    }

    private static IEnumerable<string> TextElements(string line)
    {
        System.Globalization.TextElementEnumerator elements = System.Globalization.StringInfo.GetTextElementEnumerator(line);

        while (elements.MoveNext())
        {
            yield return elements.GetTextElement();
        }
    }
}
