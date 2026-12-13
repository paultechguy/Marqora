// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>Convert to Table: what it replaces, and what it writes there.</summary>
public sealed class ConvertToTableTests
{
    private static readonly MarkdownEditor Editor = new();

    private static readonly ConvertToTableOptions Csv = new(TableSeparator.Comma);

    private static EditContext At(string[] lines, int line, int column = 0) =>
        new(lines, 0, new TextRange(new TextPosition(line, column), new TextPosition(line, column)));

    private static EditContext Selecting(string[] lines, int from, int to, int toColumn) =>
        new(lines, 0, new TextRange(new TextPosition(from, 0), new TextPosition(to, toColumn)));

    /// <summary>The document after converting at <paramref name="context"/>, as lines.</summary>
    private static string[] Convert(EditContext context, ConvertToTableOptions? options = null)
    {
        TableSource source = Editor.FindTableSource(context);

        source.Refusal.ShouldBeNull();

        EditResult result = Editor.ConvertToTable(context, source, options ?? Csv);

        result.Refusal.ShouldBeNull();

        return Apply(context.Lines, result.Edits.ShouldHaveSingleItem());
    }

    private static string[] Apply(IReadOnlyList<string> lines, TextEdit edit)
    {
        string before = string.Join("\n", lines.Take(edit.Range.Start.Line)) + (edit.Range.Start.Line > 0 ? "\n" : string.Empty);
        string after = edit.Range.End.Line + 1 < lines.Count ? "\n" + string.Join("\n", lines.Skip(edit.Range.End.Line + 1)) : string.Empty;

        return (before + edit.Text + after).Split('\n');
    }

    [Fact]
    public void The_paragraph_at_the_caret_becomes_a_table_and_the_first_header_cell_is_selected()
    {
        string[] lines = ["# Stock", "", "name,qty", "pens,12", "ink,3", "", "After."];
        EditContext context = At(lines, 3, 2);
        EditResult result = Editor.ConvertToTable(context, Editor.FindTableSource(context), Csv);

        Apply(lines, result.Edits[0]).ShouldBe([
            "# Stock",
            "",
            "| name | qty |",
            "| ---- | --: |",
            "| pens |  12 |",
            "| ink  |   3 |",
            "",
            "After.",
        ]);

        result.Selection.ShouldBe(new TextRange(new TextPosition(2, 2), new TextPosition(2, 6)));
    }

    [Fact]
    public void The_block_stops_at_a_heading_with_no_blank_line_between()
    {
        Convert(At(["# Title", "a,b", "1,2", "## Next"], 1)).ShouldBe([
            "# Title",
            "|   a |   b |",
            "| --: | --: |",
            "|   1 |   2 |",
            "## Next",
        ]);
    }

    [Fact]
    public void A_selection_converts_its_lines_and_a_following_paragraph_gets_a_blank_line()
    {
        string[] lines = ["a,b", "1,2", "Not part of it."];

        Convert(Selecting(lines, 0, 1, 3)).ShouldBe([
            "|   a |   b |",
            "| --: | --: |",
            "|   1 |   2 |",
            "",
            "Not part of it.",
        ]);
    }

    [Fact]
    public void A_selection_ending_at_the_start_of_a_line_leaves_that_line_out()
    {
        string[] lines = ["a,b", "1,2", "", "x,y"];

        Convert(Selecting(lines, 0, 2, 0))[^1].ShouldBe("x,y");
    }

    [Fact]
    public void Lines_in_a_quote_stay_in_the_quote()
    {
        Convert(At(["> a,b", "> 1,2"], 0)).ShouldBe([
            "> |   a |   b |",
            "> | --: | --: |",
            "> |   1 |   2 |",
        ]);
    }

    [Fact]
    public void A_list_of_one_kind_becomes_the_table_with_its_markers_removed()
    {
        TableSource source = Editor.FindTableSource(At(["- name,qty", "- pens,12", "- ink,3"], 1));

        source.Notes.ShouldContain("List markers removed");
        source.Text.ShouldBe("name,qty\npens,12\nink,3");
    }

    [Fact]
    public void A_loose_list_is_one_list()
    {
        TableSource source = Editor.FindTableSource(At(["- a,b", "", "- 1,2", "", "- 3,4"], 0));

        (source.FirstLine, source.LastLine).ShouldBe((0, 4));
    }

    [Fact]
    public void Lines_under_a_list_item_keep_its_marker_and_content_indent()
    {
        Convert(At(["- a,b", "  1,2"], 0)).ShouldBe([
            "- |   a |   b |",
            "  | --: | --: |",
            "  |   1 |   2 |",
        ]);
    }

    [Fact]
    public void A_continuation_paragraph_inside_a_list_item_stays_inside_it()
    {
        Convert(At(["- Item", "", "  a,b", "  1,2"], 2)).ShouldBe([
            "- Item",
            "",
            "  |   a |   b |",
            "  | --: | --: |",
            "  |   1 |   2 |",
        ]);
    }

    [Fact]
    public void A_csv_fence_converts_whole_and_names_its_separator()
    {
        string[] lines = ["Before", "", "```csv", "a;b", "1;2", "```", "", "After"];
        TableSource source = Editor.FindTableSource(At(lines, 3));

        source.Hint.ShouldBe(',');
        (source.FirstLine, source.LastLine).ShouldBe((2, 5));

        Convert(At(lines, 3), new ConvertToTableOptions(TableSeparator.Semicolon)).ShouldBe([
            "Before",
            "",
            "|   a |   b |",
            "| --: | --: |",
            "|   1 |   2 |",
            "",
            "After",
        ]);
    }

    [Theory]
    [InlineData("tsv", '\t')]
    [InlineData("PSV", '|')]
    public void A_fence_tag_names_the_separator(string tag, char separator)
    {
        Editor.FindTableSource(At(["~~~" + tag + " extra words", "x", "~~~"], 1)).Hint.ShouldBe(separator);
    }

    [Fact]
    public void Any_other_fence_is_refused()
    {
        Editor.FindTableSource(At(["```python", "a,b", "```"], 1)).Refusal
            .ShouldBe("Tag the code block csv to convert it, or move the lines out of it");
    }

    [Fact]
    public void A_blank_line_at_the_caret_is_refused()
    {
        Editor.FindTableSource(At(["a,b", "", "c,d"], 1)).Refusal.ShouldBe("Put the caret in the lines to convert");
    }

    [Fact]
    public void A_table_at_the_caret_is_refused()
    {
        Editor.FindTableSource(At(["| a |", "| - |", "| 1 |"], 2)).Refusal.ShouldBe("The caret is already in a table");
    }

    [Fact]
    public void Lines_that_moved_while_the_dialog_was_open_are_found_again()
    {
        string[] before = ["a,b", "1,2"];
        TableSource source = Editor.FindTableSource(At(before, 0));
        string[] after = ["New line", "", "a,b", "1,2"];

        EditResult result = Editor.ConvertToTable(At(after, 0), source, Csv);

        result.Edits.ShouldHaveSingleItem().Range.Start.Line.ShouldBe(2);
    }

    [Fact]
    public void Lines_that_changed_while_the_dialog_was_open_are_refused()
    {
        TableSource source = Editor.FindTableSource(At(["a,b", "1,2"], 0));

        Editor.ConvertToTable(At(["a,b", "1,3"], 0), source, Csv).Refusal
            .ShouldBe("Convert to Table did nothing: those lines changed while the dialog was open");
    }

    // ------------------------------------------------------------------ the table itself

    [Fact]
    public void Without_a_header_row_the_columns_are_numbered()
    {
        TableFromDelimited.Build("a,b\n1,2", Csv with { FirstRowIsHeader = false, AlignNumbers = false }).Lines.ShouldBe([
            "| Column 1 | Column 2 |",
            "| -------- | -------- |",
            "| a        | b        |",
            "| 1        | 2        |",
        ]);
    }

    [Fact]
    public void An_empty_trailing_column_is_dropped_and_said()
    {
        TableConversion table = TableFromDelimited.Build("a,b,\n1,2,", Csv);

        table.Columns.ShouldBe(2);
        table.Notes.ShouldContain("Empty last column dropped");
    }

    [Fact]
    public void Short_rows_are_padded_with_empty_cells()
    {
        TableFromDelimited.Build("a,b,c\n1", Csv with { AlignNumbers = false }).Lines[^1].ShouldBe("| 1   |     |     |");
    }

    [Theory]
    [InlineData("1,234.50", true)]
    [InlineData("1.234,50", true)]
    [InlineData("1 234", true)]
    [InlineData("(12)", true)]
    [InlineData("-5%", true)]
    [InlineData("$3", true)]
    [InlineData("€ 3,50", true)]
    [InlineData("02134", true)]
    [InlineData("1.2.3", false)]
    [InlineData("2026-12-12", false)]
    [InlineData("1,23,456", false)]
    [InlineData("1,234.567.890", false)]
    [InlineData("abc", false)]
    public void Number_shapes_are_recognized_without_a_culture(string value, bool number)
    {
        TableFromDelimited.IsNumber(value).ShouldBe(number);
    }

    [Fact]
    public void A_text_column_is_not_right_aligned_because_one_cell_is_a_number()
    {
        TableFromDelimited.Build("a\nx\n1", Csv).Lines[1].ShouldBe("| --- |");
    }
}
