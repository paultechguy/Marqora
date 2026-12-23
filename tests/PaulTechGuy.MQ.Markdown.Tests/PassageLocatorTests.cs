// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;
using Spot = PaulTechGuy.MQ.Markdown.PassageLocator.Spot;

namespace PaulTechGuy.MQ.Markdown.Tests;

/// <summary>
/// Preview text found again in its markdown. Each spot is what the preview reports: the block's
/// lines, the text in front of the selection, and the selection as it was shown.
/// </summary>
public sealed class PassageLocatorTests
{
    private static Spot At(int line, string before, string quote, int next = -1, int cell = -1, bool code = false, string after = "") =>
        new(line, next, cell, code, before, quote, after);

    private static (string Text, bool Exact) Select(string source, Spot first, Spot? last = null)
    {
        PassageLocator.Passage found = PassageLocator.Find(source, first, last ?? first);

        return (source[found.Start..found.End], found.Exact);
    }

    /// <summary>The words and not the markers around them; markers between the words come along.</summary>
    [Theory]
    [InlineData("Plain words here.", "Plain ", "words", "words")]
    [InlineData("A **bold** word", "A ", "bold", "bold")]
    [InlineData("A **bold** word", "A ", "bold word", "bold** word")]
    [InlineData("See [the guide](https://x.com/the-guide) now", "See ", "the guide", "the guide")]
    [InlineData("See [the guide](u) now", "", "See the guide now", "See [the guide](u) now")]
    [InlineData("Run `git log` now", "Run ", "git log", "git log")]
    [InlineData("Go to <https://x.com> now", "Go ", "to https://x.com now", "to <https://x.com> now")]
    [InlineData("A <span class=\"mq-red\">red</span> word", "", "A red word", "A <span class=\"mq-red\">red</span> word")]
    [InlineData("Use \\*stars\\* here", "Use ", "*stars*", "*stars\\*")]
    [InlineData("I like C++ a lot", "I like ", "C++", "C++")]
    [InlineData("Call snake_case now", "Call ", "snake_case", "snake_case")]
    [InlineData("one\ntwo three", "", "one two", "one\ntwo")]
    [InlineData("one\r\ntwo three", "", "one\ntwo", "one\r\ntwo")]
    [InlineData("> one\n> two", "", "one two", "one\n> two")]
    [InlineData("a word ", "a", " word ", "word")]
    public void Words_are_found_through_their_markup(string source, string before, string quote, string expected) =>
        Select(source, At(0, before, quote)).ShouldBe((expected, true));

    /// <summary>The one selected, however many there are, and whichever of them is in code or bold.</summary>
    [Theory]
    [InlineData("the cat, the dog, the end", "the cat, the dog, ", " end", 18)]
    [InlineData("the cat, the dog, the end", "the cat, ", " dog, the end", 9)]
    [InlineData("the `the` **the** end", "the the ", " end", 12)]
    [InlineData("- the the", "the ", "", 6)]
    [InlineData("![the](the.png) the", "", "", 16)]
    [InlineData("## [the](the) the", "the ", "", 14)]
    [InlineData("`List<the>` holds the", "List<", "> holds the", 6)]
    [InlineData("`List<the>` holds the", "List<the> holds ", "", 18)]
    [InlineData("a <the> the", "a ", "", 8)]
    public void The_right_one_of_several_is_chosen(string source, string before, string after, int expected)
    {
        Spot spot = At(0, before, "the", after: after);

        PassageLocator.Find(source, spot, spot).ShouldBe(new(expected, expected + 3, true));
    }

    /// <summary>
    /// The source has the word where the preview does not show it, so there is no telling which is
    /// meant: the block, never a confident wrong answer.
    /// </summary>
    [Theory]
    [InlineData("text[^note] and note", "text1 and ", "note")]
    [InlineData("&copy; copy it", "\u00A9 ", "copy")]
    [InlineData(":smile: smile", "\U0001F604 ", "smile")]
    public void A_word_the_source_has_more_of_selects_the_block(string source, string before, string quote) =>
        Select(source, At(0, before, quote)).ShouldBe((source, false));

    /// <summary>A list's own number is not on screen as text, so it is not the first "1".</summary>
    [Fact]
    public void The_marker_in_front_of_a_block_is_not_searched() =>
        PassageLocator.Find("1. 1 egg", At(0, "", "1"), At(0, "", "1")).Start.ShouldBe(3);

    /// <summary>A number written after a checkbox is text, at either end of a selection.</summary>
    [Fact]
    public void A_number_after_a_checkbox_is_text()
    {
        const string source = "- [ ] 5. Triple-click a paragraph.\n- [ ] 6. Drag from a list item.\n";

        Select(
            source,
            At(0, "5. Triple-", "click a paragraph.", next: 1),
            At(1, "", "6. Drag", after: " from a list item."))
            .ShouldBe(("click a paragraph.\n- [ ] 6. Drag", true));

        Select(source, At(0, "", "5. Triple", next: 1, after: "-click a paragraph.")).ShouldBe(("5. Triple", true));
    }

    /// <summary>The same word in every cell: the cell that was selected, not the first or a later row's.</summary>
    [Fact]
    public void A_cell_is_searched_alone()
    {
        const string source = "| a | b |\n| - | - |\n| Yes | Yes |\n| Yes | Yes |\n";

        PassageLocator.Find(source, At(2, "", "Yes", 3, cell: 1), At(2, "", "Yes", 3, cell: 1))
            .ShouldBe(new(28, 31, true));
    }

    /// <summary>Code is taken as it stands, and its fence is not part of it.</summary>
    [Theory]
    [InlineData("```js\njs **x**\n```", "", "js **x**", "js **x**")]
    [InlineData("```\na\n\nb\n```", "", "a\n\nb", "a\n\nb")]
    [InlineData("```\r\na\r\nb\r\n```", "", "a\nb", "a\r\nb")]
    [InlineData("> ```\n> a\n> b\n> ```", "", "a\nb", "a\n> b")]
    [InlineData("    a <b>\n    c", "a ", "<b>\nc", "<b>\n    c")]
    public void Code_is_found_as_written(string source, string before, string quote, string expected) =>
        Select(source, At(0, before, quote, code: true)).ShouldBe((expected, true));

    /// <summary>What cannot be found selects its own block's lines, and no one else's.</summary>
    [Theory]
    [InlineData("one\n\nHi :smile: there\nyou\n\nlast", 2, 5, "Hi :smile: there\nyou")]
    [InlineData("- one\n- two :smile:\n- three", 1, 2, "- two :smile:")]
    [InlineData("x\n\n$$\na\n$$\n\ny", 2, 6, "$$\na\n$$")]
    public void Words_not_found_select_the_block(string source, int line, int next, string expected) =>
        Select(source, At(line, "", "Hi \U0001F604 there", next)).ShouldBe((expected, false));

    /// <summary>A selection with nothing to search for, such as one through an equation.</summary>
    [Fact]
    public void An_empty_quote_selects_the_block() =>
        Select("a $x$ b\n\nc", At(0, "", "", 2)).ShouldBe(("a $x$ b", false));

    /// <summary>A fence that cannot be matched stops at its closing line.</summary>
    [Fact]
    public void A_code_block_ends_at_its_fence() =>
        Select("```\na\n\nb\n```\n[r]: u\n", At(0, "", "zzz", code: true)).ShouldBe(("```\na\n\nb\n```", false));

    /// <summary>Across blocks: from the first one's words to the last one's.</summary>
    [Fact]
    public void A_selection_across_blocks_runs_between_them() =>
        Select("# A **title**\n\npara\n\n- one two\n", At(0, "A ", "title", 2), At(4, "", "one"))
            .ShouldBe(("title**\n\npara\n\n- one", true));

    /// <summary>One end not found takes its block's edge, and the other keeps its place.</summary>
    [Fact]
    public void An_end_not_found_takes_the_edge_of_its_block() =>
        Select("one two\n\nx :a: y\n", At(0, "one ", "two", 2), At(2, "", "x \U0001F604"))
            .ShouldBe(("two\n\nx :a: y", false));

    /// <summary>A footnote shown last and written first.</summary>
    [Fact]
    public void Blocks_out_of_order_fall_back_to_the_first() =>
        Select("[^1]: note\n\nbody[^1]\n", At(2, "", "body"), At(0, "", "note", 2)).ShouldBe(("body[^1]", false));

    /// <summary>A preview a moment behind can name a line that is gone.</summary>
    [Fact]
    public void A_line_past_the_end_does_not_throw() =>
        Select("one", At(9, "", "zzz")).ShouldBe(("one", false));
}
