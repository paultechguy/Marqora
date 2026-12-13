// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>What <see cref="TableFromDelimited.Build"/> made.</summary>
/// <param name="Lines">The table, lined up, without any prefix. Empty when there was nothing to make one of.</param>
/// <param name="Rows">Body rows, the header not counted.</param>
/// <param name="Columns">Columns in the table.</param>
/// <param name="Notes">What changed on the way, in words for the dialog's summary.</param>
public sealed record TableConversion(IReadOnlyList<string> Lines, int Rows, int Columns, IReadOnlyList<string> Notes)
{
    public bool IsEmpty => Lines.Count == 0;
}

/// <summary>
/// Delimited text as a pipe table, for Convert to Table, its dialog's preview, Paste as Table and
/// Insert > Table from CSV File.
///
/// The table it writes is one Markdig reads back as a table with the same cells; a test parses
/// every fixture with the renderer's own pipeline to hold it to that. Getting there takes more
/// than putting pipes between cells:
///
/// - A pipe in a cell is escaped, except inside a code span, where Markdig keeps it in the cell
///   unescaped and a backslash would show. A backslash written just before a pipe is doubled, or
///   it would escape the escape.
/// - A backtick that does not close a code span within its own cell is escaped. Markdig gives code
///   spans precedence over the pipes that split columns, so one stray backtick in each of two rows
///   pairs up across the row break and the whole table reads as a paragraph.
/// - A line break in a cell is a <c>&lt;br&gt;</c>, each line trimmed.
/// </summary>
public static partial class TableFromDelimited
{
    /// <summary>Rows past which the dialog warns, and makes Cancel the default.</summary>
    public const int LargeRows = 5_000;

    /// <summary>Rows past which Convert to Table refuses: a markdown table that long helps nobody.</summary>
    public const int MaxRows = 100_000;

    /// <summary>
    /// The text as a table, or an empty conversion when it holds no cells or the separator is
    /// missing.
    /// </summary>
    /// <param name="maxRows">Stop after this many body rows, for a preview; null converts them all.</param>
    public static TableConversion Build(string text, ConvertToTableOptions options, int? maxRows = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);

        if (options.SeparatorChar is not { } separator)
        {
            return new TableConversion([], 0, 0, ["Type a separator to split on"]);
        }

        int? records = maxRows is { } max ? max + 1 : null;
        DelimitedRows read = DelimitedText.Read(text, separator, options.Quotes, options.SkipBlankLines, records);
        List<string[]> rows = [.. read.Rows.Select(r => r.Select(CellText).ToArray())];

        if (rows.Count == 0 || rows.All(r => r.All(c => c.Length == 0)))
        {
            return new TableConversion([], 0, 0, ["Nothing to convert"]);
        }

        var notes = new List<string>();

        if (read.DividersDropped > 0)
        {
            notes.Add(read.DividersDropped == 1 ? "Divider row removed" : $"{read.DividersDropped} divider rows removed");
        }

        int columns = rows.Max(r => r.Length);

        // A column empty in every row, at the right, is a trailing separator rather than data.
        int used = columns;

        while (used > 1 && rows.All(r => r.Length < used || r[used - 1].Length == 0))
        {
            used--;
        }

        if (used < columns)
        {
            notes.Add(columns - used == 1 ? "Empty last column dropped" : $"{columns - used} empty columns dropped");
            columns = used;
        }

        List<IReadOnlyList<string>> cells = [.. rows.Select(r => (IReadOnlyList<string>)Pad(r, columns))];

        if (!options.FirstRowIsHeader)
        {
            cells.Insert(0, [.. Enumerable.Range(1, columns).Select(c => $"Column {c}")]);
        }

        int body = cells.Count - 1;
        TableAlignment[] alignments = new TableAlignment[columns];

        if (options.AlignNumbers && body > 0)
        {
            for (int c = 0; c < columns; c++)
            {
                IEnumerable<string> values = cells.Skip(1).Select(r => r[c]).Where(v => v.Length > 0);

                if (values.Any() && values.All(IsNumber))
                {
                    alignments[c] = TableAlignment.Right;
                }
            }
        }

        return new TableConversion(MarkdownTable.Write(string.Empty, cells, alignments), body, columns, notes);
    }

    /// <summary>
    /// The table's lines with their prefixes - the first line's own, the rest's shared - and a
    /// blank line after when the source asks for one.
    /// </summary>
    public static IReadOnlyList<string> Placed(TableConversion table, TableSource source)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(source);

        var lines = new List<string>(table.Lines.Count + 1);

        for (int i = 0; i < table.Lines.Count; i++)
        {
            lines.Add((i == 0 ? source.FirstPrefix : source.Prefix) + table.Lines[i]);
        }

        if (source.BlankAfter is { } blank)
        {
            lines.Add(blank);
        }

        return lines;
    }

    /// <summary>
    /// Whether every value has one culture-free number shape: an optional sign or opening
    /// parenthesis, an optional currency symbol, digits with at most one kind of group separator,
    /// an optional decimal part, an optional percent or trailing symbol, an optional closing
    /// parenthesis. <c>1,234.50</c>, <c>1.234,50</c>, <c>(12)</c>, <c>-5%</c>, <c>€ 3</c>.
    /// Not <c>1.2.3</c>, a date or a version.
    /// </summary>
    public static bool IsNumber(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return NumberShape().IsMatch(value.Trim());
    }

    /// <summary>
    /// A cell as table text: each line trimmed and joined with <c>&lt;br&gt;</c>, stray backticks
    /// escaped, pipes outside code spans escaped.
    /// </summary>
    public static string CellText(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        string joined = string.Join("<br>", raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(l => l.Trim()))
            .Trim();

        // The <br>s of a cell whose lines were blank at either end.
        while (joined.StartsWith("<br>", StringComparison.Ordinal))
        {
            joined = joined[4..].TrimStart();
        }

        while (joined.EndsWith("<br>", StringComparison.Ordinal))
        {
            joined = joined[..^4].TrimEnd();
        }

        var builder = new StringBuilder(joined.Length + 4);
        int i = 0;

        while (i < joined.Length)
        {
            char ch = joined[i];

            if (ch == '`')
            {
                int run = DelimitedText.RunOf(joined, i, '`');
                int close = DelimitedText.ClosingRun(joined, i + run, run);

                if (close >= 0)
                {
                    // A balanced code span, copied whole: its pipes stay as they are.
                    builder.Append(joined, i, close + run - i);
                    i = close + run;
                }
                else
                {
                    builder.Insert(builder.Length, @"\`", run);
                    i += run;
                }

                continue;
            }

            if (ch == '\\')
            {
                int run = DelimitedText.RunOf(joined, i, '\\');

                // Backslashes just before a pipe are the cell's own text: doubled, so the pipe's
                // escape that follows is not eaten by them.
                if (i + run < joined.Length && joined[i + run] == '|')
                {
                    builder.Append('\\', run * 2);
                }
                else
                {
                    builder.Append('\\', run);
                }

                i += run;
                continue;
            }

            if (ch == '|')
            {
                builder.Append(@"\|");
                i++;
                continue;
            }

            builder.Append(ch);
            i++;
        }

        return builder.ToString();
    }

    private static string[] Pad(string[] row, int columns)
    {
        if (row.Length == columns)
        {
            return row;
        }

        string[] padded = new string[columns];

        for (int c = 0; c < columns; c++)
        {
            padded[c] = c < row.Length ? row[c] : string.Empty;
        }

        return padded;
    }

    /// <summary>A line count in words: "1 row", "1,204 rows".</summary>
    public static string RowsText(int rows) =>
        rows == 1 ? "1 row" : rows.ToString("N0", CultureInfo.InvariantCulture) + " rows";

    [GeneratedRegex(
        @"^\(?[+\-−]?(?:\p{Sc}\s?)?(?:\d{1,3}(?<g>[,. '’ ])\d{3}(?:\k<g>\d{3})*|\d+)(?:[.,]\d+)?(?:\s?(?:%|\p{Sc}))?\)?$")]
    private static partial Regex NumberShape();
}
