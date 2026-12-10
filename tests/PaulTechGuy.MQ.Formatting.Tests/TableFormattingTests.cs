// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Formatting.Tests;

/// <summary>
/// What Format Document does to a pipe table: pads every cell so the pipes line up, rebuilds the
/// divider from the column widths, and keeps the alignment colons.
///
/// These pin the table pass as it stands, so a change to how tables are read shows up here as a
/// deliberate edit to an expectation rather than as a surprise in someone's document. A test
/// whose name says "today" records a behavior expected to change on purpose.
/// </summary>
public sealed class TableFormattingTests
{
    private static readonly FormatOptions TablesOnly = new()
    {
        HeadingSpace = false,
        TrailingWhitespace = false,
        NormalizeMarkers = false,
        LineEndings = false,
        BlankLines = false,
        ListMarkerSpace = false,
        LinkSyntax = false,
        EofNewline = false,
        CollapseBlanks = false,
        OrderedNumbering = false,
        BlockquoteSpace = false,
        FormatTables = true,
        TidyCodeFences = false,
        SetextToAtx = false,
        UnifyEmphasis = false,
        ReflowParagraphs = false,
    };

    private static string Format(string markdown) =>
        new MarkdownFormatter().Format(markdown, TablesOnly).Text.Replace("\r\n", "\n");

    private static string FormatLines(string markdown, int first, int last) =>
        new MarkdownFormatter().FormatLines(markdown, first, last, TablesOnly).Text.Replace("\r\n", "\n");

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    [Fact]
    public void A_loose_table_is_padded_and_no_column_is_narrower_than_three()
    {
        string table = Lines(
            "| a | bb |",
            "|---|---|",
            "| ccc | d |");

        Format(table).ShouldBe(Lines(
            "| a   | bb  |",
            "| --- | --- |",
            "| ccc | d   |"));
    }

    [Fact]
    public void An_aligned_table_is_left_alone()
    {
        string table = Lines(
            "| Name  | Qty |",
            "| ----- | --- |",
            "| Pens  | 12  |",
            "| Paper | 500 |");

        Format(table).ShouldBe(table);
    }

    [Fact]
    public void Alignment_colons_are_kept_and_cells_are_placed_by_them()
    {
        string table = Lines(
            "| L | C | R | N |",
            "|:--|:-:|--:|---|",
            "| x | y | z | w |");

        Format(table).ShouldBe(Lines(
            "| L   |  C  |   R | N   |",
            "| :-- | :-: | --: | --- |",
            "| x   |  y  |   z | w   |"));
    }

    [Fact]
    public void A_centered_cell_with_odd_slack_leans_left()
    {
        string table = Lines(
            "| Title |",
            "| :---: |",
            "| ab |");

        Format(table).ShouldBe(Lines(
            "| Title |",
            "| :---: |",
            "|  ab   |"));
    }

    [Fact]
    public void A_pipe_inside_a_code_span_belongs_to_the_cell()
    {
        string table = Lines(
            "| Name | Code |",
            "| --- | --- |",
            "| x | `a|b` |");

        Format(table).ShouldBe(Lines(
            "| Name | Code  |",
            "| ---- | ----- |",
            "| x    | `a|b` |"));
    }

    [Fact]
    public void A_code_span_opened_by_a_double_backtick_holds_a_single_backtick()
    {
        string table = Lines(
            "| A | B |",
            "| --- | --- |",
            "| `` a ` | b `` | c |");

        Format(table).ShouldBe(Lines(
            "| A             | B   |",
            "| ------------- | --- |",
            "| `` a ` | b `` | c   |"));
    }

    [Fact]
    public void An_escaped_pipe_belongs_to_the_cell()
    {
        string table = Lines(
            "| A | B |",
            "| --- | --- |",
            "| a\\|b | c |");

        Format(table).ShouldBe(Lines(
            "| A    | B   |",
            "| ---- | --- |",
            "| a\\|b | c   |"));
    }

    [Fact]
    public void A_backslash_inside_a_code_span_does_not_escape_the_closing_backtick()
    {
        string table = Lines(
            "| Path | Note |",
            "| --- | --- |",
            "| `C:\\` | root |");

        Format(table).ShouldBe(Lines(
            "| Path  | Note |",
            "| ----- | ---- |",
            "| `C:\\` | root |"));
    }

    [Fact]
    public void An_unclosed_backtick_is_literal_and_the_pipe_after_it_still_splits()
    {
        string table = Lines(
            "| `a | b |",
            "| --- | --- |");

        Format(table).ShouldBe(Lines(
            "| `a  | b   |",
            "| --- | --- |"));
    }

    [Fact]
    public void The_indent_of_the_header_is_given_to_every_row()
    {
        string table = Lines(
            "  | a | b |",
            "  | --- | --- |",
            "  | 1 | 2 |");

        Format(table).ShouldBe(Lines(
            "  | a   | b   |",
            "  | --- | --- |",
            "  | 1   | 2   |"));
    }

    [Fact]
    public void A_row_with_more_cells_than_the_header_widens_the_table()
    {
        // Marqora's renderer gives the table as many columns as its widest row, so the extra
        // cell is a column on screen and the header gains an empty cell to match.
        string table = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 | 3 |");

        Format(table).ShouldBe(Lines(
            "| a   | b   |     |",
            "| --- | --- | --- |",
            "| 1   | 2   | 3   |"));
    }

    [Fact]
    public void A_short_row_is_filled_with_empty_cells()
    {
        string table = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 |");

        Format(table).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   |     |"));
    }

    [Fact]
    public void A_header_wider_than_its_divider_gets_a_plain_divider_cell()
    {
        string table = Lines(
            "| a | b | c |",
            "| :-: | --- |",
            "| 1 | 2 | 3 |");

        Format(table).ShouldBe(Lines(
            "|  a  | b   | c   |",
            "| :-: | --- | --- |",
            "|  1  | 2   | 3   |"));
    }

    [Fact]
    public void A_divider_without_outer_pipes_is_still_read()
    {
        string table = Lines(
            "| a | b |",
            "--- | ---",
            "| 1 | 2 |");

        Format(table).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |"));
    }

    [Fact]
    public void Wide_characters_are_measured_in_columns()
    {
        string table = Lines(
            "| 日本 | x |",
            "| --- | --- |",
            "| ab | y |");

        Format(table).ShouldBe(Lines(
            "| 日本 | x   |",
            "| ---- | --- |",
            "| ab   | y   |"));
    }

    [Fact]
    public void Empty_cells_are_padded_to_the_column()
    {
        string table = Lines(
            "| Name | Notes |",
            "| --- | --- |",
            "| Paper |  |");

        Format(table).ShouldBe(Lines(
            "| Name  | Notes |",
            "| ----- | ----- |",
            "| Paper |       |"));
    }

    [Fact]
    public void The_table_ends_at_a_blank_line()
    {
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 |",
            "",
            "| not | a table |");

        Format(doc).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |",
            "",
            "| not | a table |"));
    }

    [Fact]
    public void A_line_of_text_straight_after_the_last_row_makes_it_a_paragraph_left_alone()
    {
        // Marqora's renderer reads this whole block as one paragraph, not a table.
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 |",
            "lazy line");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_heading_straight_after_the_last_row_ends_the_table()
    {
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "## Next");

        Format(doc).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "## Next"));
    }

    [Fact]
    public void Two_tables_are_aligned_separately()
    {
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "",
            "| long header | c |",
            "| --- | --- |");

        Format(doc).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "",
            "| long header | c   |",
            "| ----------- | --- |"));
    }

    [Fact]
    public void A_pipe_row_without_a_divider_under_it_is_not_a_table()
    {
        string doc = Lines(
            "| a | b |",
            "| 1 | 2 |");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_table_without_outer_pipes_is_aligned_and_given_them()
    {
        string doc = Lines(
            "a | b",
            "--- | ---",
            "1 | 2");

        Format(doc).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |"));
    }

    [Fact]
    public void A_table_inside_a_quote_is_aligned_behind_its_markers()
    {
        string doc = Lines(
            "> | a | b |",
            "> | --- | --- |",
            "> | 1 | 2 |");

        Format(doc).ShouldBe(Lines(
            "> | a   | b   |",
            "> | --- | --- |",
            "> | 1   | 2   |"));
    }

    [Fact]
    public void A_table_inside_a_quoted_code_fence_is_left_alone()
    {
        string doc = Lines(
            "> ```",
            "> | a | b |",
            "> | --- | --- |",
            "> ```");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_one_column_block_without_pipes_is_a_heading_not_a_table()
    {
        string doc = Lines(
            "One",
            "---",
            "a");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_table_in_an_html_block_is_left_alone()
    {
        string doc = Lines(
            "<div>",
            "| a | b |",
            "| --- | --- |",
            "</div>");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void An_indented_code_block_shaped_like_a_table_is_left_alone()
    {
        string doc = Lines(
            "Text",
            "",
            "    | a | b |",
            "    | --- | --- |");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_table_inside_a_code_fence_is_left_alone()
    {
        string doc = Lines(
            "```",
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 |",
            "```");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void A_table_inside_a_tilde_fence_is_left_alone()
    {
        string doc = Lines(
            "~~~markdown",
            "| a | b |",
            "| --- | --- |",
            "~~~");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void Front_matter_with_pipes_is_left_alone()
    {
        string doc = Lines(
            "---",
            "| a | b |",
            "| --- | --- |",
            "---",
            "",
            "Text");

        Format(doc).ShouldBe(doc);
    }

    [Fact]
    public void Format_selection_aligns_a_table_inside_the_range_only()
    {
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "",
            "| c | d |",
            "| --- | --- |");

        FormatLines(doc, 3, 4).ShouldBe(Lines(
            "| a | b |",
            "| --- | --- |",
            "",
            "| c   | d   |",
            "| --- | --- |"));
    }

    [Fact]
    public void Format_selection_leaves_a_table_alone_when_the_range_covers_part_of_it()
    {
        // Aligning only the rows inside the range would leave the rest out of line with them.
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 |",
            "| long cell | 3 |");

        FormatLines(doc, 0, 2).ShouldBe(doc);
    }

    [Fact]
    public void Format_selection_starting_below_the_header_leaves_the_table_alone()
    {
        string doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "| 1 | 2 |");

        FormatLines(doc, 1, 2).ShouldBe(doc);
    }

    [Fact]
    public void Formatting_twice_changes_nothing_the_second_time()
    {
        string table = Lines(
            "| Name | Qty | Notes |",
            "| --- | :-: | ---: |",
            "| Pens | 12 | blue only |",
            "| Paper | 500 | |",
            "| `a|b` | 日本 | x\\|y |");

        string once = Format(table);

        Format(once).ShouldBe(once);
    }
}
