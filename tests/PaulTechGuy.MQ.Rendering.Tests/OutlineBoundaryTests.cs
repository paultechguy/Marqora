// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>What the outline says about where sections end, beyond the headings it lists.</summary>
public class OutlineBoundaryTests
{
    private static IReadOnlyList<OutlineHeading> Outline(string markdown) =>
        new MarkdigMarkdownRenderer(NullLogger<MarkdigMarkdownRenderer>.Instance).Render(markdown).Outline;

    [Fact]
    public void A_heading_in_a_quote_or_a_list_is_nested() =>
        Outline("# A\n\n> # Quoted\n\n- # Listed\n\n## B\n").Select(h => h.IsNested)
            .ShouldBe([false, true, true, false]);

    [Fact]
    public void A_wordless_heading_closes_sections_though_it_is_not_listed()
    {
        IReadOnlyList<OutlineHeading> outline = Outline("## A\n\n##\n\n# <img src=\"logo.svg\">\n\n### B\n\n### C\n");

        outline.Select(h => h.Text).ShouldBe(["A", "B", "C"]);
        outline.Select(h => h.ClosesLevel).ShouldBe([0, 1, 0]);
    }
}
