// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Markdown.Tests;

/// <summary>Delimited text read into cells, and the separator it uses worked out.</summary>
public sealed class DelimitedTextTests
{
    private static string Lines(params string[] lines) => string.Join("\n", lines);

    private static string[][] Read(string text, char separator, bool quotes = true, bool skipBlank = true) =>
        [.. DelimitedText.Read(text, separator, quotes, skipBlank).Rows.Select(r => r.ToArray())];

    private static DelimitedDetection Detect(string text, char? hint = null) => DelimitedText.Detect(text, hint);

    // ------------------------------------------------------------------ reading

    [Fact]
    public void Csv_reads_quoted_fields_with_separators_line_breaks_and_doubled_quotes()
    {
        Read("a,\"b, c\",\"say \"\"hi\"\"\"\n1,\"two\nlines\",3", ',').ShouldBe([
            ["a", "b, c", "say \"hi\""],
            ["1", "two\nlines", "3"],
        ]);
    }

    [Fact]
    public void Csv_allows_spaces_around_a_quoted_field()
    {
        Read("a , \"b, c\" ,d", ',').ShouldBe([["a ", "b, c", "d"]]);
    }

    [Fact]
    public void Csv_with_quotes_off_splits_inside_them()
    {
        Read("\"a,b\",c", ',', quotes: false).ShouldBe([["\"a", "b\"", "c"]]);
    }

    [Fact]
    public void Tab_reads_a_quote_only_at_the_start_of_a_cell()
    {
        Read("5\" pipe\tx\n\"a\tb\"\ty", '\t').ShouldBe([["5\" pipe", "x"], ["a\tb", "y"]]);
    }

    [Fact]
    public void Tab_does_not_allow_spaces_before_a_quote()
    {
        Read(" \"a\tb\"\tc", '\t').ShouldBe([[" \"a", "b\"", "c"]]);
    }

    [Fact]
    public void Semicolon_leaves_decimal_commas_in_their_cells()
    {
        Read("a;1,5;2,25\nb;3,0;4,75", ';').ShouldBe([["a", "1,5", "2,25"], ["b", "3,0", "4,75"]]);
    }

    [Fact]
    public void Any_other_character_splits_like_csv()
    {
        Read("a^b^\"c^d\"", '^').ShouldBe([["a", "b", "c^d"]]);
    }

    [Fact]
    public void Blank_lines_are_skipped_or_kept_as_empty_rows()
    {
        Read("a,b\n\n1,2\n", ',').ShouldBe([["a", "b"], ["1", "2"]]);
        Read("a,b\n\n1,2\n", ',', skipBlank: false).ShouldBe([["a", "b"], [""], ["1", "2"]]);
    }

    [Fact]
    public void Crlf_and_a_lone_cr_both_end_a_row()
    {
        Read("a,b\r\n1,2\r3,4\r\n", ',').ShouldBe([["a", "b"], ["1", "2"], ["3", "4"]]);
    }

    [Fact]
    public void An_unterminated_quote_is_text()
    {
        Read("\"abc,d\ne,f", ',').ShouldBe([["\"abc", "d"], ["e", "f"]]);
    }

    [Fact]
    public void Max_records_stops_reading()
    {
        Read(Lines("a,b", "1,2", "3,4"), ',').Length.ShouldBe(3);
        DelimitedText.Read(Lines("a,b", "1,2", "3,4"), ',', maxRecords: 2).Rows.Count.ShouldBe(2);
    }

    [Fact]
    public void Empty_text_has_no_rows()
    {
        Read(string.Empty, ',').ShouldBeEmpty();
        Read("\n", ',').ShouldBeEmpty();
    }

    // ------------------------------------------------------------------ pipes

    [Fact]
    public void Pipe_text_with_outer_pipes_reads_its_cells()
    {
        Read(Lines("| a | b |", "| 1 | 2 |"), '|').ShouldBe([["a", "b"], ["1", "2"]]);
    }

    [Fact]
    public void Pipe_text_drops_divider_rows_and_counts_them()
    {
        DelimitedRows rows = DelimitedText.Read(Lines("a | b", "--- | ---", "1 | 2", "|:-|-:|"), '|');

        rows.Rows.Select(r => r.ToArray()).ShouldBe([["a", "b"], ["1", "2"]]);
        rows.DividersDropped.ShouldBe(2);
    }

    [Fact]
    public void Pipe_text_keeps_a_code_span_and_unescapes_an_escaped_pipe()
    {
        Read("a | `x|y` | c\\|d", '|').ShouldBe([["a", "`x|y`", "c|d"]]);
    }

    [Fact]
    public void An_escaped_pipe_inside_a_code_span_is_left_alone()
    {
        DelimitedText.UnescapePipes("`a\\|b` c\\|d").ShouldBe("`a\\|b` c|d");
    }

    [Fact]
    public void A_line_without_a_pipe_in_pipe_text_is_one_cell()
    {
        Read(Lines("a | b", "  loose  "), '|').ShouldBe([["a", "b"], ["loose"]]);
    }

    // ------------------------------------------------------------------ aligned columns

    private static readonly string Listing = Lines(
        "-rw-r--r--  1 paul staff  1204 Dec 12 09:14 notes.md",
        "drwxr-xr-x  5 paul staff   160 Dec 11 17:02 plans",
        "-rw-r--r--  1 paul staff 48213 Dec  9 08:30 README.md");

    [Fact]
    public void Aligned_columns_cut_an_ls_listing_where_every_line_has_a_space()
    {
        string[][] rows = Read(Listing, DelimitedText.AlignedColumns);

        rows.Length.ShouldBe(3);
        rows.Select(r => r.Length).Distinct().ShouldHaveSingleItem();
        rows[0][0].ShouldBe("-rw-r--r--");
        rows[1][^1].ShouldBe("plans");
        rows[2].ShouldContain("48213");
    }

    [Fact]
    public void Aligned_columns_keep_single_spaces_inside_a_cell_and_empty_cells_in_place()
    {
        string docker = Lines(
            "CONTAINER ID   IMAGE     STATUS        PORTS      NAMES",
            "a1b2c3d4e5f6   nginx     Up 2 hours    80/tcp     web",
            "0f9e8d7c6b5a   redis     Up 3 days                cache");

        string[][] rows = Read(docker, DelimitedText.AlignedColumns);

        rows[0].ShouldBe(["CONTAINER ID", "IMAGE", "STATUS", "PORTS", "NAMES"]);
        rows[1].ShouldBe(["a1b2c3d4e5f6", "nginx", "Up 2 hours", "80/tcp", "web"]);
        rows[2].ShouldBe(["0f9e8d7c6b5a", "redis", "Up 3 days", "", "cache"]);
    }

    [Fact]
    public void Aligned_columns_need_three_lines()
    {
        Read(Lines("a   b", "c   d"), DelimitedText.AlignedColumns).ShouldBe([["a   b"], ["c   d"]]);
    }

    [Fact]
    public void Aligned_columns_expand_tabs_to_eight()
    {
        string[][] rows = Read(Lines("a\tb", "cc\td", "eee\tf"), DelimitedText.AlignedColumns);

        rows.ShouldBe([["a", "b"], ["cc", "d"], ["eee", "f"]]);
    }

    [Fact]
    public void Spaces_past_the_end_of_short_lines_beside_one_long_line_are_not_a_column()
    {
        string[][] rows = Read(Lines("short", "tiny", "a much longer line of plain words"), DelimitedText.AlignedColumns);

        rows.ShouldAllBe(r => r.Length == 1);
    }

    // ------------------------------------------------------------------ detection

    [Fact]
    public void Detects_csv()
    {
        DelimitedDetection found = Detect(Lines("name,qty,price", "pens,12,1.50", "ink,3,4.00"));

        found.Best.ShouldBe(',');
        found.Confident.ShouldBeTrue();
    }

    [Fact]
    public void Detects_tab()
    {
        Detect(Lines("name\tqty", "pens\t12", "ink\t3")).Best.ShouldBe('\t');
    }

    [Theory]
    [InlineData("a;1,5;2,25")]
    [InlineData("a;1,5;2,25\nb;3,0;4,75")]
    [InlineData("a;1,5;2,25\nb;3,0;4,75\nc;5,5;6,25")]
    public void Prefers_semicolon_when_commas_are_decimal_marks(string text)
    {
        Detect(text).Best.ShouldBe(';');
    }

    [Fact]
    public void A_single_line_is_confident_only_when_one_separator_splits_it()
    {
        Detect("a;1,5;2,25").Confident.ShouldBeFalse();
        Detect("name,qty,price").Confident.ShouldBeTrue();
    }

    [Fact]
    public void Pipe_text_missing_its_divider_is_pipe_text()
    {
        DelimitedDetection found = Detect(Lines("| a, b | c |", "| 1, 2 | 3 |"));

        found.Best.ShouldBe('|');
        found.Confident.ShouldBeTrue();
    }

    [Fact]
    public void Ragged_tsv_is_still_tab_when_most_rows_agree()
    {
        string text = Lines("a\tb\tc", "1\t2\t3", "4\t5\t6", "7\t8\t9", "x\ty");

        Detect(text).Best.ShouldBe('\t');
    }

    [Fact]
    public void A_trailing_separator_does_not_add_a_column()
    {
        DelimitedDetection found = Detect(Lines("a,b,c", "1,2,", "3,4,5,"));

        found.Best.ShouldBe(',');
        found.Candidates.First(c => c.Separator == ',').Columns.ShouldBe(3);
    }

    [Fact]
    public void Two_lines_of_prose_with_commas_are_not_csv()
    {
        string prose = Lines(
            "When the rain came in, we moved the whole party into the old barn behind the house, laughing.",
            "Nobody minded much, because the barn was dry and warm and smelled of hay and summer, mostly.");

        Detect(prose).Best.ShouldBeNull();
    }

    [Fact]
    public void A_header_only_line_of_csv_is_detected()
    {
        Detect("id,name,email").Best.ShouldBe(',');
    }

    [Fact]
    public void A_hint_wins_with_no_floor()
    {
        DelimitedDetection found = Detect("just one cell", hint: ';');

        found.Best.ShouldBe(';');
        found.Confident.ShouldBeTrue();
    }

    [Fact]
    public void An_ls_listing_is_aligned_columns()
    {
        Detect(Listing).Best.ShouldBe(DelimitedText.AlignedColumns);
    }

    [Fact]
    public void One_word_per_line_is_not_split()
    {
        DelimitedDetection found = Detect(Lines("apples", "pears", "plums"));

        found.Best.ShouldBeNull();
        found.Confident.ShouldBeFalse();
    }

    [Fact]
    public void Quoted_csv_with_commas_inside_cells_is_still_three_columns()
    {
        DelimitedDetection found = Detect(Lines("name,address,zip", "\"Smith, John\",\"1 Main St, Apt 2\",02134", "\"Doe, Jane\",\"5 Elm\",10001"));

        found.Best.ShouldBe(',');
        found.Candidates.First(c => c.Separator == ',').Columns.ShouldBe(3);
    }

    // ------------------------------------------------------------------ writing

    [Fact]
    public void Write_quotes_only_what_needs_it_and_joins_rows_with_crlf()
    {
        DelimitedText.Write([["a", "b,c"], ["say \"hi\"", " pad"]], ',')
            .ShouldBe("a,\"b,c\"\r\n\"say \"\"hi\"\"\",\" pad\"");
    }

    [Fact]
    public void Write_and_read_round_trip()
    {
        string[][] rows = [["a", "b,c", "two\nlines"], ["\"q\"", "", "x;y"]];

        foreach (char separator in new[] { ',', ';', '\t' })
        {
            Read(DelimitedText.Write(rows, separator), separator, skipBlank: false).ShouldBe(rows);
        }
    }
}
