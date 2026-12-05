// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// The color command (docs/TextColor-Plan.md, D6 and WP-4). Documents are written with their
/// caret or selection marked in place: ¦ is the caret, « and » the two ends of a selection.
/// </summary>
public class ColorTests
{
    private const ColorKind Text = ColorKind.Text;

    private const ColorKind Fill = ColorKind.Fill;

    private const string Red = "<span class=\"mq-red\">";

    private const string Blue = "<span class=\"mq-blue\">";

    private const string Yellow = "<span class=\"mq-bg-yellow\">";

    private const string RedOnYellow = "<span class=\"mq-red mq-bg-yellow\">";

    private const string End = "</span>";

    private const string Crossing = "The selection crosses other formatting. Select inside it or all of it.";

    private const string InProtectedBlock = "Color can't go in a code block, front matter, a math block or an HTML block.";

    private const string NoText = "There is no text here to color.";

    /// <summary>The document with its marks taken out, and the caret or selection they marked.</summary>
    private static EditContext Marked(string marked)
    {
        int caret = marked.IndexOf('¦', StringComparison.Ordinal);
        int start;
        int end;
        string document;

        if (caret >= 0)
        {
            document = marked.Remove(caret, 1);
            start = end = caret;
        }
        else
        {
            start = marked.IndexOf('«', StringComparison.Ordinal);
            end = marked.IndexOf('»', StringComparison.Ordinal) - 1;
            document = marked.Remove(start, 1).Remove(end, 1);
        }

        string[] lines = document.Split('\n');

        return new EditContext(lines, 0, new TextRange(Position(document, start), Position(document, end)));
    }

    private static TextPosition Position(string document, int offset)
    {
        int line = 0;
        int lineStart = 0;

        for (int i = 0; i < offset; i++)
        {
            if (document[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(line, offset - lineStart);
    }

    private static string Color(string marked, ColorKind kind, string? name) =>
        Edits.RunColor(Marked(marked), kind, name);

    private static string? Refusal(string marked, ColorKind kind, string? name) =>
        Edits.Color(Marked(marked), kind, name).Refusal;

    /// <summary>The document after the command, with the caret it left marked ¦, or its selection «».</summary>
    private static string ColorShowingCaret(string marked, ColorKind kind, string? name)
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

    // ------------------------------------------------------- empty selection, uncolored

    [Fact]
    public void The_caret_in_a_word_colors_the_word_and_leaves_it_selected()
    {
        ColorShowingCaret("hel¦lo world", Text, "red").ShouldBe($"{Red}«hello»{End} world");
    }

    [Fact]
    public void The_caret_between_words_leaves_an_empty_span_with_the_caret_inside()
    {
        ColorShowingCaret("hello ¦ world", Fill, "yellow").ShouldBe($"hello {Yellow}¦{End} world");
    }

    [Fact]
    public void A_second_color_on_the_empty_span_recolors_it_rather_than_nesting()
    {
        EditContext first = Edits.ThenColor(Marked("hello ¦ world"), Text, "red");

        Edits.RunColor(first, Text, "blue").ShouldBe($"hello {Blue}{End} world");
        Edits.RunColor(first, Text, null).ShouldBe("hello  world");
    }

    [Fact]
    public void None_with_the_caret_in_uncolored_text_says_there_is_nothing_to_remove()
    {
        Refusal("hel¦lo", Text, null).ShouldBe("There is no text color here to remove.");
        Refusal("hel¦lo", Fill, null).ShouldBe("There is no background color here to remove.");
    }

    [Fact]
    public void The_caret_in_a_lines_prefix_colors_the_first_word_after_it()
    {
        Color("¦- item one", Text, "red").ShouldBe($"- {Red}item{End} one");
    }

    [Fact]
    public void A_name_that_is_not_in_the_palette_does_nothing()
    {
        Edits.Color(Marked("hel¦lo"), Text, "crimson").IsEmpty.ShouldBeTrue();
        Edits.Color(Marked("hel¦lo"), Fill, "teal").IsEmpty.ShouldBeTrue();
    }

    // --------------------------------------------------------------- the group rule

    [Fact]
    public void The_caret_in_a_colored_phrase_recolors_all_of_it()
    {
        Color($"{Red}really impor¦tant note{End}", Text, "blue").ShouldBe($"{Blue}really important note{End}");
    }

    [Fact]
    public void The_caret_stays_where_it_was_in_the_words()
    {
        ColorShowingCaret($"x {Red}hel¦lo{End} y", Text, "blue").ShouldBe($"x {Blue}hel¦lo{End} y");
    }

    /// <summary>Paul's rule: just before the first letter, just after the last, and on the tags themselves.</summary>
    [Theory]
    [InlineData("x ¦<span class=\"mq-red\">hello</span> y")]
    [InlineData("x <span class=\"mq-red\">¦hello</span> y")]
    [InlineData("x <span class=\"mq-red\">hello¦</span> y")]
    [InlineData("x <span class=\"mq-red\">hello</span>¦ y")]
    [InlineData("x <span cla¦ss=\"mq-red\">hello</span> y")]
    [InlineData("x <span class=\"mq-red\">hello</sp¦an> y")]
    public void The_caret_counts_as_in_the_phrase_at_its_edges_and_on_its_tags(string marked)
    {
        Color(marked, Text, "blue").ShouldBe($"x {Blue}hello{End} y");
    }

    [Fact]
    public void A_caret_on_the_opening_tag_lands_at_the_start_of_the_words()
    {
        ColorShowingCaret($"<span cla¦ss=\"mq-red\">hello{End}", Text, "blue").ShouldBe($"{Blue}¦hello{End}");
    }

    [Fact]
    public void Between_two_phrases_that_touch_the_one_on_the_left_changes()
    {
        Color($"{Red}one{End}¦{Yellow}two{End}", Text, "blue").ShouldBe($"{Blue}one{End}{Yellow}two{End}");
    }

    [Fact]
    public void A_background_on_a_colored_phrase_joins_the_same_span_text_class_first()
    {
        Color($"{Red}wo¦rd{End}", Fill, "yellow").ShouldBe($"{RedOnYellow}word{End}");
        Color($"{Yellow}wo¦rd{End}", Text, "red").ShouldBe($"{RedOnYellow}word{End}");
    }

    [Fact]
    public void None_takes_one_kind_off_and_leaves_the_other()
    {
        Color($"{RedOnYellow}wo¦rd{End}", Text, null).ShouldBe($"{Yellow}word{End}");
        Color($"{RedOnYellow}wo¦rd{End}", Fill, null).ShouldBe($"{Red}word{End}");
    }

    [Fact]
    public void None_on_the_last_color_takes_the_span_off_and_keeps_the_caret_in_the_words()
    {
        ColorShowingCaret($"a {Red}wo¦rd{End} b", Text, null).ShouldBe("a wo¦rd b");
    }

    /// <summary>Removing is always None, so a slip of the shortcut cannot take a color off.</summary>
    [Fact]
    public void Picking_the_color_the_phrase_already_has_changes_nothing()
    {
        EditResult result = Edits.Color(Marked($"{Red}wo¦rd{End}"), Text, "red");

        result.IsEmpty.ShouldBeTrue();
        result.Refusal.ShouldBeNull();
    }

    [Fact]
    public void None_for_a_kind_the_phrase_does_not_have_changes_nothing()
    {
        Edits.Color(Marked($"{Red}wo¦rd{End}"), Fill, null).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void A_three_line_note_is_recolored_from_its_middle_line()
    {
        string note = $"{Red}one{End}\n{Red}t¦wo{End}\n{Red}three{End}";

        Color(note, Text, "blue").ShouldBe($"{Blue}one{End}\n{Blue}two{End}\n{Blue}three{End}");
    }

    [Fact]
    public void A_colored_list_runs_on_through_its_items()
    {
        string list = $"- {Red}one{End}\n- {Red}t¦wo{End}\n- {Red}three{End}";

        Color(list, Fill, "yellow").ShouldBe($"- {RedOnYellow}one{End}\n- {RedOnYellow}two{End}\n- {RedOnYellow}three{End}");
    }

    [Theory]
    [InlineData("<span class=\"mq-red\">one</span>\n\n<span class=\"mq-red\">t¦wo</span>", "<span class=\"mq-red\">one</span>\n\n<span class=\"mq-blue\">two</span>")]
    [InlineData("<span class=\"mq-red mq-bg-yellow\">one</span>\n<span class=\"mq-red\">t¦wo</span>", "<span class=\"mq-red mq-bg-yellow\">one</span>\n<span class=\"mq-blue\">two</span>")]
    [InlineData("<span class=\"mq-red\">one</span> more\n<span class=\"mq-red\">t¦wo</span>", "<span class=\"mq-red\">one</span> more\n<span class=\"mq-blue\">two</span>")]
    [InlineData("plain\n<span class=\"mq-red\">t¦wo</span>", "plain\n<span class=\"mq-blue\">two</span>")]
    public void A_run_stops_at_a_blank_line_other_colors_a_partial_span_or_an_uncolored_line(string marked, string expected)
    {
        Color(marked, Text, "blue").ShouldBe(expected);
    }

    [Fact]
    public void A_partial_span_on_the_caret_line_does_not_reach_the_lines_around_it()
    {
        string lines = $"{Red}one{End}\nsee {Red}t¦wo{End}\n{Red}three{End}";

        Color(lines, Text, "blue").ShouldBe($"{Red}one{End}\nsee {Blue}two{End}\n{Red}three{End}");
    }

    // ------------------------------------------------------------------- selections

    [Fact]
    public void A_selection_is_wrapped_and_left_selected()
    {
        ColorShowingCaret("hello «big» world", Text, "green")
            .ShouldBe("hello <span class=\"mq-green\">«big»</span> world");
    }

    [Fact]
    public void A_triple_clicked_line_is_wrapped_without_its_line_end()
    {
        Color("«first line\n»second", Fill, "yellow").ShouldBe($"{Yellow}first line{End}\nsecond");
    }

    [Theory]
    [InlineData("«<span class=\"mq-red\">word</span>»")]
    [InlineData("<span class=\"mq-red\">«word»</span>")]
    public void A_selection_of_exactly_a_phrase_or_its_whole_span_edits_it_in_place(string marked)
    {
        Color(marked, Text, "blue").ShouldBe($"{Blue}word{End}");
    }

    [Fact]
    public void A_selection_inside_a_phrase_splits_it_round_the_selection()
    {
        Color($"{Red}really «important» note{End}", Text, "blue")
            .ShouldBe($"{Red}really {End}{Blue}important{End}{Red} note{End}");
    }

    [Theory]
    [InlineData("<span class=\"mq-red\">«really» important</span>", "<span class=\"mq-blue\">really</span><span class=\"mq-red\"> important</span>")]
    [InlineData("<span class=\"mq-red\">really «important»</span>", "<span class=\"mq-red\">really </span><span class=\"mq-blue\">important</span>")]
    public void A_split_at_either_end_writes_no_empty_piece(string marked, string expected)
    {
        Color(marked, Text, "blue").ShouldBe(expected);
    }

    [Fact]
    public void The_selected_piece_keeps_the_other_kind()
    {
        Color($"{RedOnYellow}really «important» note{End}", Text, "blue")
            .ShouldBe($"{RedOnYellow}really {End}<span class=\"mq-blue mq-bg-yellow\">important{End}{RedOnYellow} note{End}");
    }

    [Fact]
    public void None_on_part_of_a_phrase_splits_it_and_leaves_the_part_uncolored()
    {
        Color($"{Red}really «important» note{End}", Text, null)
            .ShouldBe($"{Red}really {End}important{Red} note{End}");
    }

    [Fact]
    public void Picking_red_over_a_phrase_with_one_blue_word_makes_it_all_red()
    {
        Color($"«a {Blue}b{End} c»", Text, "red").ShouldBe($"{Red}a b c{End}");
    }

    [Fact]
    public void A_background_over_a_phrase_holding_a_red_word_keeps_the_word_red()
    {
        Color($"«a {Red}b{End} c»", Fill, "yellow")
            .ShouldBe($"{Yellow}a {End}{RedOnYellow}b{End}{Yellow} c{End}");
    }

    [Fact]
    public void A_selection_with_one_end_in_a_phrase_and_one_outside_is_refused()
    {
        Refusal($"{Red}wo«rd{End} and» more", Text, "blue").ShouldBe(Crossing);
    }

    // --------------------------------------------------------------- several lines

    [Fact]
    public void Each_line_of_a_selection_is_wrapped_on_its_own_and_blank_lines_are_passed_over()
    {
        Color("«one\n\ntwo»", Text, "red").ShouldBe($"{Red}one{End}\n\n{Red}two{End}");
    }

    [Fact]
    public void A_selection_over_several_lines_is_one_result_and_so_one_undo_stop()
    {
        EditResult result = Edits.Color(Marked("«one\ntwo\nthree»"), Text, "red");

        result.Edits.Count.ShouldBe(3);
    }

    [Fact]
    public void Each_line_keeps_its_prefix_outside_its_span()
    {
        string document = "«- [ ] task\n> quoted\n## Title ##\n: a definition\n[^1]: a note\n1. first»";

        Color(document, Text, "red").ShouldBe(
            $"- [ ] {Red}task{End}\n> {Red}quoted{End}\n## {Red}Title{End} ##\n: {Red}a definition{End}\n[^1]: {Red}a note{End}\n1. {Red}first{End}");
    }

    [Fact]
    public void A_callouts_marker_line_is_passed_over()
    {
        Color("«> [!NOTE]\n> Mind the gap.»", Fill, "yellow").ShouldBe($"> [!NOTE]\n> {Yellow}Mind the gap.{End}");
    }

    [Fact]
    public void Rules_and_setext_underlines_are_passed_over()
    {
        Color("«Title\n=====\ntext\n\n---\nmore»", Text, "red")
            .ShouldBe($"{Red}Title{End}\n=====\n{Red}text{End}\n\n---\n{Red}more{End}");
    }

    [Fact]
    public void A_link_reference_definition_is_passed_over()
    {
        Color("«see [it]\n[it]: https://example.com»", Text, "red")
            .ShouldBe($"{Red}see [it]{End}\n[it]: https://example.com");
    }

    [Fact]
    public void A_table_has_each_cell_colored_on_its_own_and_its_delimiter_row_passed_over()
    {
        string table = "«| a | b \\| c |\n|---|---|\n| d | e |»";

        Color(table, Text, "red").ShouldBe(
            $"| {Red}a{End} | {Red}b \\| c{End} |\n|---|---|\n| {Red}d{End} | {Red}e{End} |");
    }

    [Fact]
    public void A_hard_break_backslash_stays_outside_the_span()
    {
        Color("«line\\»\nnext", Text, "red").ShouldBe($"{Red}line{End}\\\nnext");
    }

    [Fact]
    public void A_selection_of_only_a_prefix_has_nothing_to_color()
    {
        Refusal("«- »item", Text, "red").ShouldBe(NoText);
    }

    // ---------------------------------------------------------- crossing formatting

    [Theory]
    [InlineData("**b«old** te»xt")]
    [InlineData("[li«nk](https://example.com) te»xt")]
    [InlineData("an «emoji :sm»ile: here")]
    [InlineData("a <kbd>K«ey</kbd> and» more")]
    [InlineData("a «heading {#i»d} here")]
    [InlineData("==mar«ked== te»xt")]
    [InlineData("_wo«rd_ te»xt")]
    public void A_selection_that_cuts_through_other_formatting_is_refused(string marked)
    {
        Refusal(marked, Text, "red").ShouldBe(Crossing);
    }

    [Theory]
    [InlineData("a `co¦de` b", "inline code")]
    [InlineData("a $x + ¦y$ b", "math")]
    [InlineData("[link](https://exa¦mple.com)", "a link's address")]
    [InlineData("see <https://exa¦mple.com> now", "a link")]
    [InlineData("an :sm¦ile: here", "an emoji code")]
    [InlineData("![alt te¦xt](pic.png)", "an image")]
    public void The_caret_inside_something_that_holds_no_text_says_what_it_is_in(string marked, string what)
    {
        Refusal(marked, Text, "red").ShouldBe($"Color can't go inside {what}.");
    }

    [Theory]
    [InlineData("**b¦old** text", "**<span class=\"mq-red\">bold</span>** text")]
    [InlineData("«**bold**» text", "<span class=\"mq-red\">**bold**</span> text")]
    [InlineData("[li¦nk](https://example.com)", "[<span class=\"mq-red\">link</span>](https://example.com)")]
    [InlineData("«a `code` b»", "<span class=\"mq-red\">a `code` b</span>")]
    [InlineData("«[link](https://example.com)»", "<span class=\"mq-red\">[link](https://example.com)</span>")]
    [InlineData("2 * 3 «and» 4 * 5", "2 * 3 <span class=\"mq-red\">and</span> 4 * 5")]
    [InlineData("«snake_case»", "<span class=\"mq-red\">snake_case</span>")]
    public void A_selection_inside_formatting_or_taking_all_of_it_is_colored(string marked, string expected)
    {
        Color(marked, Text, "red").ShouldBe(expected);
    }

    /// <summary>
    /// The pieces either side of the selection would each hold one of the bold's markers, so
    /// the selection gets a span inside the phrase's instead.
    /// </summary>
    [Fact]
    public void A_split_that_would_cut_bold_nests_instead()
    {
        Color($"{Red}a **«bold»** b{End}", Text, "blue").ShouldBe($"{Red}a **{Blue}bold{End}** b{End}");
    }

    /// <summary>
    /// A span inside a span cannot take a color away, because the outer one's shows through. So
    /// where only nesting would do, None is refused rather than written as a span that changes
    /// nothing.
    /// </summary>
    [Theory]
    [InlineData(ColorKind.Fill)]
    [InlineData(ColorKind.Text)]
    public void None_where_only_a_nested_span_would_do_is_refused(ColorKind kind)
    {
        Refusal($"{RedOnYellow}a **«bold»** b{End}", kind, null).ShouldBe(Crossing);
    }

    [Fact]
    public void A_nested_span_still_changes_one_kind_and_keeps_the_other()
    {
        Color($"{RedOnYellow}a **«bold»** b{End}", Text, "blue")
            .ShouldBe($"{RedOnYellow}a **<span class=\"mq-blue mq-bg-yellow\">bold{End}** b{End}");
    }

    /// <summary>Bold that opens on one line may close on the next, so its marker is never put in a span.</summary>
    [Fact]
    public void A_marker_whose_partner_is_on_another_line_is_refused()
    {
        Refusal("«**bold\nstill bold**»", Text, "red").ShouldBe(Crossing);
    }

    [Fact]
    public void A_backslash_that_would_escape_the_closing_tag_is_refused()
    {
        Refusal("«a\\» b", Text, "red").ShouldBe(Crossing);
    }

    // ------------------------------------------------------------ refused places

    [Theory]
    [InlineData("```\nco¦de\n```")]
    [InlineData("---\ntitle: x¦y\n---\ntext")]
    [InlineData("$$\nx ¦+ y\n$$")]
    [InlineData("<div>\nin ¦a block\n</div>")]
    [InlineData("text\n\n    inden¦ted code")]
    [InlineData("«before\n```\ncode»\n```")]
    public void Code_front_matter_math_and_html_blocks_are_refused(string marked)
    {
        Refusal(marked, Text, "red").ShouldBe(InProtectedBlock);
    }

    // ---------------------------------------------------------- hand-written spans

    [Fact]
    public void A_hand_written_span_in_any_case_and_quotes_is_recognized_and_written_back_canonically()
    {
        Color("<SPAN CLASS='mq-bg-yellow mq-red'>wo¦rd</SPAN>", Text, "blue")
            .ShouldBe("<span class=\"mq-blue mq-bg-yellow\">word</span>");
    }

    [Theory]
    [InlineData("<span class=\"mq-red\" id=\"x\">wo¦rd</span>", "<span class=\"mq-red\" id=\"x\"><span class=\"mq-blue\">word</span></span>")]
    [InlineData("<span class=\"MQ-RED\">wo¦rd</span>", "<span class=\"MQ-RED\"><span class=\"mq-blue\">word</span></span>")]
    [InlineData("<span class=\"mq-red note\">wo¦rd</span>", "<span class=\"mq-red note\"><span class=\"mq-blue\">word</span></span>")]
    public void An_authors_own_span_is_never_edited(string marked, string expected)
    {
        Color(marked, Text, "blue").ShouldBe(expected);
    }

    // ----------------------------------------------------------------- CRLF and round trips

    [Fact]
    public void A_crlf_document_keeps_its_carriage_returns_outside_every_span()
    {
        Color("«one\r\ntwo\r\n»three", Text, "red").ShouldBe($"{Red}one{End}\r\n{Red}two{End}\r\nthree");
        Color("on¦e\r\ntwo", Fill, "yellow").ShouldBe($"{Yellow}one{End}\r\ntwo");
    }

    [Theory]
    [InlineData("hello «big» world")]
    [InlineData("- «item one»")]
    [InlineData("a **«bold»** b")]
    [InlineData("crlf «line»\r\nnext")]
    public void Applying_a_color_and_then_None_gives_back_the_original_exactly(string marked)
    {
        EditContext colored = Edits.ThenColor(Marked(marked), Text, "red");
        EditContext caret = colored with { Selection = TextRange.At(colored.Selection.Start) };

        Edits.RunColor(caret, Text, null).ShouldBe(Marked(marked).Lines.Aggregate((a, b) => a + "\n" + b));
    }

    [Fact]
    public void A_colored_note_comes_back_off_whole_from_its_caret()
    {
        const string original = "one\ntwo\nthree";
        EditContext colored = Edits.ThenColor(Marked("«one\ntwo\nthree»"), Fill, "yellow");
        EditContext caret = colored with { Selection = TextRange.At(new TextPosition(1, 30)) };

        Edits.RunColor(caret, Fill, null).ShouldBe(original);
    }

    [Fact]
    public void Both_kinds_on_and_both_off_gives_back_the_original()
    {
        EditContext red = Edits.ThenColor(Marked("say «this»"), Text, "red");
        EditContext both = Edits.ThenColor(red, Fill, "yellow");
        EditContext caret = both with { Selection = TextRange.At(both.Selection.Start) };

        string uncolored = Edits.RunColor(Edits.ThenColor(caret, Text, null) with { Selection = caret.Selection }, Fill, null);

        uncolored.ShouldBe("say this");
    }
}
