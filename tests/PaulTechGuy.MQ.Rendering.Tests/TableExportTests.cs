// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>Copy Table As: a pipe table out as CSV, tab-separated text, Markdown and HTML.</summary>
public sealed class TableExportTests
{
    private static string Doc(params string[] lines) => string.Join("\n", lines);

    private static TableData Table(string markdown, int line = 0) =>
        TableExport.ReadAt(markdown, line) ?? throw new InvalidOperationException("No table at that line.");

    private static string Copy(string markdown, TableCopyFormat format, TableCopyCellText cells = TableCopyCellText.Plain, bool guard = true) =>
        TableExport.Format(Table(markdown), new TableCopyOptions(format, cells, IncludeHtml: false, GuardFormulas: guard)).Text;

    private static readonly string Simple = Doc(
        "| Name | Qty |",
        "| ---- | --: |",
        "| Pens | 12  |",
        "| Ink, blue | 3 |");

    [Fact]
    public void Csv_quotes_a_cell_that_holds_the_separator_and_ends_rows_with_crlf()
    {
        Copy(Simple, TableCopyFormat.Csv).ShouldBe("Name,Qty\r\nPens,12\r\n\"Ink, blue\",3");
    }

    [Fact]
    public void Semicolon_csv_leaves_a_comma_alone()
    {
        Copy(Simple, TableCopyFormat.CsvSemicolon).ShouldBe("Name;Qty\r\nPens;12\r\nInk, blue;3");
    }

    [Fact]
    public void Tab_separated_text_has_tabs_between_cells()
    {
        Copy(Simple, TableCopyFormat.Tsv).ShouldBe("Name\tQty\r\nPens\t12\r\nInk, blue\t3");
    }

    [Fact]
    public void Markdown_is_the_table_lined_up_with_its_alignment_and_no_html()
    {
        TableCopy copy = TableExport.Format(Table(Simple), new TableCopyOptions(TableCopyFormat.Markdown));

        copy.Html.ShouldBeNull();
        copy.Text.ShouldBe(string.Join("\r\n",
            "| Name      | Qty |",
            "| --------- | --: |",
            "| Pens      |  12 |",
            "| Ink, blue |   3 |"));
    }

    [Fact]
    public void Markdown_keeps_the_cells_markup_and_escapes_as_written()
    {
        string doc = Doc("| A | B |", "| - | - |", "| **x** | `a|b` and a\\|b |");

        TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Markdown)).Text
            .ShouldContain("| **x** | `a|b` and a\\|b |");
    }

    [Fact]
    public void A_table_in_a_quote_copies_without_its_quote_markers()
    {
        string doc = Doc("> | A | B |", "> | - | - |", "> | 1 | 2 |");

        Copy(doc, TableCopyFormat.Csv).ShouldBe("A,B\r\n1,2");
        TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Markdown)).Text.ShouldStartWith("| A");
    }

    [Fact]
    public void Plain_cells_are_the_words_the_preview_shows()
    {
        string doc = Doc(
            "| A | B | C | D |",
            "| - | - | - | - |",
            "| **bold** _it_ | [site](https://x.test) | ![a dog](dog.png) | `code` &amp; more |");

        Copy(doc, TableCopyFormat.Tsv).Split("\r\n")[1].ShouldBe("bold it\tsite\ta dog\tcode & more");
    }

    [Fact]
    public void A_br_is_a_line_break_inside_the_cell_and_the_cell_is_quoted()
    {
        string doc = Doc("| A |", "| - |", "| one<br>two |");

        Copy(doc, TableCopyFormat.Csv).ShouldBe("A\r\n\"one\ntwo\"");
        Copy(doc, TableCopyFormat.Tsv).ShouldBe("A\r\n\"one\ntwo\"");
    }

    [Fact]
    public void Math_keeps_its_tex_and_an_autolink_keeps_its_address()
    {
        string doc = Doc("| A | B |", "| - | - |", "| $x^2$ | <https://x.test/a> |");

        Copy(doc, TableCopyFormat.Tsv).Split("\r\n")[1].ShouldBe("x^2\thttps://x.test/a");
    }

    [Fact]
    public void An_escaped_pipe_is_a_pipe_and_a_code_span_pipe_stays_in_its_cell()
    {
        string doc = Doc("| A | B |", "| - | - |", "| a\\|b | `c|d` |");

        Copy(doc, TableCopyFormat.Tsv).Split("\r\n")[1].ShouldBe("a|b\tc|d");
    }

    [Fact]
    public void A_reference_link_and_a_footnote_defined_below_the_table_resolve()
    {
        string doc = Doc(
            "| A | B |",
            "| - | - |",
            "| [the site][s] | note[^1] |",
            "",
            "[s]: https://x.test",
            "[^1]: The note.");

        Copy(doc, TableCopyFormat.Tsv).Split("\r\n")[1].ShouldBe("the site\tnote");
    }

    [Fact]
    public void Markdown_as_written_keeps_the_markup_but_undoes_the_tables_own_escapes()
    {
        string doc = Doc("| A | B |", "| - | - |", "| **x** a\\|b | one<br/>two |");

        Copy(doc, TableCopyFormat.Csv, TableCopyCellText.Markdown).Split("\r\n", 2)[1].ShouldBe("**x** a|b,\"one\ntwo\"");
    }

    [Fact]
    public void Short_rows_are_padded_to_the_widest()
    {
        string doc = Doc("| A | B | C |", "| - | - | - |", "| 1 |");

        Copy(doc, TableCopyFormat.Csv).ShouldBe("A,B,C\r\n1,,");
    }

    [Fact]
    public void Body_rows_can_be_narrowed_and_the_header_always_comes()
    {
        string doc = Doc("| A |", "| - |", "| 1 |", "| 2 |", "| 3 |", "| 4 |");
        TableCopy copy = TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Csv, FirstBodyRow: 1, LastBodyRow: 2));

        copy.Text.ShouldBe("A\r\n2\r\n3");
        copy.Rows.ShouldBe(2);
    }

    [Theory]
    [InlineData("=1+1", true)]
    [InlineData("+cmd", true)]
    [InlineData("-cmd", true)]
    [InlineData("@SUM(A1)", true)]
    [InlineData("\n=1", true)]
    [InlineData("＝1+1", true)]
    [InlineData("-5", false)]
    [InlineData("+3.2", false)]
    [InlineData("-1,5", false)]
    [InlineData("-5%", false)]
    [InlineData("-1 234,5", false)]
    [InlineData("-", false)]
    [InlineData("--", false)]
    [InlineData("- + -", false)]
    [InlineData("-Infinity", true)]
    [InlineData("hello", false)]
    [InlineData("", false)]
    public void The_guard_catches_what_a_spreadsheet_would_run(string value, bool runs)
    {
        TableExport.RunsAsFormula(value).ShouldBe(runs);
    }

    [Fact]
    public void A_guarded_cell_gets_an_apostrophe_in_text_and_is_counted()
    {
        string doc = Doc("| A | B |", "| - | - |", "| =1+1 | -5 |");
        TableCopy copy = TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Csv));

        copy.Text.ShouldBe("A,B\r\n'=1+1,-5");
        copy.Guarded.ShouldBe(1);
    }

    [Fact]
    public void With_the_guard_off_the_cell_is_copied_as_it_is()
    {
        string doc = Doc("| A |", "| - |", "| =1+1 |");

        Copy(doc, TableCopyFormat.Csv, guard: false).ShouldBe("A\r\n=1+1");
    }

    [Fact]
    public void Markdown_format_is_never_guarded()
    {
        string doc = Doc("| A |", "| - |", "| =1+1 |");

        TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Markdown)).Text.ShouldContain("| =1+1 |");
    }

    [Theory]
    [InlineData("02134", true)]
    [InlineData("1/2", true)]
    [InlineData("3-4", true)]
    [InlineData("10:30", true)]
    [InlineData("1234567890123456", true)]
    [InlineData("0", false)]
    [InlineData("0.5", false)]
    [InlineData("1234", false)]
    [InlineData("1.10", false)]
    [InlineData("Mar 5", false)]
    public void Cells_a_spreadsheet_would_change_are_recognized(string value, bool changed)
    {
        TableExport.ChangedBySpreadsheet(value).ShouldBe(changed);
    }

    [Fact]
    public void The_html_table_keeps_formatting_and_web_links_and_marks_text_cells()
    {
        string doc = Doc(
            "| Name | Code | Link | Local |",
            "| :--- | ---: | ---- | ----- |",
            "| **Pens** | 02134 | [site](https://x.test) | [doc](other.md) |",
            "| =1+1 | a<br>b | ![pic](p.png) | x |");

        string html = TableExport.Format(Table(doc), new TableCopyOptions(TableCopyFormat.Csv)).Html!;

        html.ShouldStartWith("<table");
        html.ShouldContain("<th style=\"border:1px solid windowtext;padding:2px 6px;vertical-align:top;text-align:left;\">Name</th>");
        html.ShouldContain("<strong>Pens</strong>");
        html.ShouldContain("<a href=\"https://x.test\">site</a>");
        html.ShouldNotContain("other.md");
        html.ShouldContain(">doc</td>");
        html.ShouldNotContain("p.png");
        html.ShouldContain(">pic</td>");
        html.ShouldContain("a<br style=\"mso-data-placement:same-cell\">b");
        html.ShouldContain("mso-number-format:&quot;\\@&quot;;\">02134</td>");
        html.ShouldContain("mso-number-format:&quot;\\@&quot;;\">=1+1</td>");
        html.ShouldNotContain("'=1+1");
    }

    [Fact]
    public void Html_can_be_left_off()
    {
        TableExport.Format(Table(Simple), new TableCopyOptions(TableCopyFormat.Csv, IncludeHtml: false)).Html.ShouldBeNull();
    }

    [Fact]
    public void Every_table_in_a_document_is_found_with_its_header_line()
    {
        string doc = Doc("# Title", "", "| A |", "| - |", "| 1 |", "", "Text", "", "| B | C |", "| - | - |", "| 2 | 3 |");

        IReadOnlyList<TableData> tables = TableExport.ReadAll(doc);

        tables.Select(t => t.HeaderLine).ShouldBe([2, 8]);
        tables[1].Plain[1].ShouldBe(["2", "3"]);
    }

    [Fact]
    public void A_line_outside_any_table_reads_as_none()
    {
        TableExport.ReadAt(Doc("Text", "", "| A |", "| - |"), 0).ShouldBeNull();
    }

    [Fact]
    public void A_table_in_a_code_fence_is_not_a_table()
    {
        TableExport.ReadAll(Doc("```", "| A |", "| - |", "| 1 |", "```")).ShouldBeEmpty();
    }

    private static readonly MarkdownTable FiveRows = MarkdownTable.At(
        ["| A |", "| - |", "| 1 |", "| 2 |", "| 3 |", "| 4 |", "| 5 |"], 0)
        ?? throw new InvalidOperationException("No table.");

    [Fact]
    public void A_selection_over_two_body_rows_narrows_to_them()
    {
        TableExport.BodyRowsCovered(FiveRows, 3, 4, 3).ShouldBe((1, 2));
    }

    [Fact]
    public void A_selection_inside_one_row_does_not_narrow()
    {
        TableExport.BodyRowsCovered(FiveRows, 3, 3, 4).ShouldBeNull();
    }

    [Fact]
    public void A_selection_ending_at_the_start_of_a_line_does_not_count_that_line()
    {
        // Lines 3 and 4 selected whole, as an editor selects lines: the end sits at column 0 of 5.
        TableExport.BodyRowsCovered(FiveRows, 3, 5, 0).ShouldBe((1, 2));
        TableExport.BodyRowsCovered(FiveRows, 3, 4, 0).ShouldBeNull();
    }

    [Fact]
    public void The_header_and_divider_are_never_body_rows()
    {
        // From the header to the first body row is one body row, so nothing narrows.
        TableExport.BodyRowsCovered(FiveRows, 0, 2, 2).ShouldBeNull();
        TableExport.BodyRowsCovered(FiveRows, 0, 3, 2).ShouldBe((0, 1));
    }

    [Fact]
    public void A_narrowed_copy_keeps_the_header_and_the_chosen_rows()
    {
        TableData table = Table(Doc("| A |", "| - |", "| 1 |", "| 2 |", "| 3 |"));
        TableCopy copy = TableExport.Format(table, new TableCopyOptions(TableCopyFormat.Csv, IncludeHtml: false, FirstBodyRow: 1, LastBodyRow: 2));

        copy.Text.ShouldBe("A\r\n2\r\n3");
        copy.Rows.ShouldBe(2);
    }
}
