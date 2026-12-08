// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// A palette span that opens on one line of a paragraph and closes on a later one renders as
/// one element, the line breaks inside it (docs/TextColor-Plan.md, section 9, WP-P1). The color
/// command writes one span per paragraph on the strength of these: a case that fails here is a
/// container the command must not run a span across.
/// </summary>
public sealed class ColorSpanAcrossLinesTests
{
    private static readonly MarkdigMarkdownRenderer Renderer =
        new(NullLogger<MarkdigMarkdownRenderer>.Instance);

    private const string Open = "<span class=\"mq-red mq-bg-yellow\">";

    private static string Html(string markdown) => Renderer.Render(markdown).Html;

    /// <summary>The span holds both lines, and nothing between them escaped into text.</summary>
    private static void ShouldBeOneSpan(string html, string between)
    {
        html.ShouldContain($"{Open}one{between}two</span>");
        html.ShouldNotContain("&lt;");
        html.ShouldNotContain("&gt;");
    }

    [Fact]
    public void Across_a_soft_break_in_a_paragraph() =>
        ShouldBeOneSpan(Html($"{Open}one\ntwo</span>\n"), "\n");

    [Fact]
    public void Across_a_soft_break_in_a_quote()
    {
        string html = Html($"> {Open}one\n> two</span>\n");

        ShouldBeOneSpan(html, "\n");
        html.ShouldContain("<blockquote");
    }

    [Fact]
    public void Across_a_soft_break_in_a_nested_quote() =>
        ShouldBeOneSpan(Html($"> > {Open}one\n> > two</span>\n"), "\n");

    [Fact]
    public void Across_a_soft_break_in_a_callout()
    {
        string html = Html($"> [!NOTE]\n> {Open}one\n> two</span>\n");

        ShouldBeOneSpan(html, "\n");
        html.ShouldContain("markdown-alert");
    }

    [Fact]
    public void Across_a_list_items_continuation_line()
    {
        string html = Html($"- {Open}one\n  two</span>\n");

        ShouldBeOneSpan(html, "\n");
        html.ShouldContain("<li");
    }

    [Fact]
    public void Across_a_continuation_line_in_an_ordered_list() =>
        ShouldBeOneSpan(Html($"10. {Open}one\n    two</span>\n"), "\n");

    [Fact]
    public void Across_a_backslash_hard_break() =>
        ShouldBeOneSpan(Html($"{Open}one\\\ntwo</span>\n"), "<br />\n");

    [Fact]
    public void Across_a_two_space_hard_break() =>
        ShouldBeOneSpan(Html($"{Open}one  \ntwo</span>\n"), "<br />\n");

    [Fact]
    public void Across_three_lines_with_bold_on_the_middle_one() =>
        Html($"{Open}one\na **bold** b\ntwo</span>\n").ShouldContain($"{Open}one\na <strong>bold</strong> b\ntwo</span>");
}
