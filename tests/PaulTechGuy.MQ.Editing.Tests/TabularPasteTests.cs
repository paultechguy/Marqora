// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>Cells copied from a spreadsheet, as the clipboard's text holds them, turned into a table.</summary>
public sealed class TabularPasteTests
{
    private static string Lines(params string[] lines) => string.Join("\n", lines);

    [Fact]
    public void Tab_separated_rows_become_a_lined_up_table_with_the_first_row_as_header()
    {
        TabularPaste.ToMarkdown("Name\tQty\r\nPens\t12\r\nPaper\t500\r\n", requireGrid: true).ShouldBe(Lines(
            "| Name  | Qty |",
            "| ----- | --- |",
            "| Pens  | 12  |",
            "| Paper | 500 |"));
    }

    [Fact]
    public void A_quoted_cell_keeps_its_line_break_as_br_and_its_doubled_quotes_as_one()
    {
        TabularPaste.ToMarkdown("Item\tNote\n\"two\nlines\"\t\"say \"\"hi\"\"\"\n", requireGrid: true).ShouldBe(Lines(
            "| Item         | Note     |",
            "| ------------ | -------- |",
            "| two<br>lines | say \"hi\" |"));
    }

    [Fact]
    public void A_quote_inside_an_unquoted_cell_is_text()
    {
        TabularPaste.ToMarkdown("Size\tKind\n5\" long\tpipe\n", requireGrid: true).ShouldBe(Lines(
            "| Size    | Kind |",
            "| ------- | ---- |",
            "| 5\" long | pipe |"));
    }

    [Fact]
    public void A_pipe_in_a_cell_is_escaped()
    {
        TabularPaste.ToMarkdown("A\tB\na|b\tc\n", requireGrid: true).ShouldBe(Lines(
            "| A    | B   |",
            "| ---- | --- |",
            "| a\\|b | c   |"));
    }

    [Fact]
    public void Empty_cells_stay_empty()
    {
        TabularPaste.ToMarkdown("A\tB\tC\n1\t\t3\n", requireGrid: true).ShouldBe(Lines(
            "| A   | B   | C   |",
            "| --- | --- | --- |",
            "| 1   |     | 3   |"));
    }

    [Theory]
    [InlineData("one line of prose")]
    [InlineData("a line\twith a tab")]
    [InlineData("two\nlines")]
    [InlineData("A\tB\n1\t2\t3")]
    [InlineData("")]
    public void An_ordinary_paste_is_not_a_grid(string text)
    {
        TabularPaste.Read(text, requireGrid: true).ShouldBeNull();
    }

    [Fact]
    public void Paste_as_table_takes_a_single_column_when_asked_for()
    {
        TabularPaste.ToMarkdown("Fruit\nApple\nPear\n", requireGrid: false).ShouldBe(Lines(
            "| Fruit |",
            "| ----- |",
            "| Apple |",
            "| Pear  |"));
    }
}
