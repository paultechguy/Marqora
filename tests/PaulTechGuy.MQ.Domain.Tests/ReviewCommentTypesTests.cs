// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// The five comment types' names: the label a reader sees, the token a page carries, and the
/// sidebar's tally. Their colors are held to contrast in the Themes tests, beside the formula.
/// </summary>
public sealed class ReviewCommentTypesTests
{
    [Fact]
    public void The_menu_runs_from_info_to_critical_and_the_summary_the_other_way()
    {
        ReviewCommentTypes.All.ShouldBe([
            ReviewCommentType.Info, ReviewCommentType.Suggestion, ReviewCommentType.NeedsReply,
            ReviewCommentType.Important, ReviewCommentType.Critical]);

        ReviewCommentTypes.MostUrgentFirst.ShouldBe(ReviewCommentTypes.All.Reverse());
    }

    [Fact]
    public void Labels_are_the_words_a_reader_sees() =>
        ReviewCommentTypes.All.Select(ReviewCommentTypes.Label)
            .ShouldBe(["Info", "Suggestion", "Needs reply", "Important", "Critical"]);

    /// <summary>A token goes into ids, attributes and selectors unescaped, so it is plain and unique.</summary>
    [Fact]
    public void Tokens_are_unique_plain_and_parse_back()
    {
        IEnumerable<string> tokens = ReviewCommentTypes.All.Select(ReviewCommentTypes.Token);

        tokens.ShouldBeUnique();
        tokens.ShouldAllBe(t => System.Text.RegularExpressions.Regex.IsMatch(t, "^[a-z]+(-[a-z]+)*$"));

        foreach (ReviewCommentType type in ReviewCommentTypes.All)
        {
            ReviewCommentTypes.TryParse(ReviewCommentTypes.Token(type), out ReviewCommentType back).ShouldBeTrue();
            back.ShouldBe(type);
        }
    }

    /// <summary>A token is written by Marqora, so anything else - a later build's type, a typo - is not one.</summary>
    [Theory]
    [InlineData("praise")]
    [InlineData("Critical")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_is_not_a_token_and_reads_as_info(string? token)
    {
        ReviewCommentTypes.TryParse(token, out _).ShouldBeFalse();
        ReviewCommentTypes.Parse(token).ShouldBe(ReviewCommentType.Info);
    }

    [Fact]
    public void The_tally_names_the_types_that_are_not_info_most_urgent_first()
    {
        ReviewCommentType[] types =
        [
            ReviewCommentType.Important, ReviewCommentType.Info, ReviewCommentType.Critical,
            ReviewCommentType.Important, ReviewCommentType.Info, ReviewCommentType.NeedsReply,
            ReviewCommentType.Critical, ReviewCommentType.Important,
        ];

        ReviewCommentTypes.Tally(types).ShouldBe("2 Critical · 3 Important · 1 Needs reply");
    }

    /// <summary>Most reviews are all Info, and their status line reads as it always has.</summary>
    [Fact]
    public void A_review_of_only_info_has_no_tally()
    {
        ReviewCommentTypes.Tally([ReviewCommentType.Info, ReviewCommentType.Info]).ShouldBeEmpty();
        ReviewCommentTypes.Tally([]).ShouldBeEmpty();
    }

    [Fact]
    public void A_blend_is_opaque_and_runs_from_the_color_under_to_the_color_on_top()
    {
        ReviewCommentTypes.Blend("#000000", "#ffffff", 0).ShouldBe("#ffffff");
        ReviewCommentTypes.Blend("#000000", "#ffffff", 1).ShouldBe("#000000");
        ReviewCommentTypes.Blend("#3f8f98", "#ffffff", 0.22).ShouldBe("#d5e6e8");
    }
}
