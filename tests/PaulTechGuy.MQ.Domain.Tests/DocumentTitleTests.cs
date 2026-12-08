// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

public class DocumentTitleTests
{
    // ------------------------------------------------------------ accepted

    [Theory]
    [InlineData("Quarterly Report")]
    [InlineData("Q3: Plan / Budget")]
    [InlineData("\"Draft\" <v2> | 50% * notes?")]
    [InlineData("Release 1.0.43 - what's new")]
    [InlineData("A")]
    public void Ordinary_text_and_punctuation_are_accepted(string typed)
    {
        DocumentTitle.Problem(typed).ShouldBeNull();
        DocumentTitle.IsValid(typed).ShouldBeTrue();
    }

    /// <summary>Accented letters, a dash and a non-Latin script, built from code points so the source stays plain ASCII.</summary>
    [Theory]
    [InlineData(0x00E9)] // e acute
    [InlineData(0x00FC)] // u umlaut
    [InlineData(0x2014)] // em dash
    [InlineData(0x201C)] // left double quote
    [InlineData(0x65E5)] // CJK ideograph
    [InlineData(0x00A9)] // copyright sign
    public void Letters_and_symbols_from_other_languages_are_accepted(int codePoint)
    {
        DocumentTitle.Problem("Caf" + char.ConvertFromUtf32(codePoint) + " notes").ShouldBeNull();
    }

    [Fact]
    public void A_name_of_exactly_the_limit_is_accepted()
    {
        DocumentTitle.Problem(new string('x', DocumentTitle.MaxLength)).ShouldBeNull();
    }

    [Fact]
    public void Spaces_at_either_end_are_trimmed_rather_than_refused()
    {
        DocumentTitle.Problem("  Report  ").ShouldBeNull();
        DocumentTitle.Clean("  Report  ").ShouldBe("Report");
    }

    [Fact]
    public void Trailing_spaces_do_not_count_toward_the_limit()
    {
        DocumentTitle.Problem(new string('x', DocumentTitle.MaxLength) + "   ").ShouldBeNull();
    }

    // ------------------------------------------------------------ refused

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void An_empty_name_is_refused(string? typed)
    {
        DocumentTitle.Problem(typed).ShouldBe("Enter a document name.");
    }

    [Fact]
    public void A_name_over_the_limit_is_refused_and_says_how_long_it_is()
    {
        string problem = DocumentTitle.Problem(new string('x', DocumentTitle.MaxLength + 1)).ShouldNotBeNull();

        problem.ShouldContain(DocumentTitle.MaxLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
        problem.ShouldContain((DocumentTitle.MaxLength + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0x0009)] // tab
    [InlineData(0x000A)] // line feed
    [InlineData(0x000D)] // carriage return
    public void Tabs_and_line_breaks_are_refused(int codePoint)
    {
        DocumentTitle.Problem("One" + char.ConvertFromUtf32(codePoint) + "Two")
            .ShouldBe("Tabs and line breaks can't be used in a document name.");
    }

    [Theory]
    [InlineData(0x0007)] // bell
    [InlineData(0x007F)] // delete
    [InlineData(0x200B)] // zero-width space
    [InlineData(0x202E)] // right-to-left override
    [InlineData(0xFEFF)] // byte order mark
    [InlineData(0xE000)] // private use
    [InlineData(0x2028)] // line separator
    public void Hidden_and_unprintable_characters_are_refused(int codePoint)
    {
        DocumentTitle.Problem("One" + char.ConvertFromUtf32(codePoint) + "Two")
            .ShouldNotBeNull()
            .ShouldContain("hidden or unprintable");
    }

    [Theory]
    [InlineData(0x1F600)] // grinning face
    [InlineData(0x1F4C4)] // page facing up
    public void Emoji_are_refused(int codePoint)
    {
        DocumentTitle.Problem("Report " + char.ConvertFromUtf32(codePoint))
            .ShouldBe("Emoji can't be used in a document name.");
    }

    [Fact]
    public void A_symbol_turned_into_an_emoji_by_a_variation_selector_is_refused()
    {
        // U+2764 (heavy black heart) is an ordinary symbol; U+FE0F asks for its emoji form.
        DocumentTitle.Problem("Love " + char.ConvertFromUtf32(0x2764) + char.ConvertFromUtf32(0xFE0F))
            .ShouldBe("Emoji can't be used in a document name.");
    }
}
