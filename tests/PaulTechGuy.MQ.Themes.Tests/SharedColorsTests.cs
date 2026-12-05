// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>
/// The shared document colors: the text and background colors an author picks, one file for
/// every theme (docs/TextColor-Plan.md, D1 and D3).
///
/// The slot rules in ShippedThemeTests already hold each text color to the page and body text
/// to each background, because the shared slots carry contrast rules like any other. What is
/// here is what those rules cannot say: that any text color reads on any background, that each
/// reads on the fills a theme draws, and that no two swatches are the same color by another name.
/// </summary>
public sealed partial class SharedColorsTests
{
    /// <summary>
    /// The smallest distance in OKLab between two text colors or two backgrounds. The palette
    /// as chosen keeps at least 0.048; below this a person starts to see one color twice.
    /// </summary>
    private const double DistinctFloor = 0.045;

    /// <summary>The fills a colored word can sit on inside a document, in every theme.</summary>
    private static readonly string[] ThemeFills =
    [
        "quote-fill", "table-stripe", "table-header-fill",
        "callout-note-fill", "callout-tip-fill", "callout-important-fill", "callout-warning-fill", "callout-caution-fill",
    ];

    private static readonly ThemeCatalog Catalog = ThemeCatalog.Load();

    private static readonly SharedColorsReadResult File = ThemeReader.ReadShared(ThemeCatalog.EmbeddedSharedColors());

    public static TheoryData<PaletteMode> Modes() => [PaletteMode.Light, PaletteMode.Dark];

    private static ThemePalette Shared(PaletteMode mode) => mode == PaletteMode.Dark ? File.Dark : File.Light;

    private static IEnumerable<(string Name, string Hex)> TextColors(PaletteMode mode) =>
        ThemeSlots.TextColorNames.Select(name => (name, Shared(mode)[ThemeSlots.TextColor(name)]));

    private static IEnumerable<(string Name, string Hex)> Fills(PaletteMode mode) =>
        ThemeSlots.TextFillNames.Select(name => (name, Shared(mode)[ThemeSlots.TextFill(name)]));

    [Fact]
    public void The_file_reads_without_a_single_problem() =>
        File.Problems.ShouldBeEmpty();

    /// <summary>Folded into every theme, and unchanged on the way: red is the same red in each.</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_theme_carries_the_file_values_unchanged(PaletteMode mode)
    {
        List<string> wrong = [];

        foreach (ColorTheme theme in Catalog.Themes)
        {
            foreach (ThemeSlot slot in ThemeSlots.SharedSlots)
            {
                string expected = Shared(mode)[slot.Id];

                if (!theme.PaletteFor(mode).TryGet(slot.Id, out string hex) || hex != expected)
                {
                    wrong.Add($"{theme.Id}.{slot.Id}: {hex}, expected {expected}");
                }
            }
        }

        wrong.ShouldBeEmpty(mode.ToString());
    }

    /// <summary>One span may carry a text color and a background both, in any pairing.</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_text_color_reads_on_every_background(PaletteMode mode)
    {
        List<string> failures = [];

        foreach ((string text, string ink) in TextColors(mode))
        {
            foreach ((string fill, string under) in Fills(mode))
            {
                double ratio = Contrast.Ratio(ink, under);

                if (ratio < Contrast.Text)
                {
                    failures.Add($"{text} {ink} on {fill} {under}: {ratio:0.00}:1");
                }
            }
        }

        failures.ShouldBeEmpty(mode.ToString());
    }

    /// <summary>
    /// A colored word in a quote, a table or a callout sits on that theme's fill. Not on
    /// mark-fill: a palette text color inside a ==highlight== is dropped by the stylesheet,
    /// because on some dark highlights it would read at about 2.5:1.
    /// </summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_text_color_reads_on_every_themes_fills(PaletteMode mode)
    {
        List<string> failures = [];

        foreach (ColorTheme theme in Catalog.Themes)
        {
            ThemePalette palette = theme.PaletteFor(mode);

            foreach (string slot in ThemeFills)
            {
                string under = palette[slot];

                foreach ((string text, string ink) in TextColors(mode))
                {
                    double ratio = Contrast.Ratio(ink, under);

                    if (ratio < Contrast.Text)
                    {
                        failures.Add($"{text} {ink} on {theme.Id}.{slot} {under}: {ratio:0.00}:1");
                    }
                }
            }
        }

        failures.ShouldBeEmpty(mode.ToString());
    }

    /// <summary>
    /// Every background but gray has a hue, as the highlight must: a neutral fill reads as a
    /// stain, and passes every contrast check while doing so. The same measure as mark-fill's.
    /// </summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_background_but_gray_has_a_hue(PaletteMode mode) =>
        Fills(mode)
            .Where(fill => fill.Name != "gray")
            .Where(fill => Spread(fill.Hex) < 24)
            .Select(fill => $"{fill.Name} {fill.Hex}")
            .ShouldBeEmpty(mode.ToString());

    /// <summary>
    /// No two swatches the same color by another name. Contrast cannot catch it - two
    /// near-identical pinks both pass - and it is the easiest thing for a later edit to do.
    /// </summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void No_two_swatches_of_a_kind_are_too_alike(PaletteMode mode)
    {
        List<string> close = [];

        foreach ((string, string)[] kind in new[] { TextColors(mode).ToArray(), Fills(mode).ToArray() })
        {
            for (int i = 0; i < kind.Length; i++)
            {
                for (int j = i + 1; j < kind.Length; j++)
                {
                    double distance = OkLabDistance(kind[i].Item2, kind[j].Item2);

                    if (distance < DistinctFloor)
                    {
                        close.Add($"{kind[i].Item1} {kind[i].Item2} and {kind[j].Item1} {kind[j].Item2}: {distance:0.000}");
                    }
                }
            }
        }

        close.ShouldBeEmpty(mode.ToString());
    }

    /// <summary>
    /// app.css has one rule per shared color, each reading its own variable: a color with no
    /// rule would do nothing in the preview, and one reading another's variable would show the
    /// wrong color with every test here still green. The backgrounds come before the text
    /// colors, because on a span carrying both the later, equally specific rule wins, and the
    /// text color has to be the one that does.
    ///
    /// Only single-class rules that read a shared color's variable are matched, so the page's
    /// own --mq-bg-subtle, a custom property, and its own classes such as .mq-nowrap are not
    /// mistaken for a color. A rule reading the wrong variable still fails: its name goes missing.
    /// </summary>
    [Fact]
    public void The_stylesheet_has_one_rule_per_color_reading_its_own_variable()
    {
        string css = System.IO.File.ReadAllText(Repository.Webshell("app.css"));
        MatchCollection rules = ColorRule().Matches(css);

        Match[] fills = [.. rules.Where(rule => rule.Groups["bg"].Success)];
        Match[] texts = [.. rules.Where(rule => !rule.Groups["bg"].Success)];

        fills.Select(rule => rule.Groups["name"].Value).ShouldBe(ThemeSlots.TextFillNames, ignoreOrder: true);
        texts.Select(rule => rule.Groups["name"].Value).ShouldBe(ThemeSlots.TextColorNames, ignoreOrder: true);

        foreach (Match rule in fills)
        {
            string name = rule.Groups["name"].Value;
            rule.Groups["body"].Value.Trim().ShouldBe($"background-color: var(--mq-theme-{ThemeSlots.TextFill(name)});", $"mq-bg-{name}");
        }

        foreach (Match rule in texts)
        {
            string name = rule.Groups["name"].Value;
            rule.Groups["body"].Value.Trim().ShouldBe($"color: var(--mq-theme-{ThemeSlots.TextColor(name)});", $"mq-{name}");
        }

        fills.Max(rule => rule.Index).ShouldBeLessThan(texts.Min(rule => rule.Index), "the backgrounds come before the text colors");
    }

    [Fact]
    public void The_names_are_short_lowercase_words() =>
        ThemeSlots.TextColorNames.Concat(ThemeSlots.TextFillNames)
            .Where(name => name.Length == 0 || !name.All(char.IsAsciiLetterLower))
            .ShouldBeEmpty();

    private static int Spread(string hex)
    {
        int[] channels = [Channel(hex, 1), Channel(hex, 3), Channel(hex, 5)];

        return channels.Max() - channels.Min();
    }

    private static int Channel(string hex, int at) =>
        int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>Euclidean distance in OKLab, from sRGB hex.</summary>
    private static double OkLabDistance(string first, string second)
    {
        (double l1, double a1, double b1) = OkLab(first);
        (double l2, double a2, double b2) = OkLab(second);

        return Math.Sqrt(((l1 - l2) * (l1 - l2)) + ((a1 - a2) * (a1 - a2)) + ((b1 - b2) * (b1 - b2)));
    }

    private static (double L, double A, double B) OkLab(string hex)
    {
        double r = Linear(Channel(hex, 1));
        double g = Linear(Channel(hex, 3));
        double b = Linear(Channel(hex, 5));

        double l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
        double m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
        double s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));

        return (
            (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s),
            (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
            (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s));
    }

    private static double Linear(int channel)
    {
        double value = channel / 255.0;

        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    /// <summary>A single-class rule for one shared color: <c>.mq-preview .mq-red { ... }</c> or <c>.mq-bg-red</c>.</summary>
    [GeneratedRegex(@"^\.mq-preview \.mq-(?<bg>bg-)?(?<name>[a-z]+) \{(?<body>[^}]*--mq-theme-text-[^}]*)\}", RegexOptions.Multiline)]
    private static partial Regex ColorRule();
}
