// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>
/// The review comment types' colors, held to WCAG contrast on every surface one is drawn on, in
/// both modes (docs/ReviewCommentTypes-Plan.md, D3).
///
/// Here rather than beside the types in the Domain tests because the contrast arithmetic is the
/// themes', and one formula judges every color in the app.
///
/// A type color is never drawn on a comment's teal wash. The wash reaches 40% while a comment is
/// lit, and no palette of five distinguishable colors reads on that, so a number sits on a plate
/// of the page color and a dot is ringed in it. That is why most rows below are measured on the
/// page: the plate is the background. The washes that remain are the ones a type color really
/// does touch - the sidebar card under the pointer, and the shared page's notes - and each is
/// blended here from the teal at the strength its stylesheet states.
/// </summary>
public sealed class ReviewCommentColorsTests
{
    /// <summary>The preview's page, which no color theme changes (app.css --mq-bg).</summary>
    private const string LightPage = "#ffffff";

    private const string DarkPage = "#1f1f1f";

    /// <summary>The shared page's body text, which a label pill and a filter chip carry.</summary>
    private const string PageBodyText = "#1b1b1b";

    /// <summary>
    /// The smallest OKLab distance between two type colors in one mode. Below this a reader starts
    /// to see one color twice; the shared text colors use the same floor.
    /// </summary>
    private const double DistinctFloor = 0.045;

    public static TheoryData<ReviewCommentType> Types() => [.. ReviewCommentTypes.All];

    /// <summary>
    /// Every surface, as (name, background, bar, light mode?). The sidebar's card sits on Mica,
    /// which takes a tint from the wallpaper, so its two ends are estimates of the plausible range
    /// and the hand check confirms them in the running app.
    /// </summary>
    private static IEnumerable<(string Surface, string Background, double Bar, bool Light)> Surfaces()
    {
        string lightTeal = DocumentAccent.LightHex;
        string darkTeal = DocumentAccent.DarkHex;

        yield return ("preview number on its plate", LightPage, Contrast.Text, true);
        yield return ("preview number on its plate", DarkPage, Contrast.Text, false);
        yield return ("diagram dot on its ring", LightPage, Contrast.NonText, true);
        yield return ("diagram dot on its ring", DarkPage, Contrast.NonText, false);

        yield return ("sidebar dot, card (light end, estimate)", "#ffffff", Contrast.NonText, true);
        yield return ("sidebar dot, card (dark end, estimate)", "#eeeeee", Contrast.NonText, true);
        yield return ("sidebar dot, hovered card", ReviewCommentTypes.Blend(lightTeal, "#f6f6f6", 0.22), Contrast.NonText, true);
        yield return ("flyout dot", "#f9f9f9", Contrast.NonText, true);
        yield return ("sidebar dot, card (dark end, estimate)", "#1a1a1a", Contrast.NonText, false);
        yield return ("sidebar dot, card (light end, estimate)", "#2e2e2e", Contrast.NonText, false);
        yield return ("sidebar dot, hovered card", ReviewCommentTypes.Blend(darkTeal, "#2b2b2b", 0.30), Contrast.NonText, false);
        yield return ("flyout dot", "#2c2c2c", Contrast.NonText, false);

        // The shared page is light whatever the app shows.
        yield return ("page reference on its plate", LightPage, Contrast.Text, true);
        yield return ("page note number", ReviewCommentTypes.Blend(lightTeal, LightPage, 0.07), Contrast.Text, true);
        yield return ("page note number, lit", ReviewCommentTypes.Blend(lightTeal, LightPage, 0.18), Contrast.Text, true);
        yield return ("page note rule, lit", ReviewCommentTypes.Blend(lightTeal, LightPage, 0.18), Contrast.NonText, true);
        yield return ("page summary heading", LightPage, Contrast.Text, true);
        yield return ("page chip border", LightPage, Contrast.NonText, true);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Each_shade_is_opaque_hex(ReviewCommentType type)
    {
        ReviewCommentTypes.LightHex(type).ShouldMatch("^#[0-9a-f]{6}$");
        ReviewCommentTypes.DarkHex(type).ShouldMatch("^#[0-9a-f]{6}$");
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Each_shade_reads_on_every_surface_it_is_drawn_on(ReviewCommentType type)
    {
        List<string> failures = [];

        foreach ((string surface, string background, double bar, bool light) in Surfaces())
        {
            string ink = light ? ReviewCommentTypes.LightHex(type) : ReviewCommentTypes.DarkHex(type);
            double ratio = Contrast.Ratio(ink, background);

            if (ratio < bar)
            {
                failures.Add($"{(light ? "light" : "dark")} {surface}: {ink} on {background} is {ratio:F2}:1, needs {bar}:1");
            }
        }

        failures.ShouldBeEmpty();
    }

    /// <summary>The shared page's label pill and filter chip: body text, and the type's border, on the type's own wash.</summary>
    [Theory]
    [MemberData(nameof(Types))]
    public void A_label_pill_reads_on_its_own_wash(ReviewCommentType type)
    {
        string wash = ReviewCommentTypes.PillWash(type);

        Contrast.Ratio(PageBodyText, wash).ShouldBeGreaterThanOrEqualTo(Contrast.Text);
        Contrast.Ratio(ReviewCommentTypes.LightHex(type), wash).ShouldBeGreaterThanOrEqualTo(Contrast.NonText);
    }

    /// <summary>No two types are the same color by another name, in either mode.</summary>
    [Fact]
    public void The_five_are_told_apart_in_each_mode()
    {
        foreach (Func<ReviewCommentType, string> shade in new Func<ReviewCommentType, string>[] { ReviewCommentTypes.LightHex, ReviewCommentTypes.DarkHex })
        {
            IReadOnlyList<ReviewCommentType> all = ReviewCommentTypes.All;

            for (int i = 0; i < all.Count; i++)
            {
                for (int j = i + 1; j < all.Count; j++)
                {
                    OkLabDistance(shade(all[i]), shade(all[j])).ShouldBeGreaterThanOrEqualTo(
                        DistinctFloor, $"{all[i]} and {all[j]}: {shade(all[i])} / {shade(all[j])}");
                }
            }
        }
    }

    /// <summary>
    /// Info is the gray: the one type that asks nothing stays out of the way of the four that do,
    /// and is not the comments' teal (docs/ReviewCommentTypes-Plan.md, Q2).
    /// </summary>
    [Fact]
    public void Info_is_neutral_and_not_the_teal()
    {
        string light = ReviewCommentTypes.LightHex(ReviewCommentType.Info);

        light.ShouldNotBe(DocumentAccent.LightHex);
        ReviewCommentTypes.DarkHex(ReviewCommentType.Info).ShouldNotBe(DocumentAccent.DarkHex);
        Chroma(light).ShouldBeLessThan(0.04);
    }

    private static double Chroma(string hex)
    {
        (_, double a, double b) = OkLab(hex);

        return Math.Sqrt((a * a) + (b * b));
    }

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

    private static int Channel(string hex, int at) => Convert.ToInt32(hex.Substring(at, 2), 16);

    private static double Linear(int channel)
    {
        double value = channel / 255.0;

        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
