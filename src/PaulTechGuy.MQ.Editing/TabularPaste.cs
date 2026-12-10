// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// Turns cells copied from a spreadsheet into a pipe table.
///
/// What a spreadsheet puts on the clipboard as text is tab-separated: a tab between cells, a line
/// break between rows. A cell that itself holds a tab, a line break or a double quote is written
/// in double quotes, with its own quotes doubled - Excel does this, and so do the other
/// spreadsheets that copy the same way. That is read back here, so a cell with a line break in it
/// stays one cell and becomes a <c>&lt;br&gt;</c>.
///
/// The first row is the header, as it nearly always is in a copied range. Pipes in a cell are
/// escaped so they stay in it.
/// </summary>
public static class TabularPaste
{
    /// <summary>
    /// The rows and cells of tab-separated text, or null when it does not look like cells.
    /// </summary>
    /// <param name="requireGrid">
    /// Ask for a real grid: at least two rows and two columns, every row as wide as the first.
    /// That is the test before turning an ordinary Ctrl+V into a table, where a line of prose that
    /// happens to hold a tab must stay prose. Paste as Table asks for less, because someone
    /// chose it: any text with a row in it will do.
    /// </param>
    public static IReadOnlyList<IReadOnlyList<string>>? Read(string text, bool requireGrid)
    {
        ArgumentNullException.ThrowIfNull(text);

        string body = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        // The line break after the last row is the end of the copy, not an empty row.
        if (body.EndsWith('\n'))
        {
            body = body[..^1];
        }

        if (body.Trim().Length == 0)
        {
            return null;
        }

        List<List<string>> rows = Split(body);

        if (requireGrid
            && (rows.Count < 2 || rows[0].Count < 2 || rows.Any(r => r.Count != rows[0].Count)))
        {
            return null;
        }

        return rows;
    }

    /// <summary>The text as a lined-up pipe table, one line per row, or null when it is not cells.</summary>
    public static string? ToMarkdown(string text, bool requireGrid)
    {
        if (Read(text, requireGrid) is not { } rows)
        {
            return null;
        }

        List<IReadOnlyList<string>> cells = [.. rows.Select(r => (IReadOnlyList<string>)[.. r.Select(Cell)])];

        return string.Join("\n", MarkdownTable.Write(string.Empty, cells, []));
    }

    /// <summary>A copied cell as a table cell: trimmed, line breaks as &lt;br&gt;, pipes escaped.</summary>
    private static string Cell(string value)
    {
        string[] lines = value.Split('\n');
        string joined = string.Join("<br>", lines.Select(l => l.Trim()));

        var builder = new StringBuilder(joined.Length);

        for (int i = 0; i < joined.Length; i++)
        {
            if (joined[i] == '|' && (i == 0 || joined[i - 1] != '\\'))
            {
                builder.Append('\\');
            }

            builder.Append(joined[i]);
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// Splits the text into rows of cells. A cell that starts with a double quote is quoted only
    /// when the closing quote is followed by a tab, a line break or the end; otherwise the quote
    /// is part of the cell, as in <c>5" pipe</c>.
    /// </summary>
    private static List<List<string>> Split(string body)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        int i = 0;

        while (true)
        {
            string cell;

            if (i < body.Length && body[i] == '"' && TryQuoted(body, i, out string quoted, out int after))
            {
                cell = quoted;
                i = after;
            }
            else
            {
                int stop = i;

                while (stop < body.Length && body[stop] != '\t' && body[stop] != '\n')
                {
                    stop++;
                }

                cell = body[i..stop];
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
                row = [];
            }

            i++;
        }
    }

    private static bool TryQuoted(string body, int start, out string value, out int after)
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

                if (i + 1 == body.Length || body[i + 1] is '\t' or '\n')
                {
                    value = builder.ToString();
                    after = i + 1;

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
}
