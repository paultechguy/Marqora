// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// A pair of equals signs inside a word is a comparison, not a highlight. ==text== marks only
/// when it opens and closes at a word's edge, as _ does for italics.
/// </summary>
public sealed class HighlightWithinWordTests
{
    private static readonly MarkdigMarkdownRenderer Renderer =
        new(NullLogger<MarkdigMarkdownRenderer>.Instance);

    private static string Html(string markdown) => Renderer.Render(markdown).Html;

    /// <summary>The line that was reported.</summary>
    [Fact]
    public void Two_comparisons_in_a_sentence_are_not_a_highlight()
    {
        string html = Html("3. POST drain; wait for processing==0 && inFlightSubmits==0 (30 min).\n");

        html.ShouldNotContain("<mark");
        html.ShouldContain("processing==0 &amp;&amp; inFlightSubmits==0");
    }

    [Theory]
    [InlineData("a==b==c")]
    [InlineData("x==1 and y==2")]
    public void Equals_inside_words_stay_literal(string markdown) =>
        Html(markdown + "\n").ShouldNotContain("<mark");

    [Theory]
    [InlineData("Keep ==this== yellow.", "<mark>this</mark>")]
    [InlineData("==whole line==", "<mark>whole line</mark>")]
    [InlineData("(==in parentheses==)", "<mark>in parentheses</mark>")]
    [InlineData("==**bold**== inside", "<mark><strong>bold</strong></mark>")]
    [InlineData("end of a sentence ==here==.", "<mark>here</mark>")]
    public void A_highlight_at_word_edges_still_marks(string markdown, string expected) =>
        Html(markdown + "\n").ShouldContain(expected);
}
