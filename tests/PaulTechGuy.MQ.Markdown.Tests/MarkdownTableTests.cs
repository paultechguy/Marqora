// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Markdown.Tests;

/// <summary>
/// The table model's own reading: where a row's cells are, and which table a line belongs to.
/// What counts as a table at all is held against Markdig in the rendering tests.
/// </summary>
public sealed class MarkdownTableTests
{
    private static string[] Lines(params string[] lines) => lines;

    [Fact]
    public void A_row_gives_each_cell_its_stretch_and_its_trimmed_text()
    {
        TableRow row = MarkdownTable.ReadRow("| ab |  c |")!;

        row.HasLeadingPipe.ShouldBeTrue();
        row.HasTrailingPipe.ShouldBeTrue();
        row.Pipes.ShouldBe([0, 5, 10]);
        row.Cells.Count.ShouldBe(2);
        row.Cells[0].ShouldBe(new TableCell(1, 5, 2, 4, "ab"));
        row.Cells[1].ShouldBe(new TableCell(6, 10, 8, 9, "c"));
    }

    [Fact]
    public void A_row_without_outer_pipes_starts_and_ends_with_its_content()
    {
        TableRow row = MarkdownTable.ReadRow("a | b")!;

        row.HasLeadingPipe.ShouldBeFalse();
        row.HasTrailingPipe.ShouldBeFalse();
        row.Cells.Select(c => c.Text).ShouldBe(["a", "b"]);
        row.Cells[0].Start.ShouldBe(0);
        row.Cells[1].End.ShouldBe(5);
    }

    [Fact]
    public void A_quoted_row_carries_its_markers_in_the_prefix()
    {
        TableRow row = MarkdownTable.ReadRow("> > | a |")!;

        row.Prefix.ShouldBe("> > ");
        row.Depth.ShouldBe(2);
        row.Cells.Single().Text.ShouldBe("a");
    }

    [Fact]
    public void A_line_whose_only_pipes_are_escaped_or_in_code_is_not_a_row()
    {
        MarkdownTable.ReadRow("a \\| b").ShouldBeNull();
        MarkdownTable.ReadRow("run `a | b` now").ShouldBeNull();
    }

    [Fact]
    public void A_lone_pipe_is_a_row_of_one_empty_cell()
    {
        TableRow row = MarkdownTable.ReadRow("|")!;

        row.Cells.Single().Text.ShouldBe(string.Empty);
    }

    [Theory]
    [InlineData("---", true)]
    [InlineData(":-", true)]
    [InlineData(":-:", true)]
    [InlineData("--:", true)]
    [InlineData("- -", false)]
    [InlineData(":", false)]
    [InlineData("", false)]
    [InlineData("-:-", false)]
    public void A_divider_cell_is_dashes_with_optional_end_colons(string cell, bool divider)
    {
        MarkdownTable.IsDividerCell(cell).ShouldBe(divider);
    }

    [Fact]
    public void Every_line_of_a_table_finds_the_same_table()
    {
        string[] doc = Lines(
            "Text",
            "",
            "| a | b |",
            "| :-- | --: |",
            "| 1 | 2 |",
            "| 3 | 4 |",
            "",
            "After");

        MarkdownTable.At(doc, 0).ShouldBeNull();
        MarkdownTable.At(doc, 1).ShouldBeNull();

        for (int line = 2; line <= 5; line++)
        {
            MarkdownTable table = MarkdownTable.At(doc, line)!;

            table.HeaderLine.ShouldBe(2);
            table.DividerLine.ShouldBe(3);
            table.LastLine.ShouldBe(5);
            table.Alignments.ShouldBe([TableAlignment.Left, TableAlignment.Right]);
            table.ColumnCount.ShouldBe(2);
        }

        MarkdownTable.At(doc, 6).ShouldBeNull();
    }

    [Fact]
    public void A_body_row_shaped_like_a_divider_is_a_body_row()
    {
        string[] doc = Lines(
            "| a | b |",
            "| --- | --- |",
            "| --- | --- |",
            "| 1 | 2 |");

        MarkdownTable table = MarkdownTable.At(doc, 3)!;

        table.HeaderLine.ShouldBe(0);
        table.Rows.Count.ShouldBe(4);
    }

    [Fact]
    public void Cells_past_the_divider_widen_the_column_count()
    {
        string[] doc = Lines(
            "| a |",
            "| --- |",
            "| 1 | 2 | 3 |");

        MarkdownTable.At(doc, 0)!.ColumnCount.ShouldBe(3);
    }

    [Fact]
    public void A_header_on_a_list_items_own_line_is_left_alone()
    {
        string[] doc = Lines(
            "- | a | b |",
            "  | --- | --- |");

        MarkdownTable.FindAll(doc).ShouldBeEmpty();
    }

    [Fact]
    public void A_quoted_fence_keeps_a_table_shape_inside_it_out()
    {
        string[] doc = Lines(
            "> ```",
            "> | a | b |",
            "> | --- | --- |",
            "> ```",
            "",
            "> | c | d |",
            "> | --- | --- |");

        MarkdownTable.FindAll(doc).Single().HeaderLine.ShouldBe(5);
    }

    [Fact]
    public void A_quoted_fence_closes_when_its_quote_does()
    {
        string[] doc = Lines(
            "> ```",
            "> code",
            "",
            "| a | b |",
            "| --- | --- |");

        MarkdownTable.FindAll(doc).Single().HeaderLine.ShouldBe(3);
    }

    [Fact]
    public void The_callers_lines_are_kept_out_too()
    {
        string[] doc = Lines(
            "| a | b |",
            "| --- | --- |");

        MarkdownTable.FindAll(doc, [true, false]).ShouldBeEmpty();
    }

    [Fact]
    public void Writing_pads_to_the_widest_row_and_fills_short_rows()
    {
        IReadOnlyList<string> lines = MarkdownTable.Write(
            "> ",
            [["Name", "Qty"], ["Paper", "500", "x"], ["Pens"]],
            [TableAlignment.None, TableAlignment.Right]);

        lines.ShouldBe([
            "> | Name  | Qty |     |",
            "> | ----- | --: | --- |",
            "> | Paper | 500 | x   |",
            "> | Pens  |     |     |",
        ]);
    }

    [Fact]
    public void Wide_characters_count_two_columns()
    {
        DisplayWidth.Of("日本").ShouldBe(4);
        DisplayWidth.Of("✅").ShouldBe(2);
        DisplayWidth.Of("abc").ShouldBe(3);
    }
}
