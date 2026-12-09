// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// An SVG handed to an image window can name nothing outside itself: offline by default holds
/// whatever the renderer underneath would do.
/// </summary>
public sealed class SvgExternalReferencesTests
{
    [Theory]
    [InlineData("""<svg><image href="https://tracker.example/p.png"/></svg>""")]
    [InlineData("""<svg><image xlink:href='http://tracker.example/p.png'/></svg>""")]
    [InlineData("""<svg><image href="//tracker.example/p.png"/></svg>""")]
    [InlineData("""<svg><use href="other.svg#icon"/></svg>""")]
    [InlineData("""<svg><script src="https://tracker.example/a.js"></script></svg>""")]
    public void A_reference_that_leaves_the_file_is_removed(string svg) =>
        SvgExternalReferences.Strip(svg).ShouldNotMatch("(href|src)=");

    [Fact]
    public void The_attribute_goes_and_the_element_stays()
    {
        string stripped = SvgExternalReferences.Strip("""<svg><image width="4" href="https://x.example/p.png"/></svg>""");

        stripped.ShouldBe("""<svg><image width="4"/></svg>""");
    }

    [Theory]
    [InlineData("""<svg><use href="#icon"/></svg>""")]
    [InlineData("""<svg><image href="data:image/png;base64,AAAA"/></svg>""")]
    [InlineData("""<svg><rect fill="url(#grad)"/></svg>""")]
    [InlineData("""<svg width="8" height="8"><circle r="4"/></svg>""")]
    public void A_self_contained_svg_is_unchanged(string svg) =>
        SvgExternalReferences.Strip(svg).ShouldBe(svg);

    [Fact]
    public void A_css_url_that_leaves_the_file_becomes_none() =>
        SvgExternalReferences.Strip("""<svg><rect style="fill: url('https://x.example/f.svg#p')"/></svg>""")
            .ShouldBe("""<svg><rect style="fill: none"/></svg>""");

    [Fact]
    public void An_import_is_removed()
    {
        string stripped = SvgExternalReferences.Strip(
            """<svg><style>@import url("https://fonts.example/f.css"); text { fill: red }</style></svg>""");

        stripped.ShouldNotContain("@import");
        stripped.ShouldNotContain("fonts.example");
        stripped.ShouldContain("text { fill: red }");
    }
}
