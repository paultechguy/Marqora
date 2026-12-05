// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;
using static PaulTechGuy.MQ.Editing.Tests.MarkedText;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>
/// The format painter's editing side (docs/TextColor-Plan.md, section 8, FP-1): what a copy
/// reads (P3) and what a paste writes (P2). The paste is the color command with both kinds set,
/// so ColorTests already covers the runs, the group rule and the refusals; these pin what is
/// new. ¦ is the caret, « and » the ends of a selection.
/// </summary>
public class PainterTests
{
    private const string Red = "<span class=\"mq-red\">";

    private const string Blue = "<span class=\"mq-blue\">";

    private const string Yellow = "<span class=\"mq-bg-yellow\">";

    private const string RedOnYellow = "<span class=\"mq-red mq-bg-yellow\">";

    private const string End = "</span>";

    private const string NoColors = "There are no colors here to copy.";

    private const string InProtectedBlock = "Color can't go in a code block, a diagram, a math block, front matter or an HTML block.";

    private const string Crossing = "The selection crosses other formatting. Select inside it or all of it.";

    private static readonly DocumentColors RedOnYellowColors = new("red", "yellow");

    private static readonly DocumentColors PlainRed = new("red", null);

    private static ColorReading Read(string marked) => Edits.ReadColors(Marked(marked));

    private static string Paint(string marked, DocumentColors colors) => Edits.RunPaint(Marked(marked), colors);

    // ---------------------------------------------------------------- copy, at the caret

    [Theory]
    [InlineData("a <span class=\"mq-red mq-bg-yellow\">wa¦rm</span> b")]
    [InlineData("a ¦<span class=\"mq-red mq-bg-yellow\">warm</span> b")]
    [InlineData("a <span class=\"mq-red mq-bg-yellow\">warm</span>¦ b")]
    [InlineData("a <span class=\"mq-red mq-bg-¦yellow\">warm</span> b")]
    public void The_caret_in_or_at_the_edge_of_a_phrase_copies_its_colors(string marked)
    {
        Read(marked).Colors.ShouldBe(RedOnYellowColors);
    }

    [Fact]
    public void Between_two_phrases_that_touch_the_left_one_is_copied()
    {
        Read($"{Red}one{End}¦{Blue}two{End}").Colors.ShouldBe(PlainRed);
    }

    /// <summary>The words wear both spans' colors, so both are copied, not the inner span's alone.</summary>
    [Fact]
    public void Inside_nested_spans_the_innermost_of_each_kind_is_copied()
    {
        Read($"{Yellow}a {Red}r¦ed{End} b{End}").Colors.ShouldBe(RedOnYellowColors);
        Read($"{RedOnYellow}a {Blue}bl¦ue{End} b{End}").Colors.ShouldBe(new DocumentColors("blue", "yellow"));
    }

    /// <summary>No eraser: a stray copy from plain text must not arm a paste that strips colors (P3).</summary>
    [Theory]
    [InlineData("plain te¦xt")]
    [InlineData("a <span style=\"color:red\">sty¦led</span> b")]
    [InlineData("a <span class=\"mq-red\" id=\"x\">ta¦gged</span> b")]
    [InlineData("a <span class=\"warm\">ow¦n</span> b")]
    [InlineData("¦")]
    public void Plain_text_or_an_authors_own_span_is_refused(string marked)
    {
        ColorReading reading = Read(marked);

        reading.Colors.ShouldBeNull();
        reading.Refusal.ShouldBe(NoColors);
    }

    [Fact]
    public void A_span_in_a_code_block_is_literal_text_and_is_refused()
    {
        Read("```\na <span class=\"mq-red\">r¦ed</span>\n```").Refusal.ShouldBe(InProtectedBlock);
    }

    /// <summary>The preview drops a text color inside a highlight (D3); the copy reads what is written.</summary>
    [Fact]
    public void Inside_a_highlight_the_classes_are_read_as_written()
    {
        Read($"=={Red}r¦ed{End}==").Colors.ShouldBe(PlainRed);
    }

    // ------------------------------------------------------------- copy, a selection

    [Fact]
    public void A_selection_copies_its_first_character_of_text()
    {
        Read($"«{Red}red{End} then {Blue}blue{End}»").Colors.ShouldBe(PlainRed);
        Read($"plain «then {Red}red{End}»").Refusal.ShouldBe(NoColors);
    }

    [Fact]
    public void A_selection_starting_in_a_prefix_reads_from_the_text_after_it()
    {
        Read($"«- [ ] {RedOnYellow}task{End}»").Colors.ShouldBe(RedOnYellowColors);
        Read($"«> {Blue}quoted{End}»").Colors.ShouldBe(new DocumentColors("blue", null));
    }

    [Fact]
    public void A_selection_starting_on_a_line_with_nothing_to_color_moves_on()
    {
        Read($"«\n---\n{Red}after{End}»").Colors.ShouldBe(PlainRed);
        Read($"«> [!NOTE]\n> {Red}inside{End}»").Colors.ShouldBe(PlainRed);
    }

    [Fact]
    public void In_a_table_row_the_first_cell_is_read_not_the_pipe()
    {
        Read($"| A | B |\n| --- | --- |\n«| {Blue}one{End} | two |»").Colors.ShouldBe(new DocumentColors("blue", null));
    }

    [Fact]
    public void A_selection_starting_in_a_code_block_is_refused()
    {
        Read($"```\n«code\n```\n{Red}after{End}»").Refusal.ShouldBe(InProtectedBlock);
    }

    // ------------------------------------------------------------------------- paste

    /// <summary>A paste replaces both kinds: the target ends up with exactly what was copied (P2).</summary>
    [Fact]
    public void A_paste_gives_the_selection_exactly_the_copied_colors()
    {
        Paint("a «word» b", RedOnYellowColors).ShouldBe($"a {RedOnYellow}word{End} b");
        Paint($"a {Blue}bl¦ue{End} b", RedOnYellowColors).ShouldBe($"a {RedOnYellow}blue{End} b");
    }

    [Fact]
    public void Plain_red_takes_the_targets_background_off()
    {
        Paint($"a {Yellow}hi¦ghlit{End} b", PlainRed).ShouldBe($"a {Red}highlit{End} b");
    }

    [Fact]
    public void A_paste_at_the_caret_in_plain_text_colors_the_word()
    {
        Paint("hel¦lo world", RedOnYellowColors).ShouldBe($"{RedOnYellow}hello{End} world");
    }

    /// <summary>Plain red over the middle of a red-on-yellow phrase leaves a gap in the yellow.</summary>
    [Fact]
    public void A_paste_inside_a_phrase_splits_it()
    {
        Paint($"{RedOnYellow}one «two» three{End}", PlainRed)
            .ShouldBe($"{RedOnYellow}one {End}{Red}two{End}{RedOnYellow} three{End}");
    }

    [Fact]
    public void A_whole_note_is_painted_from_its_middle_line()
    {
        string note = $"{Yellow}first{End}\n{Yellow}mid¦dle{End}\n{Yellow}last{End}";

        Paint(note, RedOnYellowColors)
            .ShouldBe($"{RedOnYellow}first{End}\n{RedOnYellow}middle{End}\n{RedOnYellow}last{End}");
    }

    [Fact]
    public void A_paste_that_would_cross_bold_is_refused()
    {
        Edits.Paint(Marked("a **bo«ld** b»"), RedOnYellowColors).Refusal.ShouldBe(Crossing);
    }

    [Fact]
    public void A_paste_onto_the_same_colors_changes_nothing()
    {
        Edits.Paint(Marked($"a {RedOnYellow}sa¦me{End} b"), RedOnYellowColors).Edits.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("crimson", null)]
    [InlineData(null, "teal")]
    public void Empty_colors_or_a_name_outside_the_palette_change_nothing(string? text, string? fill)
    {
        Edits.Paint(Marked("a «word» b"), new DocumentColors(text, fill)).Edits.ShouldBeEmpty();
    }

    /// <summary>The copy and the paste agree: what is read off one phrase paints another the same.</summary>
    [Fact]
    public void What_is_copied_paints_the_same_colors_elsewhere()
    {
        DocumentColors copied = Read($"{RedOnYellow}so¦urce{End} and target").Colors!;

        Paint($"{RedOnYellow}source{End} and «target»", copied)
            .ShouldBe($"{RedOnYellow}source{End} and {RedOnYellow}target{End}");
    }
}
