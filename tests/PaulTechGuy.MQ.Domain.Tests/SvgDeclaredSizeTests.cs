// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>What "real size" is for a drawing with no pixels: the size it asks for.</summary>
public sealed class SvgDeclaredSizeTests
{
    [Theory]
    [InlineData("""<svg width="80" height="40"/>""", 80, 40)]
    [InlineData("""<svg width="80px" height='40px'>""", 80, 40)]
    [InlineData("""<svg width="1in" height="72pt">""", 96, 96)]
    [InlineData("""<svg viewBox="0 0 120 60">""", 120, 60)]
    [InlineData("""<svg width="240" viewBox="0 0 120 60">""", 240, 120)]
    [InlineData("""<svg height="30" viewBox="0,0,120,60">""", 60, 30)]
    [InlineData("""<svg width="100%" height="100%" viewBox="0 0 50 25">""", 50, 25)]
    [InlineData("""<?xml version="1.0"?><!-- x --><svg xmlns="http://www.w3.org/2000/svg" width="12" height="12">""", 12, 12)]
    public void The_size_comes_from_the_root(string svg, double width, double height) =>
        SvgDeclaredSize.Read(svg).ShouldBe((width, height));

    [Theory]
    [InlineData("""<svg>""")]
    [InlineData("""<svg width="100%">""")]
    [InlineData("""not an svg""")]
    public void Nothing_to_go_on_is_what_a_browser_uses(string svg) =>
        SvgDeclaredSize.Read(svg).ShouldBe((SvgDeclaredSize.FallbackWidth, SvgDeclaredSize.FallbackHeight));
}
