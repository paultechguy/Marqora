// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Exporting.Tests;

/// <summary>The button at a Folio's lower right, and the list of documents it opens.</summary>
public sealed class FolioJumpListTests
{
    [Fact]
    public void Every_document_is_listed_in_order_and_links_to_its_place_in_the_page()
    {
        string html = FolioJumpList.Markup(["First", "Second"]);

        int first = html.IndexOf($"<a href=\"#{Folio.FolioLinks.Anchor(0)}\">First</a>", StringComparison.Ordinal);
        int second = html.IndexOf($"<a href=\"#{Folio.FolioLinks.Anchor(1)}\">Second</a>", StringComparison.Ordinal);

        first.ShouldBeGreaterThan(0);
        second.ShouldBeGreaterThan(first);
    }

    [Fact]
    public void One_document_has_nothing_to_jump_between()
    {
        FolioJumpList.Markup(["Only"]).ShouldBeEmpty();
    }

    [Fact]
    public void A_title_cannot_add_markup_to_the_page()
    {
        string html = FolioJumpList.Markup(["<b>Bold</b> & co", "Second"]);

        html.ShouldContain("&lt;b&gt;Bold&lt;/b&gt; &amp; co");
        html.ShouldNotContain("<b>");
    }

    /// <summary>
    /// A click in the page has to leave the list open, so that a reader can copy from a document
    /// with it beside them. An ordinary popover closes on one; a manual one needs its own X.
    /// </summary>
    [Fact]
    public void It_stays_open_until_its_own_X_closes_it()
    {
        string html = FolioJumpList.Markup(["First", "Second"]);

        html.ShouldContain("<nav popover=\"manual\" id=\"mq-folio-jump\"");
        html.ShouldContain("popovertarget=\"mq-folio-jump\" popovertargetaction=\"hide\" aria-label=\"Close\"");
    }

    /// <summary>A Folio carries nothing a mail gateway would strip.</summary>
    [Fact]
    public void It_needs_no_script()
    {
        string html = FolioJumpList.Markup(["First", "Second"]);

        html.ShouldNotContain("<script", Case.Insensitive);
        html.ShouldNotContain("onclick", Case.Insensitive);
    }
}
