// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// The anchors link checking judges a "#x" link against, beside the headings' slugs. Every id the
/// preview writes has to be here, or a link that works when clicked is reported as dead.
/// </summary>
public class AnchorReaderTests
{
    private static readonly MarkdigMarkdownRenderer Renderer =
        new(NullLogger<MarkdigMarkdownRenderer>.Instance);

    [Theory]
    [InlineData("<a id=\"gloss\"></a>**Gloss** - a word.", "gloss")]
    [InlineData("A <a name=\"gloss\"></a>word.", "gloss")]
    [InlineData("::: {#special-block}\nInside.\n:::", "special-block")]
    [InlineData("A paragraph.\n{#para}", "para")]
    [InlineData("```js {#sample}\nlet x;\n```", "sample")]
    public void An_id_the_preview_writes_is_an_anchor(string markdown, string id) =>
        Renderer.Render(markdown).Anchors.ShouldContain(id);

    [Fact]
    public void A_heading_id_is_left_to_the_outline() =>
        Renderer.Render("## Title {#short}").Anchors.ShouldNotContain("short");

    [Fact]
    public void Html_inside_a_fence_is_an_example_not_an_anchor() =>
        Renderer.Render("```html\n<a id=\"example\"></a>\n```").Anchors.ShouldNotContain("example");
}
