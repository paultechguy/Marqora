// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PaulTechGuy.MQ.Themes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Docx.Tests;

/// <summary>
/// The shared document colors in Word: <c>&lt;span class="mq-red"&gt;</c> and
/// <c>&lt;span class="mq-bg-yellow"&gt;</c>, in their light values, giving way where the
/// preview's do (docs/TextColor-Plan.md, WP-3). Each case asks the run itself what it wears,
/// because "the XML contains BE1219 somewhere" would pass with the color on the wrong word.
/// </summary>
public sealed class SharedColorExportTests
{
    private static readonly ThemePalette Light = ThemeCatalog.Load().Default.Light;

    private static string Text(string name) => Rgb(ThemeSlots.TextColor(name));

    private static string Fill(string name) => Rgb(ThemeSlots.TextFill(name));

    private static string Rgb(string slot) => Light[slot].TrimStart('#').ToUpperInvariant();

    /// <summary>What the one run holding exactly this text wears: its color, its fill, its character style, bold.</summary>
    private sealed record Worn(string? Color, string? Fill, string? Style, bool Bold);

    private static async Task<Worn> WornByAsync(string markdown, string text, ColorTheme? theme = null)
    {
        using ExportedDocument exported = await ExportedDocument.FromAsync(markdown, colorTheme: theme);

        exported.ValidationErrors().ShouldBeEmpty();

        using WordprocessingDocument file = WordprocessingDocument.Open(exported.Path, false);

        Run run = file.MainDocumentPart!.Document!.Body!.Descendants<Run>().Single(r => r.InnerText == text);
        RunProperties? properties = run.RunProperties;

        return new Worn(
            properties?.Color?.Val?.Value,
            properties?.Shading?.Fill?.Value,
            properties?.RunStyle?.Val?.Value,
            properties?.Bold is not null);
    }

    [Fact]
    public async Task A_text_color_class_colors_its_words()
    {
        Worn worn = await WornByAsync("Before <span class=\"mq-red\">red</span> after.\n", "red");

        worn.Color.ShouldBe(Text("red"));
        worn.Fill.ShouldBeNull();
    }

    /// <summary>A background shades its words and sets them in the body color, Word's automatic.</summary>
    [Fact]
    public async Task A_background_class_shades_its_words_in_the_body_color()
    {
        Worn worn = await WornByAsync("Before <span class=\"mq-bg-yellow\">shaded</span> after.\n", "shaded");

        worn.Fill.ShouldBe(Fill("yellow"));
        worn.Color.ShouldBe("auto");
    }

    /// <summary>The order of the classes does not matter: the text color wins over the body color either way.</summary>
    [Theory]
    [InlineData("mq-red mq-bg-yellow")]
    [InlineData("mq-bg-yellow mq-red")]
    public async Task A_span_with_both_carries_both(string classes)
    {
        Worn worn = await WornByAsync($"<span class=\"{classes}\">both</span>\n", "both");

        worn.Color.ShouldBe(Text("red"));
        worn.Fill.ShouldBe(Fill("yellow"));
    }

    /// <summary>An inline style outranks a class, as it does in a browser.</summary>
    [Fact]
    public async Task A_style_on_the_same_span_wins_over_the_class()
    {
        Worn worn = await WornByAsync("<span class=\"mq-red mq-bg-yellow\" style=\"color: #123456; background-color: #abcdef\">styled</span>\n", "styled");

        worn.Color.ShouldBe("123456");
        worn.Fill.ShouldBe("ABCDEF");
    }

    /// <summary>
    /// A name that is not a color, or a color in the wrong case, colors nothing - class names
    /// are case-sensitive, so the preview would not color them either.
    /// </summary>
    [Theory]
    [InlineData("mq-crimson")]
    [InlineData("MQ-RED")]
    [InlineData("mq-bg-teal")]
    [InlineData("red")]
    public async Task A_class_that_is_not_a_shared_color_is_ignored(string classes)
    {
        Worn worn = await WornByAsync($"<span class=\"{classes}\">plain</span>\n", "plain");

        worn.Color.ShouldBeNull();
        worn.Fill.ShouldBeNull();
    }

    [Fact]
    public async Task Bold_inside_a_colored_span_takes_its_color()
    {
        Worn worn = await WornByAsync("<span class=\"mq-blue\">a **strong** word</span>\n", "strong");

        worn.Color.ShouldBe(Text("blue"));
        worn.Bold.ShouldBeTrue();
    }

    [Fact]
    public async Task A_colored_span_inside_bold_is_both()
    {
        Worn worn = await WornByAsync("**a <span class=\"mq-green\">green</span> word**\n", "green");

        worn.Color.ShouldBe(Text("green"));
        worn.Bold.ShouldBeTrue();
    }

    /// <summary>The next span in wins, as the innermost rule does in the preview.</summary>
    [Fact]
    public async Task The_innermost_span_wins()
    {
        Worn worn = await WornByAsync("<span class=\"mq-red\">a <span class=\"mq-bg-blue\">inner</span> b</span>\n", "inner");

        worn.Fill.ShouldBe(Fill("blue"));
        worn.Color.ShouldBe("auto");
    }

    /// <summary>A link in colored text stays a link: the Hyperlink style, and no color over it.</summary>
    [Fact]
    public async Task A_link_inside_a_text_color_keeps_the_link_color()
    {
        Worn worn = await WornByAsync("<span class=\"mq-red\">see [here](https://example.com/) now</span>\n", "here");

        worn.Style.ShouldBe("Hyperlink");
        worn.Color.ShouldBeNull();
    }

    /// <summary>
    /// A link on a background takes the body color, because a theme's link color does not
    /// read on every background; it keeps the Hyperlink style and so its underline.
    /// </summary>
    [Fact]
    public async Task A_link_on_a_background_takes_the_body_color()
    {
        Worn worn = await WornByAsync("<span class=\"mq-bg-blue\">see [here](https://example.com/) now</span>\n", "here");

        worn.Style.ShouldBe("Hyperlink");
        worn.Color.ShouldBe("auto");
        worn.Fill.ShouldBe(Fill("blue"));
    }

    /// <summary>Inline code keeps its own colors and fill inside any colored span.</summary>
    [Fact]
    public async Task Inline_code_keeps_its_own_colors()
    {
        Worn worn = await WornByAsync("<span class=\"mq-red mq-bg-yellow\">run `code` now</span>\n", "code");

        worn.Style.ShouldNotBeNull();
        worn.Color.ShouldBeNull();
        worn.Fill.ShouldBeNull();
    }

    /// <summary>A text color and a ==highlight== do not meet, whichever holds the other.</summary>
    [Theory]
    [InlineData("==<span class=\"mq-red\">marked</span>==\n")]
    [InlineData("<span class=\"mq-red\">==marked==</span>\n")]
    public async Task A_text_color_gives_way_to_a_highlight(string markdown)
    {
        Worn worn = await WornByAsync(markdown, "marked");

        worn.Style.ShouldNotBeNull();
        worn.Color.ShouldBeNull();
    }

    /// <summary>A raw HTML block reads the classes the same way as running text does.</summary>
    [Fact]
    public async Task A_span_in_a_raw_html_block_is_colored_too()
    {
        Worn worn = await WornByAsync("<p>A block with <span class=\"mq-purple\">purple</span> in it.</p>\n", "purple");

        worn.Color.ShouldBe(Text("purple"));
    }

    /// <summary>
    /// A span across lines of one paragraph shades the space each line break becomes, so the
    /// background runs on unbroken (docs/TextColor-Plan.md, section 9, WP-P1).
    /// </summary>
    [Theory]
    [InlineData("<span class=\"mq-bg-yellow\">one\ntwo\nthree</span>\n")]
    [InlineData("> <span class=\"mq-bg-yellow\">one\n> two\n> three</span>\n")]
    [InlineData("- <span class=\"mq-bg-yellow\">one\n  two\n  three</span>\n")]
    public async Task A_span_across_lines_shades_the_breaks_between_them(string markdown)
    {
        using ExportedDocument exported = await ExportedDocument.FromAsync(markdown);

        exported.ValidationErrors().ShouldBeEmpty();

        using WordprocessingDocument file = WordprocessingDocument.Open(exported.Path, false);

        Paragraph paragraph = file.MainDocumentPart!.Document!.Body!.Descendants<Paragraph>().Single(p => p.InnerText.Contains("one", StringComparison.Ordinal));
        List<Run> runs = [.. paragraph.Descendants<Run>().Where(r => r.InnerText.Length > 0)];

        string.Concat(runs.Select(r => r.InnerText)).ShouldEndWith("one two three");
        runs.Where(r => "one two three".Contains(r.InnerText, StringComparison.Ordinal))
            .ShouldAllBe(r => r.RunProperties!.Shading!.Fill!.Value == Fill("yellow"));
    }

    /// <summary>The color is the shared one, whatever theme the export is drawn in.</summary>
    [Fact]
    public async Task The_color_is_the_same_under_another_theme()
    {
        Worn worn = await WornByAsync("<span class=\"mq-teal\">teal</span>\n", "teal", ThemeCatalog.Load().Find("sunset"));

        worn.Color.ShouldBe(Text("teal"));
    }
}
