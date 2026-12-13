// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Editing;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// Convert to Table's output, read back by the renderer: every converted fixture must parse as a
/// table with the rows and columns it was given, and each cell's plain text must be the text that
/// went in. Markdig is the authority here, not the table model, because Markdig is what draws it.
/// </summary>
public sealed class TableFromDelimitedOracleTests
{
    private static readonly ConvertToTableOptions Tsv = new(TableSeparator.Tab, AlignNumbers: false);

    /// <summary>Converts rows written as TSV, renders the result and returns what the renderer read.</summary>
    private static TableData RoundTrip(string[][] rows)
    {
        string tsv = string.Join("\n", rows.Select(r => string.Join('\t', r.Select(c => Markdown.DelimitedText.Quote(c, '\t')))));
        TableConversion table = TableFromDelimited.Build(tsv, Tsv);
        string markdown = string.Join("\n", table.Lines);
        IReadOnlyList<TableData> found = TableExport.ReadAll(markdown);

        found.Count.ShouldBe(1, "Markdig did not read a table from:\n" + markdown);

        TableData read = found[0];

        read.Plain.Count.ShouldBe(rows.Length, markdown);
        read.Plain.ShouldAllBe(r => r.Count == rows.Max(x => x.Length), markdown);

        return read;
    }

    private static void ShouldRoundTrip(params string[][] rows)
    {
        TableData read = RoundTrip(rows);

        for (int r = 0; r < rows.Length; r++)
        {
            for (int c = 0; c < rows[r].Length; c++)
            {
                string expected = string.Join("\n", rows[r][c].Split('\n').Select(l => l.Trim())).Trim();

                read.Plain[r][c].ShouldBe(expected, $"row {r}, column {c}");
            }
        }
    }

    [Fact]
    public void Pipes_in_cells_stay_in_their_cells()
    {
        ShouldRoundTrip(["a|b", "c"], ["|", "x | y | z"]);
    }

    [Fact]
    public void A_backslash_before_a_pipe_stays_a_backslash()
    {
        ShouldRoundTrip(["path", "note"], [@"a\|b", @"c\\|d"]);
    }

    [Fact]
    public void One_stray_backtick_in_each_of_two_rows_does_not_break_the_table()
    {
        ShouldRoundTrip(["size", "note"], ["5`", "x"], ["y", "it's 6` long"]);
    }

    [Fact]
    public void Odd_runs_of_backticks_are_text()
    {
        ShouldRoundTrip(["a", "b"], ["``", "```x"], ["`", "y``"]);
    }

    [Fact]
    public void A_pipe_inside_a_code_span_stays_in_the_cell_unescaped()
    {
        TableData read = RoundTrip([["code", "x"], ["`a|b`", "y"]]);

        read.Plain[1][0].ShouldBe("a|b");
        read.Source[1][0].ShouldBe("`a|b`");
    }

    [Fact]
    public void Block_markers_in_cells_are_text()
    {
        ShouldRoundTrip(["# not a heading", "> not a quote"], ["---", "- not a list"], ["a < b", "2 * 3"]);
    }

    [Fact]
    public void A_one_column_row_of_dashes_is_a_row_not_a_divider()
    {
        ShouldRoundTrip(["head"], ["---"], ["x"]);
    }

    [Fact]
    public void Line_breaks_in_a_cell_come_back_as_line_breaks()
    {
        ShouldRoundTrip(["a", "b"], ["two\nlines", "  padded  \n  too "]);
    }

    [Fact]
    public void Empty_header_cells_and_wide_characters_survive()
    {
        ShouldRoundTrip(["", "名前", ""], ["東京", "1", "x"]);
    }

    [Fact]
    public void Windows_paths_keep_their_backslashes()
    {
        ShouldRoundTrip(["path"], [@"C:\Temp\new"]);
    }

    [Theory]
    [InlineData("a,b\n1,2", ',')]
    [InlineData("a;b;c\n1;2;3\n4;5;6", ';')]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |", '|')]
    public void Every_separator_makes_a_table_markdig_reads(string text, char separator)
    {
        var options = new ConvertToTableOptions(ConvertToTableOptions.SeparatorFor(separator));
        TableConversion table = TableFromDelimited.Build(text, options);

        TableExport.ReadAll(string.Join("\n", table.Lines)).ShouldHaveSingleItem();
    }
}
