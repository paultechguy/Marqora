// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;
using static PaulTechGuy.MQ.Editing.Tests.MarkedText;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// One span for the lines of one paragraph (docs/TextColor-Plan.md, section 9). Markdown reads a
/// line break inside a paragraph as a space, and a span per line left that space uncolored: a
/// background showed a white gap at every break. ¦ marks the caret, « and » a selection.
/// </summary>
public class ColorAcrossLinesTests
{
    private const ColorKind Text = ColorKind.Text;

    private const ColorKind Fill = ColorKind.Fill;

    private const string Red = "<span class=\"mq-red\">";

    private const string Blue = "<span class=\"mq-blue\">";

    private const string Yellow = "<span class=\"mq-bg-yellow\">";

    private const string RedOnYellow = "<span class=\"mq-red mq-bg-yellow\">";

    private const string End = "</span>";

    private const string Crossing = "The selection crosses other formatting. Select inside it or all of it.";

    private static readonly DocumentColors RedOnYellowColors = new("red", "yellow");

    private static string Color(string marked, ColorKind kind, string? name) =>
        Edits.RunColor(Marked(marked), kind, name);

    /// <summary>The document after the command, with the selection it left marked «» or its caret ¦.</summary>
    private static string ShowingSelection(string marked, ColorKind kind, string? name)
    {
        EditContext context = Edits.ThenColor(Marked(marked), kind, name);
        string[] lines = [.. context.Lines];
        TextRange selection = context.Selection.Ordered;

        if (selection.IsEmpty)
        {
            lines[selection.Start.Line] = lines[selection.Start.Line].Insert(selection.Start.Column, "¦");
        }
        else
        {
            lines[selection.End.Line] = lines[selection.End.Line].Insert(selection.End.Column, "»");
            lines[selection.Start.Line] = lines[selection.Start.Line].Insert(selection.Start.Column, "«");
        }

        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ the report

    /// <summary>The paragraph from the report, painted whole: one span, and so no gaps.</summary>
    [Fact]
    public void The_reported_paragraph_is_painted_as_one_span()
    {
        const string paragraph =
            "Marqora pairs a full code editor with a rendered preview that keeps pace as you type.\n"
            + "Diagrams draw themselves, equations typeset themselves, links check themselves, and the whole\n"
            + "thing runs on your machine: no account, no sign-in, no telemetry, and nothing sent anywhere\n"
            + "on its own.";

        Edits.RunPaint(Marked($"«{paragraph}»"), RedOnYellowColors).ShouldBe($"{RedOnYellow}{paragraph}{End}");
    }

    [Fact]
    public void A_paragraph_colored_whole_is_one_span_and_one_edit()
    {
        EditResult result = Edits.Color(Marked("«one\ntwo\nthree»"), Fill, "yellow");

        result.Edits.Count.ShouldBe(1);
        Color("«one\ntwo\nthree»", Fill, "yellow").ShouldBe($"{Yellow}one\ntwo\nthree{End}");
    }

    [Fact]
    public void The_selection_is_left_on_the_words()
    {
        ShowingSelection("«one\ntwo»", Fill, "yellow").ShouldBe($"{Yellow}«one\ntwo»{End}");
        ShowingSelection("on«e\ntw»o", Fill, "yellow").ShouldBe($"on{Yellow}«e\ntw»{End}o");
    }

    // ------------------------------------------------------------- where a span runs

    [Fact]
    public void A_selection_starting_and_ending_mid_line_is_one_span()
    {
        Color("one «two\nthree\nfour» five", Fill, "yellow").ShouldBe($"one {Yellow}two\nthree\nfour{End} five");
    }

    /// <summary>An end on a line break, or in the next line's prefix, steps onto the nearest words inside the selection.</summary>
    [Theory]
    [InlineData("one«\ntwo»", "one\n<span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«one\n» two", "<span class=\"mq-bg-yellow\">one</span>\n two")]
    [InlineData("> «one\n> »two", "> <span class=\"mq-bg-yellow\">one</span>\n> two")]
    [InlineData("> one«\n> two»", "> one\n> <span class=\"mq-bg-yellow\">two</span>")]
    public void An_end_between_lines_steps_onto_the_words(string marked, string expected)
    {
        Color(marked, Fill, "yellow").ShouldBe(expected);
    }

    [Fact]
    public void Two_paragraphs_get_a_span_each()
    {
        Color("«one\ntwo\n\nthree\nfour»", Fill, "yellow").ShouldBe($"{Yellow}one\ntwo{End}\n\n{Yellow}three\nfour{End}");
    }

    [Fact]
    public void A_quote_paragraph_is_one_span_with_its_markers_left_where_they_are()
    {
        Color("«> one\n> two»", Fill, "yellow").ShouldBe($"> {Yellow}one\n> two{End}");
        Color("«> > one\n>> two»", Fill, "yellow").ShouldBe($"> > {Yellow}one\n>> two{End}");
    }

    [Fact]
    public void A_callouts_paragraph_is_one_span_and_its_marker_line_is_passed_over()
    {
        Color("«> [!NOTE]\n> one\n> two»", Fill, "yellow").ShouldBe($"> [!NOTE]\n> {Yellow}one\n> two{End}");
    }

    [Fact]
    public void A_list_items_continuation_is_in_its_span_and_the_next_item_has_its_own()
    {
        Color("«- one\n  two\n- three»", Fill, "yellow").ShouldBe($"- {Yellow}one\n  two{End}\n- {Yellow}three{End}");
        Color("«1. one\n   two»", Fill, "yellow").ShouldBe($"1. {Yellow}one\n   two{End}");
    }

    /// <summary>Each of these starts a block of its own, or is a lazy continuation (Q1), so the lines are not joined.</summary>
    [Theory]
    [InlineData("«- one\ntwo»", "- <span class=\"mq-bg-yellow\">one</span>\n<span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«> one\ntwo»", "> <span class=\"mq-bg-yellow\">one</span>\n<span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«> one\n> > two»", "> <span class=\"mq-bg-yellow\">one</span>\n> > <span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«one\n- two»", "<span class=\"mq-bg-yellow\">one</span>\n- <span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«- one\n  - two»", "- <span class=\"mq-bg-yellow\">one</span>\n  - <span class=\"mq-bg-yellow\">two</span>")]
    [InlineData("«# Title\ntext»", "# <span class=\"mq-bg-yellow\">Title</span>\n<span class=\"mq-bg-yellow\">text</span>")]
    [InlineData("«text\n## Title»", "<span class=\"mq-bg-yellow\">text</span>\n## <span class=\"mq-bg-yellow\">Title</span>")]
    [InlineData("«Term\n: a definition»", "<span class=\"mq-bg-yellow\">Term</span>\n: <span class=\"mq-bg-yellow\">a definition</span>")]
    [InlineData("«note\n[^1]: a footnote»", "<span class=\"mq-bg-yellow\">note</span>\n[^1]: <span class=\"mq-bg-yellow\">a footnote</span>")]
    public void Lines_of_different_blocks_get_a_span_each(string marked, string expected)
    {
        Color(marked, Fill, "yellow").ShouldBe(expected);
    }

    [Fact]
    public void A_footnotes_indented_continuation_is_in_its_span()
    {
        Color("«[^1]: one\n    two»", Fill, "yellow").ShouldBe($"[^1]: {Yellow}one\n    two{End}");
    }

    [Theory]
    [InlineData("«one\\\ntwo»", "<span class=\"mq-bg-yellow\">one\\\ntwo</span>")]
    [InlineData("«one  \ntwo»", "<span class=\"mq-bg-yellow\">one  \ntwo</span>")]
    public void A_span_runs_across_a_hard_break(string marked, string expected)
    {
        Color(marked, Fill, "yellow").ShouldBe(expected);
    }

    [Fact]
    public void A_setext_headings_lines_are_one_span_and_its_underline_is_passed_over()
    {
        Color("«one\ntwo\n===»", Text, "red").ShouldBe($"{Red}one\ntwo{End}\n===");
    }

    [Fact]
    public void A_table_row_under_a_paragraph_keeps_a_span_per_cell()
    {
        Color("«| a | b |\n|---|---|\n| c | d |»", Text, "red")
            .ShouldBe($"| {Red}a{End} | {Red}b{End} |\n|---|---|\n| {Red}c{End} | {Red}d{End} |");
    }

    // -------------------------------------------------------- recoloring and splitting

    [Fact]
    public void A_selection_crossing_a_line_break_inside_a_phrase_splits_it_round_the_selection()
    {
        Color($"{Red}one «two\nthree» four{End}", Text, "blue")
            .ShouldBe($"{Red}one {End}{Blue}two\nthree{End}{Red} four{End}");
    }

    /// <summary>Where the colors either side of a line break differ, the spans close and open at the line's edges.</summary>
    [Fact]
    public void A_split_at_a_line_break_leaves_the_break_outside_both_spans()
    {
        Color($"{Red}one\n«two»{End}", Text, "blue").ShouldBe($"{Red}one{End}\n{Blue}two{End}");
        Color($"{Red}«one»\ntwo{End}", Text, "blue").ShouldBe($"{Blue}one{End}\n{Red}two{End}");
    }

    [Fact]
    public void None_over_part_of_a_multi_line_span_splits_it_and_leaves_the_part_plain()
    {
        Color($"{Yellow}one «two\nthree» four{End}", Fill, null).ShouldBe($"{Yellow}one {End}two\nthree{Yellow} four{End}");
    }

    [Fact]
    public void The_caret_on_any_line_of_a_multi_line_span_recolors_all_of_it_and_stays_put()
    {
        ShowingSelection($"{Yellow}one\nt¦wo\nthree{End}", Text, "red").ShouldBe($"{RedOnYellow}one\nt¦wo\nthree{End}");
        ShowingSelection($"> {Yellow}one\n> t¦wo{End}", Fill, null).ShouldBe("> one\n> t¦wo");
    }

    /// <summary>A paragraph colored a span per line, as the command used to write it, heals into one span on the next apply (Q3).</summary>
    [Fact]
    public void A_span_per_line_heals_into_one_span()
    {
        Color($"«{Yellow}one{End}\n{Yellow}two{End}»", Text, "red").ShouldBe($"{RedOnYellow}one\ntwo{End}");
        Color($"> {Yellow}one{End}\n> {Yellow}t¦wo{End}", Fill, "green").ShouldBe($"> <span class=\"mq-bg-green\">one\n> two{End}");
    }

    [Fact]
    public void Spans_of_different_colors_across_a_line_break_are_two_phrases()
    {
        Color($"{Yellow}one{End}\n{Red}t¦wo{End}", Text, "blue").ShouldBe($"{Yellow}one{End}\n{Blue}two{End}");
    }

    /// <summary>A colored list still recolors as one block (Q4), whether its items run to one line or several.</summary>
    [Fact]
    public void A_colored_list_with_multi_line_items_runs_on_through_its_items()
    {
        Color($"- {Red}one\n  two{End}\n- {Red}th¦ree{End}\n- {Red}four\n  five{End}", Text, "blue")
            .ShouldBe($"- {Blue}one\n  two{End}\n- {Blue}three{End}\n- {Blue}four\n  five{End}");
    }

    /// <summary>A span inside a span is never written across a line break: that would be the fallback for bold, and it is refused.</summary>
    [Fact]
    public void A_split_that_would_cut_bold_across_a_line_break_is_refused()
    {
        Edits.Color(Marked($"{Red}**one «two\nthree»**{End}"), Text, "blue").Refusal.ShouldBe(Crossing);
    }

    [Theory]
    [InlineData("«one\ntwo\nthree»")]
    [InlineData("> «one\n> two»")]
    [InlineData("- «one\n  two»")]
    [InlineData("on«e\ntw»o")]
    public void Coloring_and_then_None_gives_back_the_original_exactly(string marked)
    {
        EditContext colored = Edits.ThenColor(Marked(marked), Fill, "yellow");
        EditContext caret = colored with { Selection = TextRange.At(colored.Selection.Start) };

        Edits.RunColor(caret, Fill, null).ShouldBe(string.Join("\n", Marked(marked).Lines));
    }

    // ------------------------------------------------------------ the painter's copy

    [Theory]
    [InlineData("<span class=\"mq-red mq-bg-yellow\">one\nt¦wo</span>")]
    [InlineData("> <span class=\"mq-red mq-bg-yellow\">one\n> ¦two</span>")]
    [InlineData("<span class=\"mq-red mq-bg-yellow\">one\n«two»</span>")]
    [InlineData("plain\n<span class=\"mq-red mq-bg-yellow\">one\n«two»</span>")]
    public void The_painter_copies_from_any_line_of_a_multi_line_span(string marked)
    {
        Edits.ReadColors(Marked(marked)).Colors.ShouldBe(RedOnYellowColors);
    }
}
