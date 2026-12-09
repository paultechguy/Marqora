// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// The shared page's comment types: the filter chips, the rules that make them work, the line a
/// filtered print carries, and the summary. docs/ReviewCommentTypes-Plan.md, D7 and D8.
/// </summary>
public sealed class ReviewPageTypesTests
{
    private static readonly ReviewCommentType[] Mixed =
    [
        ReviewCommentType.Info,
        ReviewCommentType.Critical,
        ReviewCommentType.Info,
        ReviewCommentType.Suggestion,
    ];

    [Fact]
    public void A_page_of_one_type_has_no_filter()
    {
        ReviewCommentType[] info = [ReviewCommentType.Info, ReviewCommentType.Info];

        ReviewPage.FilterBar(info).ShouldBeEmpty();
        ReviewPage.FilterCss(info).ShouldBeEmpty();
        ReviewPage.PrintNotice(info).ShouldBeEmpty();
        ReviewPage.FilterBar([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_filter_has_a_ticked_chip_per_type_present_most_urgent_first()
    {
        string bar = ReviewPage.FilterBar(Mixed);

        bar.ShouldContain("id=\"mq-show-critical\"");
        bar.ShouldContain("id=\"mq-show-suggestion\"");
        bar.ShouldContain("id=\"mq-show-info\"");
        bar.ShouldNotContain("mq-show-important");
        bar.ShouldNotContain("mq-show-needs-reply");

        bar.IndexOf("mq-show-critical", StringComparison.Ordinal)
            .ShouldBeLessThan(bar.IndexOf("mq-show-suggestion", StringComparison.Ordinal));
        bar.IndexOf("mq-show-suggestion", StringComparison.Ordinal)
            .ShouldBeLessThan(bar.IndexOf("mq-show-info", StringComparison.Ordinal));

        // Every box starts ticked, and a browser restoring form state cannot reopen it filtered.
        bar.Split("type=\"checkbox\"").Length.ShouldBe(4);
        bar.Split(" checked ").Length.ShouldBe(4);
        bar.Split("autocomplete=\"off\"").Length.ShouldBe(4);

        bar.ShouldContain(">Info <span class=\"mq-filter-count\">2</span>");
        bar.ShouldContain(">Critical <span class=\"mq-filter-count\">1</span>");
    }

    [Fact]
    public void The_filter_rules_reach_the_boxes_through_the_bar_only()
    {
        string css = ReviewPage.FilterCss(Mixed);

        // An element of the document's own with the same id, never ticked, cannot hide a type.
        css.ShouldContain(".mq-review:has(.mq-review-filter > #mq-show-critical:not(:checked))");
        css.ShouldNotContain(":has(#mq-show-");

        css.ShouldContain(".mq-sidenote[data-type=\"critical\"]");
        css.ShouldContain(".mq-summary-group[data-type=\"critical\"]");
        css.ShouldContain(".mq-comment-ref[data-type=\"critical\"]");
        css.ShouldNotContain("important");
    }

    [Fact]
    public void Paper_says_which_types_it_leaves_out()
    {
        string notice = ReviewPage.PrintNotice(Mixed);

        notice.ShouldContain("<span data-type=\"critical\">Critical</span>");
        notice.ShouldContain("<span data-type=\"info\">Info</span>");
        ReviewPage.FilterCss(Mixed).ShouldContain("@media print");
        ReviewPage.TypeCss(0).ShouldContain(".mq-review-print-notice { display: none; }");
    }

    [Fact]
    public void Type_colors_come_from_the_light_palette()
    {
        string css = ReviewPage.TypeCss(0);

        foreach (ReviewCommentType type in ReviewCommentTypes.All)
        {
            css.ShouldContain($"--mq-comment-{ReviewCommentTypes.Token(type)}: {ReviewCommentTypes.LightHex(type)};");
            css.ShouldNotContain(ReviewCommentTypes.DarkHex(type));
        }

        ReviewPage.TypeCss(760).ShouldContain("max-width: calc(760px + var(--mq-note-width) + var(--mq-note-gap));");
    }

    [Fact]
    public void No_comments_no_summary()
    {
        ReviewPage.Summary([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_summary_groups_by_type_most_urgent_first_in_reading_order()
    {
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(1, ReviewCommentType.Info, "first", "note one", false, true),
            new ReviewSummaryEntry(2, ReviewCommentType.Critical, "second", "note two", false, true),
            new ReviewSummaryEntry(3, ReviewCommentType.Info, "third", "note three", false, true),
        ]);

        summary.ShouldStartWith("<details class=\"mq-review-summary\">");
        summary.ShouldNotContain("<details open");
        summary.ShouldContain(">Critical (1)<");
        summary.ShouldContain(">Info (2)<");
        summary.IndexOf("Critical (1)", StringComparison.Ordinal)
            .ShouldBeLessThan(summary.IndexOf("Info (2)", StringComparison.Ordinal));
        summary.IndexOf("href=\"#mq-note-1\"", StringComparison.Ordinal)
            .ShouldBeLessThan(summary.IndexOf("href=\"#mq-note-3\"", StringComparison.Ordinal));
    }

    [Fact]
    public void The_summary_shows_notes_plain_encoded_and_cut()
    {
        string longNote = "**Bold** <b>tag</b> " + new string('x', 200);
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(1, ReviewCommentType.Important, new string('q', 100), longNote, false, true),
        ]);

        summary.ShouldContain("Bold &lt;b&gt;tag&lt;/b&gt;");
        summary.ShouldNotContain("**");
        summary.ShouldNotContain(new string('x', 150));
        summary.ShouldContain(new string('q', ReviewPage.SummaryQuoteLength) + "…");
        summary.ShouldNotContain(new string('q', ReviewPage.SummaryQuoteLength + 1));
    }

    [Fact]
    public void A_comment_not_on_the_page_is_listed_whole_without_a_link()
    {
        string longNote = new('y', 200);
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(4, ReviewCommentType.Info, "gone", longNote, false, false),
        ]);

        summary.ShouldNotContain("href=");
        summary.ShouldContain("(not on the page)");
        summary.ShouldContain(longNote);
    }

    [Fact]
    public void A_cut_never_splits_an_emoji()
    {
        string quote = new string('a', ReviewPage.SummaryQuoteLength - 1) + "👍🏽 and more";
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(1, ReviewCommentType.Info, quote, "n", false, true),
        ]);

        // The encoder writes an emoji as entities: both halves of the thumb and its skin tone, then the cut.
        summary.ShouldContain("&#128077;&#127997;…");
    }

    [Fact]
    public void A_diagram_is_named_by_its_type()
    {
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(1, ReviewCommentType.Info, "flowchart", "n", true, true),
        ]);

        summary.ShouldContain("<q>Diagram (flowchart)</q>");
    }

    [Fact]
    public void A_note_reached_by_a_link_flashes_and_fades_unless_motion_is_reduced()
    {
        string css = ReviewPage.Css(0);

        css.ShouldContain("@keyframes mq-note-flash");
        css.ShouldContain("animation: mq-note-flash 2.6s ease-in-out;");
        css.ShouldContain("@media (prefers-reduced-motion: reduce)");
    }

    [Fact]
    public void A_placed_comment_is_one_link_from_number_to_note()
    {
        string summary = ReviewPage.Summary(
        [
            new ReviewSummaryEntry(2, ReviewCommentType.Info, "passage", "the note", false, true),
        ]);

        summary.ShouldContain("<a class=\"mq-summary-link\" href=\"#mq-note-2\"><span class=\"mq-summary-number\">2</span> <q>passage</q> - the note</a>");
    }
}
