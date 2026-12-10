// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;
using static PaulTechGuy.MQ.Editing.Tests.MarkedText;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// The table commands: what each does to the table, where it leaves the caret, and - for Align,
/// which runs while someone types - that its edits never touch a cell's text.
/// </summary>
public sealed class TableEditsTests
{
    private const string Ragged = "| Name | Qty |\n| --- | :-: |\n| Pens | 12 |\n| Paper | 500 |";

    private const string Lined = "| Name  | Qty |\n| ----- | :-: |\n| Pens  | 12  |\n| Paper | 500 |";

    private static string Run(string marked, TableCommand command) => Edits.RunTable(Marked(marked), command);

    private static string? Refusal(string marked, TableCommand command) => Edits.Table(Marked(marked), command).Refusal;

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    // Shouldly cannot print a TextRange: its Ordered property is another TextRange, without end.
    private static string Show(TextRange? range) => range is not { } r
        ? "none"
        : r.IsEmpty ? $"{r.Start.Line}:{r.Start.Column}" : $"{r.Start.Line}:{r.Start.Column}-{r.End.Line}:{r.End.Column}";

    [Fact]
    public void Align_lines_up_the_table_the_caret_is_in()
    {
        Run("| Name | Qty |\n| --- | :-: |\n| Pens¦ | 12 |\n| Paper | 500 |", TableCommand.Align).ShouldBe(Lined);
    }

    [Fact]
    public void Align_of_an_aligned_table_does_nothing()
    {
        EditResult result = Edits.Table(Marked("| Name  | Qty |\n| ----- | :-: |\n| Pens¦  | 12  |\n| Paper | 500 |"), TableCommand.Align);

        result.IsEmpty.ShouldBeTrue();
        result.Refusal.ShouldBeNull();
    }

    [Fact]
    public void Align_returns_no_selection_and_never_edits_inside_a_cells_text()
    {
        EditContext context = Marked("| Name | Qty |\n| --- | :-: |\n| «Pens» | 12 |\n| Paper | 500 |");
        EditResult result = Edits.Table(context, TableCommand.Align);

        result.Selection.ShouldBeNull();
        result.Edits.ShouldNotBeEmpty();

        foreach (TextEdit edit in result.Edits.Where(e => e.Range.Start.Line != 1))
        {
            edit.Text.Trim().ShouldBeEmpty("Align writes only spaces, but for the divider.");
        }

        // No edit on the caret's row reaches into "Pens", columns 2 to 6.
        foreach (TextEdit edit in result.Edits.Where(e => e.Range.Start.Line == 2))
        {
            (edit.Range.End.Column <= 2 || edit.Range.Start.Column >= 6).ShouldBeTrue();
        }
    }

    [Fact]
    public void Align_on_a_line_below_the_table_aligns_the_table_named()
    {
        string doc = Ragged + "\n\n¦";

        Edits.RunTable(Marked(doc), TableCommand.Align, tableLine: 3).ShouldBe(Lined + "\n\n");
    }

    [Fact]
    public void A_caret_outside_a_table_is_refused_with_the_reason()
    {
        Refusal("Just text¦", TableCommand.InsertRowBelow).ShouldBe("The caret is not in a table.");
    }

    [Fact]
    public void A_table_in_a_code_fence_is_not_a_table()
    {
        Refusal("```\n| a | b |\n| --- | --- |\n| 1¦ | 2 |\n```", TableCommand.Align).ShouldBe("The caret is not in a table.");
    }

    [Fact]
    public void Insert_row_below_adds_an_empty_row_and_puts_the_caret_in_it()
    {
        EditContext context = Marked("| Name | Qty |\n| --- | :-: |\n| Pens | 1¦2 |\n| Paper | 500 |");

        Edits.RunTable(context, TableCommand.InsertRowBelow).ShouldBe(Lines(
            "| Name  | Qty |",
            "| ----- | :-: |",
            "| Pens  | 12  |",
            "|       |     |",
            "| Paper | 500 |"));

        Show(Edits.Table(context, TableCommand.InsertRowBelow).Selection).ShouldBe("3:10");
    }

    [Fact]
    public void Insert_row_below_the_header_makes_the_first_body_row()
    {
        Run("| Na¦me | Qty |\n| --- | --- |\n| Pens | 12 |", TableCommand.InsertRowBelow).ShouldBe(Lines(
            "| Name | Qty |",
            "| ---- | --- |",
            "|      |     |",
            "| Pens | 12  |"));
    }

    [Fact]
    public void Insert_row_below_the_last_row_adds_to_the_end()
    {
        Run("| a | b |\n| --- | --- |\n| 1 | 2¦ |\n\nAfter", TableCommand.InsertRowBelow).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |",
            "|     |     |",
            "",
            "After"));
    }

    [Fact]
    public void Insert_row_above_the_header_is_refused()
    {
        Refusal("| a¦ | b |\n| --- | --- |", TableCommand.InsertRowAbove).ShouldBe("The header row stays at the top of the table.");
    }

    [Fact]
    public void Insert_row_above_a_body_row()
    {
        Run("| a | b |\n| --- | --- |\n| 1¦ | 2 |", TableCommand.InsertRowAbove).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "|     |     |",
            "| 1   | 2   |"));
    }

    [Fact]
    public void Delete_row_takes_the_line_out()
    {
        Run("| a | b |\n| --- | --- |\n| 1¦ | 2 |\n| 3 | 4 |", TableCommand.DeleteRow).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 3   | 4   |"));
    }

    [Fact]
    public void Deleting_the_last_row_leaves_the_caret_on_the_row_above()
    {
        EditContext context = Marked("| a | b |\n| --- | --- |\n| 1 | 2 |\n| 3¦ | 4 |");

        Edits.RunTable(context, TableCommand.DeleteRow).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |"));

        Edits.SelectedAfterTable(context, TableCommand.DeleteRow).ShouldBe("1");
    }

    [Fact]
    public void Deleting_the_header_is_refused()
    {
        Refusal("| a¦ | b |\n| --- | --- |\n| 1 | 2 |", TableCommand.DeleteRow).ShouldBe("A table keeps its header row.");
    }

    [Fact]
    public void Move_row_down_and_up()
    {
        Run("| a | b |\n| --- | --- |\n| 1¦ | 2 |\n| 3 | 4 |", TableCommand.MoveRowDown).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 3   | 4   |",
            "| 1   | 2   |"));

        Run("| a | b |\n| --- | --- |\n| 1 | 2 |\n| 3¦ | 4 |", TableCommand.MoveRowUp).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 3   | 4   |",
            "| 1   | 2   |"));
    }

    [Fact]
    public void A_row_never_moves_above_the_divider_or_past_the_end()
    {
        Refusal("| a | b |\n| --- | --- |\n| 1¦ | 2 |", TableCommand.MoveRowUp).ShouldBe("The row is already the first under the header.");
        Refusal("| a | b |\n| --- | --- |\n| 1¦ | 2 |", TableCommand.MoveRowDown).ShouldBe("The row is already the last in the table.");
        Refusal("| a¦ | b |\n| --- | --- |\n| 1 | 2 |", TableCommand.MoveRowDown).ShouldBe("The header row stays at the top of the table.");
    }

    [Fact]
    public void Insert_column_left_and_right_of_the_caret()
    {
        Run("| a | b¦ |\n| --- | --: |\n| 1 | 2 |", TableCommand.InsertColumnLeft).ShouldBe(Lines(
            "| a   |     |   b |",
            "| --- | --- | --: |",
            "| 1   |     |   2 |"));

        Run("| a¦ | b |\n| --- | --: |\n| 1 | 2 |", TableCommand.InsertColumnRight).ShouldBe(Lines(
            "| a   |     |   b |",
            "| --- | --- | --: |",
            "| 1   |     |   2 |"));
    }

    [Fact]
    public void The_caret_lands_in_the_new_column()
    {
        EditResult result = Edits.Table(Marked("| a¦ | b |\n| --- | --- |"), TableCommand.InsertColumnRight);

        Show(result.Selection).ShouldBe("0:8");
    }

    [Fact]
    public void Delete_column_takes_the_column_and_its_alignment()
    {
        Run("| a | b¦ | c |\n| :-- | --: | :-: |\n| 1 | 2 | 3 |", TableCommand.DeleteColumn).ShouldBe(Lines(
            "| a   |  c  |",
            "| :-- | :-: |",
            "| 1   |  3  |"));
    }

    [Fact]
    public void The_last_column_cannot_be_deleted()
    {
        Refusal("| a¦ |\n| --- |", TableCommand.DeleteColumn).ShouldBe("A table keeps at least one column.");
    }

    [Fact]
    public void Move_column_carries_its_alignment()
    {
        Run("| a | b¦ |\n| --- | :-: |\n| 1 | 2 |", TableCommand.MoveColumnLeft).ShouldBe(Lines(
            "|  b  | a   |",
            "| :-: | --- |",
            "|  2  | 1   |"));
    }

    [Fact]
    public void A_column_never_moves_past_either_edge()
    {
        Refusal("| a¦ | b |\n| --- | --- |", TableCommand.MoveColumnLeft).ShouldBe("The column is already the first.");
        Refusal("| a | b¦ |\n| --- | --- |", TableCommand.MoveColumnRight).ShouldBe("The column is already the last.");
    }

    [Fact]
    public void Column_alignment_rewrites_the_colons()
    {
        Run("| Name | Qty¦ |\n| --- | --- |\n| Pens | 12 |", TableCommand.AlignColumnRight).ShouldBe(Lines(
            "| Name | Qty |",
            "| ---- | --: |",
            "| Pens |  12 |"));

        Run("| Name | Qty¦ |\n| --- | :-: |\n| Pens | 12 |", TableCommand.AlignColumnNone).ShouldBe(Lines(
            "| Name | Qty |",
            "| ---- | --- |",
            "| Pens | 12  |"));
    }

    [Fact]
    public void Sort_puts_numbers_in_numeric_order_and_empty_cells_last()
    {
        string doc = "| Name | Qty¦ |\n| --- | --- |\n| a | 100 |\n| b |  |\n| c | 9 |\n| d | 20 |";

        Run(doc, TableCommand.SortAscending).ShouldBe(Lines(
            "| Name | Qty |",
            "| ---- | --- |",
            "| c    | 9   |",
            "| d    | 20  |",
            "| a    | 100 |",
            "| b    |     |"));

        Run(doc, TableCommand.SortDescending).ShouldBe(Lines(
            "| Name | Qty |",
            "| ---- | --- |",
            "| a    | 100 |",
            "| d    | 20  |",
            "| c    | 9   |",
            "| b    |     |"));
    }

    [Fact]
    public void Sort_orders_text_ignoring_case_and_keeps_ties_in_order()
    {
        Run("| Name¦ | n |\n| --- | --- |\n| pear | 1 |\n| Apple | 2 |\n| apple | 3 |", TableCommand.SortAscending).ShouldBe(Lines(
            "| Name  | n   |",
            "| ----- | --- |",
            "| Apple | 2   |",
            "| apple | 3   |",
            "| pear  | 1   |"));
    }

    [Fact]
    public void A_table_of_one_body_row_has_nothing_to_sort()
    {
        Refusal("| a¦ |\n| --- |\n| 1 |", TableCommand.SortAscending).ShouldBe("The table has fewer than two rows to sort.");
    }

    [Fact]
    public void A_quoted_table_keeps_its_markers()
    {
        Run("> | a | b |\n> | --- | --- |\n> | 1¦ | 2 |", TableCommand.InsertRowBelow).ShouldBe(Lines(
            "> | a   | b   |",
            "> | --- | --- |",
            "> | 1   | 2   |",
            "> |     |     |"));
    }

    [Fact]
    public void A_table_in_a_list_keeps_its_indent()
    {
        Run("- item\n\n  | a | b |\n  | --- | --- |\n  | 1¦ | 2 |", TableCommand.DeleteColumn).ShouldBe(Lines(
            "- item",
            "",
            "  | b   |",
            "  | --- |",
            "  | 2   |"));
    }

    [Fact]
    public void Wide_characters_are_padded_by_columns()
    {
        Run("| 日本 | x |\n| --- | --- |\n| a¦ | y |", TableCommand.Align).ShouldBe(Lines(
            "| 日本 | x   |",
            "| ---- | --- |",
            "| a    | y   |"));
    }

    [Fact]
    public void A_ragged_row_and_missing_outer_pipes_are_mended()
    {
        Run("a | b\n--- | ---\n1¦ |\n3 | 4 | 5", TableCommand.Align).ShouldBe(Lines(
            "| a   | b   |     |",
            "| --- | --- | --- |",
            "| 1   |     |     |",
            "| 3   | 4   | 5   |"));
    }

    [Fact]
    public void Trailing_space_after_the_last_pipe_goes()
    {
        Run("| a | b |   \n| --- | --- |\n| 1¦ | 2 |", TableCommand.Align).ShouldBe(Lines(
            "| a   | b   |",
            "| --- | --- |",
            "| 1   | 2   |"));
    }

    [Fact]
    public void A_cell_with_a_code_span_pipe_stays_one_cell()
    {
        Run("| a | b |\n| --- | --- |\n| `x|y`¦ | 2 |", TableCommand.Align).ShouldBe(Lines(
            "| a     | b   |",
            "| ----- | --- |",
            "| `x|y` | 2   |"));
    }
}
