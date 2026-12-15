// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// Go to Reference: every element a document can navigate within itself, both ways. Each test
/// puts the caret on a marked place - <c>|</c> in the text, which is taken out before resolving -
/// and checks where the answer lands by the text found there.
/// </summary>
public class ReferenceResolverTests
{
    /// <summary>Resolves with the caret where <c>|</c> is, and returns the answer and the clean text.</summary>
    private static (ReferenceAnswer Answer, string Text) At(string marked, string? path = null, int index = 0)
    {
        int caret = marked.IndexOf('|', StringComparison.Ordinal);
        caret.ShouldBeGreaterThanOrEqualTo(0, "the test text needs a | for the caret");

        string text = marked.Remove(caret, 1);
        int line = text[..caret].Count(c => c == '\n');
        int column = caret - (text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1);

        if (caret == 0)
        {
            column = 0;
        }

        return (ReferenceResolver.Resolve(text, line, column, path, index), text);
    }

    /// <summary>The text of the line the answer lands on, from the answer's column.</summary>
    private static string Landed((ReferenceAnswer Answer, string Text) result)
    {
        result.Answer.Target.ShouldNotBeNull(result.Answer.Message);

        string[] lines = result.Text.Split('\n');
        return lines[result.Answer.Target.Line][result.Answer.Target.Column..];
    }

    [Fact]
    public void A_footnote_reference_goes_to_its_definition() =>
        Landed(At("A claim.[^no|te]\n\nMore.\n\n[^note]: The source.")).ShouldStartWith("[^note]:");

    [Fact]
    public void A_footnote_definition_goes_back_to_each_reference_in_turn()
    {
        const string text = "One[^n].\n\nTwo[^n].\n\n[^|n]: Said twice.";

        var first = At(text);
        var second = At(text, index: 1);
        var wrapped = At(text, index: 2);

        first.Answer.Count.ShouldBe(2);
        first.Answer.Target!.Line.ShouldBe(0);
        second.Answer.Target!.Line.ShouldBe(2);
        wrapped.Answer.Target!.Line.ShouldBe(0);
    }

    [Fact]
    public void A_footnote_with_no_definition_says_so() =>
        At("A claim.[^mis|sing]").Answer.Message.ShouldBe(ReferenceResolver.FootnoteHasNoDefinition);

    [Theory]
    [InlineData("See [the gu|ide][g].\n\n[g]: https://example.com")]
    [InlineData("See [g|][].\n\n[g]: https://example.com")]
    [InlineData("See [g|].\n\n[g]: https://example.com")]
    [InlineData("See ![a pict|ure][g].\n\n[g]: picture.png")]
    public void A_reference_link_goes_to_its_definition(string text) =>
        Landed(At(text)).ShouldStartWith("[g]:");

    [Fact]
    public void A_reference_label_matches_without_regard_to_case() =>
        Landed(At("See [the guide][Big  Guide|].\n\n[big guide]: https://example.com")).ShouldStartWith("[big guide]:");

    [Fact]
    public void A_link_definition_goes_back_to_its_uses()
    {
        var answer = At("See [one][g] and [two][g].\n\n[|g]: https://example.com").Answer;

        answer.Count.ShouldBe(2);
        answer.Target!.Line.ShouldBe(0);
    }

    [Fact]
    public void A_reference_link_with_no_definition_says_so() =>
        At("See [the gu|ide][nowhere].").Answer.Message.ShouldBe(ReferenceResolver.LinkHasNoDefinition);

    [Fact]
    public void A_definition_nobody_uses_says_so() =>
        At("Text.\n\n[|g]: https://example.com").Answer.Message.ShouldBe(ReferenceResolver.NothingUsesThis);

    [Fact]
    public void An_anchor_link_goes_to_the_heading_its_slug_names() =>
        Landed(At("Go to [the end](#the-l|ast-part).\n\n## The Last Part\n\nText.")).ShouldStartWith("## The Last Part");

    [Fact]
    public void An_anchor_link_goes_to_an_explicit_heading_id() =>
        Landed(At("Go [there](#sh|ort).\n\n## A Long Heading {#short}")).ShouldStartWith("## A Long Heading");

    [Fact]
    public void An_anchor_matches_in_another_case_when_nothing_matches_exactly() =>
        Landed(At("Go [there](#The-L|ast).\n\n## The last")).ShouldStartWith("## The last");

    [Fact]
    public void Duplicate_headings_resolve_by_their_numbered_slugs()
    {
        var result = At("Go [second](#notes-|1).\n\n## Notes\n\n## Notes");

        result.Answer.Target!.Line.ShouldBe(4);
    }

    [Fact]
    public void An_anchor_link_goes_to_a_generic_attribute_block() =>
        Landed(At("Go [there](#spec|ial).\n\n::: {#special}\nInside.\n:::")).ShouldStartWith(":::");

    [Theory]
    [InlineData("Go [there](#glo|ss).\n\n<a id=\"gloss\"></a>**Gloss** - a word.")]
    [InlineData("Go [there](#glo|ss).\n\n<div id=\"gloss\">\nText\n</div>")]
    [InlineData("Go [there](#glo|ss).\n\nA <a name=\"gloss\"></a>word.")]
    public void An_anchor_link_goes_to_a_raw_html_anchor(string text) =>
        Landed(At(text)).ShouldStartWith(text.Contains("name=", StringComparison.Ordinal) ? "name=" : "id=");

    [Fact]
    public void A_raw_html_link_to_an_anchor_is_followed() =>
        Landed(At("<a hr|ef=\"#end\">End</a>\n\n## End")).ShouldStartWith("## End");

    [Fact]
    public void A_dead_anchor_uses_link_checkings_wording() =>
        At("Go [there](#nowh|ere).").Answer.Message.ShouldBe(ReferenceResolver.NothingNamed("nowhere"));

    [Fact]
    public void A_heading_goes_back_to_each_link_to_it()
    {
        const string text = "[a](#end) and\nthen [b](#end).\n\n## E|nd";

        var answer = At(text).Answer;

        answer.Count.ShouldBe(2);
        answer.Target!.Line.ShouldBe(0);
        At(text, index: 1).Answer.Target!.Line.ShouldBe(1);
    }

    [Fact]
    public void A_heading_nobody_links_to_says_so() =>
        At("## Al|one\n\nText.").Answer.Message.ShouldBe(ReferenceResolver.NothingLinksHere);

    [Fact]
    public void A_link_inside_a_heading_resolves_the_link_not_the_heading() =>
        Landed(At("## See [below](#be|low)\n\n## Below")).ShouldStartWith("## Below");

    [Fact]
    public void A_definition_whose_address_is_an_anchor_goes_forward_from_the_address_and_back_from_the_label()
    {
        const string forward = "Use [x][d].\n\n[d]: #ta|rget\n\n## Target";
        const string back = "Use [x][d].\n\n[|d]: #target\n\n## Target";

        Landed(At(forward)).ShouldStartWith("## Target");
        At(back).Answer.Target!.Line.ShouldBe(0);
    }

    [Theory]
    [InlineData("Go [there](Notes.md#|end).\n\n## End")]
    [InlineData("Go [there](./notes.md#|end).\n\n## End")]
    [InlineData("Go [there](<Notes.md#|end>).\n\n## End")]
    [InlineData("Go [there](No%74es.md#|end).\n\n## End")]
    public void A_link_to_this_same_file_by_path_is_an_anchor(string text) =>
        Landed(At(text, Path.Combine(Path.GetTempPath(), "Notes.md"))).ShouldStartWith("## End");

    [Fact]
    public void A_link_to_this_file_with_no_fragment_goes_to_the_top()
    {
        var answer = At("Intro.\n\nBack to [the top](Notes|.md).", Path.Combine(Path.GetTempPath(), "Notes.md")).Answer;

        answer.Target.ShouldNotBeNull();
        answer.Target.Line.ShouldBe(0);
        answer.Target.Column.ShouldBe(0);
    }

    [Fact]
    public void An_untitled_document_has_no_path_for_a_link_to_name() =>
        At("Go [there](Notes.md#|end).\n\n## End").Answer.Message.ShouldBe(ReferenceResolver.NothingHere);

    [Fact]
    public void A_link_to_another_file_goes_nowhere() =>
        At("Go [there](Other.md#|end).\n\n## End", Path.Combine(Path.GetTempPath(), "Notes.md"))
            .Answer.Message.ShouldBe(ReferenceResolver.NothingHere);

    [Fact]
    public void An_abbreviation_goes_to_its_definition_and_back()
    {
        const string text = "The HTML spec, and HTML again.\n\n*[HTML]: Hyper Text Markup Language";

        Landed(At("The HT|ML spec, and HTML again.\n\n*[HTML]: Hyper Text Markup Language")).ShouldStartWith("*[HTML]");

        var back = At(text.Replace("*[HTML]", "*[HT|ML]", StringComparison.Ordinal)).Answer;
        back.Count.ShouldBe(2);
        back.Target!.Line.ShouldBe(0);
    }

    [Theory]
    [InlineData("Code `[x](#en|d)` here.\n\n## End")]
    [InlineData("```\n[x](#en|d)\n```\n\n## End")]
    [InlineData("Code `[^no|te]` here.")]
    public void Nothing_inside_code_is_a_reference(string text) =>
        At(text).Answer.Message.ShouldBe(ReferenceResolver.NothingHere);

    [Fact]
    public void Plain_text_is_nothing_to_go_to() =>
        At("Just some wo|rds.").Answer.Message.ShouldBe(ReferenceResolver.NothingHere);

    [Fact]
    public void A_link_in_the_second_line_of_a_paragraph_lands_at_the_right_column()
    {
        var result = At("First line of a paragraph\nand then [a link](#en|d) here.\n\nOne[^n].\n\n## End\n\n[^n]: Note.");

        Landed(result).ShouldStartWith("## End");

        // And back again: from the heading to the link, at the link's own column.
        var back = At("First line of a paragraph\nand then [a link](#end) here.\n\n## E|nd");
        back.Answer.Target!.Line.ShouldBe(1);
        Landed(back).ShouldStartWith("[a link](#end)");
    }

    [Fact]
    public void Windows_line_endings_keep_columns_right() =>
        Landed(At("Intro.\r\nSee [it](#en|d).\r\n\r\n## End\r\n")).ShouldStartWith("## End");

    // ------------------------------------------------------------ next use (Shift+F12)

    /// <summary>Go to Next Use with the caret where <c>|</c> is, optionally after another place.</summary>
    private static (ReferenceAnswer Answer, string Text) Next(string marked, int afterLine = -1, int afterColumn = 0)
    {
        int caret = marked.IndexOf('|', StringComparison.Ordinal);
        string text = marked.Remove(caret, 1);
        int line = text[..caret].Count(c => c == '\n');
        int column = caret == 0 ? 0 : caret - (text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1);

        return (ReferenceResolver.NextUse(text, line, column, null, afterLine, afterColumn), text);
    }

    private const string ThreeUses = "One[^n].\n\nTwo[^n].\n\nThree[^n].\n\n[^n]: Said three times.";

    [Fact]
    public void Next_use_from_a_definition_is_the_first_use()
    {
        var result = Next(ThreeUses.Replace("[^n]: Said", "[^|n]: Said", StringComparison.Ordinal));

        result.Answer.Target!.Line.ShouldBe(0);
        result.Answer.Index.ShouldBe(0);
        result.Answer.Count.ShouldBe(3);
    }

    [Fact]
    public void Next_use_from_a_use_is_the_one_after_it()
    {
        var result = Next("One[^n].\n\nTwo[^|n].\n\nThree[^n].\n\n[^n]: Said three times.");

        result.Answer.Target!.Line.ShouldBe(4);
        result.Answer.Index.ShouldBe(2);
    }

    [Fact]
    public void Next_use_from_the_last_use_wraps_to_the_first()
    {
        var result = Next("One[^n].\n\nTwo[^n].\n\nThree[^|n].\n\n[^n]: Said three times.");

        result.Answer.Target!.Line.ShouldBe(0);
        result.Answer.Index.ShouldBe(0);
    }

    [Fact]
    public void Next_use_after_a_place_steps_from_there_and_wraps()
    {
        string definition = ThreeUses.Replace("[^n]: Said", "[^|n]: Said", StringComparison.Ordinal);

        Next(definition, afterLine: 0, afterColumn: 3).Answer.Target!.Line.ShouldBe(2);
        Next(definition, afterLine: 4, afterColumn: 5).Answer.Target!.Line.ShouldBe(0);
    }

    [Fact]
    public void Next_use_of_the_only_use_says_so() =>
        Next("Once[^|n].\n\n[^n]: Said once.").Answer.Message.ShouldBe(ReferenceResolver.OnlyUse);

    [Fact]
    public void Next_use_of_an_unused_definition_says_so() =>
        Next("Text.\n\n[^|n]: Never used.").Answer.Message.ShouldBe(ReferenceResolver.NothingUsesThis);

    [Fact]
    public void Next_use_steps_the_links_to_a_heading_from_one_of_them()
    {
        var result = Next("See [a](#en|d).\n\nAnd [b](#end).\n\n## End\n");

        result.Answer.Target!.Line.ShouldBe(2);
        result.Answer.Count.ShouldBe(2);
    }

    [Fact]
    public void Next_use_from_a_heading_is_the_first_link_to_it() =>
        Next("See [a](#end).\n\nAnd [b](#end).\n\n## E|nd\n").Answer.Target!.Line.ShouldBe(0);

    [Fact]
    public void Next_use_steps_reference_links_and_abbreviations()
    {
        Next("[one][x] and [two][x].\n\n[x|]: https://example.com").Answer.Count.ShouldBe(2);
        Next("HT|ML here and HTML there.\n\n*[HTML]: HyperText Markup Language").Answer.Target!.Column.ShouldBe(14);
    }

    [Fact]
    public void Go_to_reference_on_an_unused_footnote_definition_says_nothing_uses_it() =>
        At("Text.\n\n[^|n]: Never used.").Answer.Message.ShouldBe(ReferenceResolver.NothingUsesThis);

    [Fact]
    public void Next_use_on_plain_text_says_nothing_here() =>
        Next("Just| text.").Answer.Message.ShouldBe(ReferenceResolver.NothingHere);
}
