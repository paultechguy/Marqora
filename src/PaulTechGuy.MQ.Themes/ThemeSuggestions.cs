// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>One color Fix All changed.</summary>
public sealed record ThemeColorChange(PaletteMode Mode, string Slot, string From, string To);

/// <summary>What Fix All produced: the theme, what it changed, and what is still wrong.</summary>
public sealed record ThemeFix(ColorTheme Theme, IReadOnlyList<ThemeColorChange> Changes, IReadOnlyList<ThemeFinding> Remaining);

/// <summary>
/// The nearest color that passes, for a color that does not.
///
/// The hue is the author's, and is kept. The lightness moves as little as it can, one way or the
/// other, and the strength of the color gives way only where a screen could not show it.
/// </summary>
public static class ThemeSuggestions
{
    internal const string Black = "#000000";
    internal const string White = "#ffffff";

    /// <summary>What pure black becomes where it can: #010101 would pass, and be no answer.</summary>
    private const string SoftBlack = "#1a1a1a";
    private const string SoftWhite = "#f0f0f0";

    private const int Steps = 500;
    private const int Stride = 20;

    /// <summary>
    /// The suggested color, or null when the slot already passes, has no color to start from, or
    /// cannot pass in its own hue - which for a gray highlight is always.
    /// </summary>
    public static string? For(ColorTheme theme, PaletteMode mode, string slot)
    {
        ArgumentNullException.ThrowIfNull(theme);

        ThemeSlot known = ThemeSlots.Find(slot) ?? throw new ArgumentException($"\"{slot}\" is not a slot.", nameof(slot));

        return For(known, ThemeCatalog.WithSharedColors(theme).PaletteFor(mode), mode);
    }

    internal static string? For(ThemeSlot slot, ThemePalette palette, PaletteMode mode)
    {
        if (!palette.TryGet(slot.Id, out string hex) || ThemeRules.Passes(slot, hex, palette, mode))
        {
            return null;
        }

        if (hex is Black or White)
        {
            string soft = hex == Black ? SoftBlack : SoftWhite;

            if (ThemeRules.Passes(slot, soft, palette, mode))
            {
                return soft;
            }
        }

        OkLab from = OkLab.FromHex(hex);

        // Looked for in long strides, and closely all the way only when those find nothing: a
        // color measured against two others at once may pass in a band narrower than a stride.
        return Nearest(Stride) ?? Nearest(1);

        string? Nearest(int stride) =>
            new[] { Towards(0, stride), Towards(1, stride) }
                .OfType<string>()
                .OrderBy(candidate => from.DistanceTo(OkLab.FromHex(candidate)))
                .FirstOrDefault();

        // The first color to pass on the way to black, or to white: the stride that reaches one,
        // then the first step within it.
        string? Towards(double end, int stride)
        {
            for (int reached = stride; reached <= Steps; reached += stride)
            {
                if (At(reached) is null)
                {
                    continue;
                }

                for (int step = reached - stride + 1; ; step++)
                {
                    if (At(step) is { } candidate)
                    {
                        return candidate;
                    }
                }
            }

            return null;

            string? At(int step)
            {
                string candidate = from.HexAt(from.L + ((end - from.L) * step / Steps));

                return ThemeRules.Passes(slot, candidate, palette, mode) ? candidate : null;
            }
        }
    }

    /// <summary>
    /// Replaces every failing color that has a suggestion, except the ones the author chose.
    ///
    /// Backgrounds go first, and only the ones with a rule of their own, which are measured
    /// against colors no theme sets. Text is then fitted to the backgrounds as they stand. So
    /// nothing fixed is upset by a later fix, and a dark code block chosen on purpose stays dark
    /// while the code on it changes. What is left over comes back in <see cref="ThemeFix.Remaining"/>.
    /// </summary>
    /// <param name="chosen">The colors the author set by hand, which are never changed.</param>
    public static ThemeFix FixAll(ColorTheme theme, IReadOnlySet<(PaletteMode Mode, string Slot)> chosen)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(chosen);

        ColorTheme current = ThemeCatalog.WithSharedColors(theme);
        List<ThemeColorChange> changes = [];

        foreach (PaletteMode mode in new[] { PaletteMode.Light, PaletteMode.Dark })
        {
            foreach (ThemeSlot slot in ThemeSlots.RequiredFor(theme.UsesStockDiagrams).OrderByDescending(ThemeRules.IsRuledFill))
            {
                if (chosen.Contains((mode, slot.Id)) || For(slot, current.PaletteFor(mode), mode) is not { } suggested)
                {
                    continue;
                }

                changes.Add(new ThemeColorChange(mode, slot.Id, current.PaletteFor(mode)[slot.Id], suggested));
                current = current.WithColor(mode, slot.Id, suggested);
            }
        }

        return new ThemeFix(current, changes, ThemeRules.Check(current));
    }
}
