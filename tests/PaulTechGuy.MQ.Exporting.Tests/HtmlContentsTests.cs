// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Rendering;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Exporting.Tests;

/// <summary>
/// The contents list an HTML export can open with, built from a real parse so that the anchors
/// it links to are the ones Markdig actually wrote.
/// </summary>
public sealed partial class HtmlContentsTests
{
    private static readonly MarkdigMarkdownRenderer Renderer = new(NullLogger<MarkdigMarkdownRenderer>.Instance);

    private const string Report = """
        # Annual report

        ## Summary

        ### Highlights

        #### Third level down

        ##### Too deep to list

        ## Café & `<Costs>`

        ## Summary
        """;

    private static string ContentsOf(string markdown, HeadingNumbering numbering)
    {
        RenderedMarkdown rendered = Renderer.Render(markdown, numbering);

        return HtmlContents.Markup(rendered.Outline, numbering, rendered.Html)?.Markup ?? string.Empty;
    }

    [Fact]
    public void Every_link_lands_on_a_heading_the_page_carries()
    {
        RenderedMarkdown rendered = Renderer.Render(Report, HeadingNumbering.FromHeading2);
        string contents = HtmlContents.Markup(rendered.Outline, HeadingNumbering.FromHeading2, rendered.Html).ShouldNotBeNull().Markup;

        string[] targets = [.. Href().Matches(contents).Select(match => Uri.UnescapeDataString(match.Groups[1].Value))];

        targets.Length.ShouldBe(5);

        foreach (string target in targets)
        {
            rendered.Html.ShouldContain($"id=\"{target}\"");
        }

        // The repeated heading gets the second anchor, not a second link to the first.
        targets.Distinct().Count().ShouldBe(targets.Length);
    }

    [Fact]
    public void The_levels_follow_the_numbering_as_Word_and_the_PDF_do()
    {
        // Numbering off is read as starting at Heading 2: the H1 is the document's title. Three
        // levels from wherever the list starts.
        string off = ContentsOf(Report, HeadingNumbering.Off);
        off.ShouldNotContain("Annual report");
        off.ShouldContain("Highlights");
        off.ShouldNotContain("Too deep to list");

        string fromOne = ContentsOf(Report, HeadingNumbering.FromHeading1);
        fromOne.ShouldContain("Annual report");
        fromOne.ShouldNotContain("Third level down");

        string fromThree = ContentsOf(Report, HeadingNumbering.FromHeading3);
        fromThree.ShouldNotContain("Summary");
        fromThree.ShouldContain("Highlights");
        fromThree.ShouldContain("Too deep to list");
    }

    [Fact]
    public void A_numbered_heading_is_listed_with_its_number()
    {
        string contents = ContentsOf(Report, HeadingNumbering.FromHeading2);

        contents.ShouldContain(">1 Summary</a>");
        contents.ShouldContain(">1.1 Highlights</a>");
        contents.ShouldContain("class=\"mq-toc-2\"");
    }

    [Fact]
    public void A_heading_is_encoded_rather_than_read_as_markup()
    {
        string contents = ContentsOf(Report, HeadingNumbering.Off);

        contents.ShouldContain("&amp; &lt;Costs&gt;");
        contents.ShouldNotContain("<Costs>");
    }

    [Fact]
    public void Nothing_to_list_writes_nothing_rather_than_an_empty_title()
    {
        ContentsOf("# Only a title\n\nSome words.\n", HeadingNumbering.Off).ShouldBeEmpty();
        ContentsOf("No headings at all.\n", HeadingNumbering.Off).ShouldBeEmpty();
    }

    [Fact]
    public void A_heading_the_page_does_not_carry_is_left_out()
    {
        RenderedMarkdown rendered = Renderer.Render(Report, HeadingNumbering.Off);

        HtmlContents.Markup(rendered.Outline, HeadingNumbering.Off, "<p>An older page</p>").ShouldBeNull();
    }

    [Fact]
    public void The_list_opens_with_the_shared_title()
    {
        string contents = ContentsOf(Report, HeadingNumbering.Off);

        contents.ShouldStartWith("<nav class=\"mq-contents\" aria-label=\"Contents\">");
        contents.ShouldContain($"<div class=\"mq-contents-title\">{ContentsListing.Title}</div>");
    }

    [Fact]
    public void The_list_goes_after_the_title_and_its_opening_words()
    {
        const string markdown = "# Field guide\n\nWhat this guide is for.\n\n## Getting started\n\n## Install\n";
        RenderedMarkdown rendered = Renderer.Render(markdown, HeadingNumbering.Off);

        PageContents contents = HtmlContents.Markup(rendered.Outline, HeadingNumbering.Off, rendered.Html).ShouldNotBeNull();
        string page = HtmlContents.Place(rendered.Html, contents);

        int title = page.IndexOf("Field guide</h1>", StringComparison.Ordinal);
        int words = page.IndexOf("What this guide is for.", StringComparison.Ordinal);
        int list = page.IndexOf("<nav class=\"mq-contents\"", StringComparison.Ordinal);
        int section = page.IndexOf("<h2 id=\"getting-started\"", StringComparison.Ordinal);

        title.ShouldBeLessThan(words);
        words.ShouldBeLessThan(list);
        list.ShouldBeLessThan(section);
    }

    [Fact]
    public void A_listed_title_puts_the_list_at_the_top()
    {
        const string markdown = "# Field guide\n\n## Getting started\n";
        RenderedMarkdown rendered = Renderer.Render(markdown, HeadingNumbering.FromHeading1);

        PageContents contents = HtmlContents.Markup(rendered.Outline, HeadingNumbering.FromHeading1, rendered.Html).ShouldNotBeNull();

        HtmlContents.Place(rendered.Html, contents).ShouldStartWith("<nav class=\"mq-contents\"");
    }

    [Fact]
    public void A_list_whose_headings_are_not_found_goes_at_the_top()
    {
        var contents = new PageContents("<nav></nav>", ["elsewhere"]);

        HtmlContents.Place("<h2 id=\"setup\">Setup</h2>", contents).ShouldStartWith("<nav></nav>");

        // An anchor written by hand is not a heading, so on its own it is not a place to put the list.
        HtmlContents.Place("<p><a id=\"setup\"></a>Words</p><h2>Setup</h2>", contents with { BeforeAnchors = ["setup"] })
            .ShouldStartWith("<nav></nav>");
    }

    [Fact]
    public void A_hand_written_anchor_above_a_heading_does_not_hide_the_heading()
    {
        // The shape a document converted from Word or Google Docs has: the anchor, then the
        // heading under the same name. The list goes before the heading, not at the top.
        const string page = "<h1 id=\"guide\">Guide</h1><p><a id=\"history\"></a></p><h3 id=\"history\">History</h3>";

        string placed = HtmlContents.Place(page, new PageContents("<nav></nav>", ["history"]));

        placed.ShouldBe("<h1 id=\"guide\">Guide</h1><p><a id=\"history\"></a></p><nav></nav>" + Environment.NewLine + "<h3 id=\"history\">History</h3>");
    }

    [Fact]
    public void A_heading_that_cannot_be_placed_before_gives_way_to_the_next()
    {
        const string page = "<h1 id=\"guide\">Guide</h1><h2 id=\"setup\">Setup</h2>";

        string placed = HtmlContents.Place(page, new PageContents("<nav></nav>", ["gone", "setup"]));

        placed.ShouldStartWith("<h1 id=\"guide\">Guide</h1><nav></nav>");
    }

    [GeneratedRegex("href=\"#([^\"]*)\"")]
    private static partial Regex Href();
}
