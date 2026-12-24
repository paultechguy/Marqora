// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>One color of a theme, in one mode, and how it does against the rules.</summary>
/// <param name="Hex">The color, or null when the theme has none for this slot.</param>
public sealed record ColorRow(ThemeSlot Slot, PaletteMode Mode, string? Hex, IReadOnlyList<ThemeFinding> Problems)
{
    /// <summary>The worst result, in a few words. Every problem is told in full when the row is selected.</summary>
    public string Result
    {
        get
        {
            if (Problems.Count == 0)
            {
                return Slot.Contrast is null && !ThemeSlots.ColoredTextFills.Contains(Slot.Id) ? string.Empty : "Passes";
            }

            ThemeFinding worst = Problems.FirstOrDefault(finding => finding.Rule == ThemeRule.Contrast) ?? Problems[0];

            return worst.Rule switch
            {
                ThemeRule.Contrast => string.Create(
                    CultureInfo.InvariantCulture,

                    // Cut, not rounded, as in the message: 4.49 is not 4.5.
                    $"{Math.Floor((worst.Ratio ?? 0) * 10) / 10:0.0}:1, needs {worst.Needed:0.0}:1"),
                ThemeRule.BlackOrWhite => Hex == "#000000" ? "Pure black" : "Pure white",
                ThemeRule.GrayHighlight => "Gray",
                ThemeRule.Missing => "No color",
                _ => "Can't be used",
            };
        }
    }

    /// <summary>What a screen reader says for the row.</summary>
    public string Spoken => $"{Slot.Label}, {Hex ?? "no color"}{(Result.Length > 0 ? $", {Result}" : string.Empty)}";

    /// <summary>Whether a filter finds this color, by its name, its group or what it is for.</summary>
    public bool Matches(string filter)
    {
        string wanted = filter.Trim();

        return Slot.Label.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || Slot.Group.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || Slot.Meaning.Contains(wanted, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One mode's colors in the order the slots are listed. The shared colors, which no theme sets, are not among them.</summary>
    public static IReadOnlyList<ColorRow> For(ColorTheme theme, PaletteMode mode, IReadOnlyList<ThemeFinding> problems)
    {
        ThemePalette palette = theme.PaletteFor(mode);
        ILookup<string?, ThemeFinding> bySlot = problems.Where(finding => finding.Mode == mode).ToLookup(finding => finding.Slot);

        return
        [
            .. ThemeSlots.RequiredFor(theme.UsesStockDiagrams)
                .Select(slot => new ColorRow(slot, mode, palette.TryGet(slot.Id, out string hex) ? hex : null, [.. bySlot[slot.Id]])),
        ];
    }

    /// <summary>How many of a mode's colors fail, which is fewer than the problems when one breaks two rules.</summary>
    public static int Failing(IReadOnlyList<ThemeFinding> problems, PaletteMode mode) =>
        problems.Where(finding => finding.Mode == mode).Select(finding => finding.Slot).Distinct().Count();

    /// <summary>What someone typed as #rrggbb, or null. The # may be left out, and so may half of the digits.</summary>
    public static string? ReadHex(string? text)
    {
        string digits = (text ?? string.Empty).Trim().TrimStart('#').ToLowerInvariant();

        if (digits.Length == 3)
        {
            digits = string.Concat(digits.Select(digit => new string(digit, 2)));
        }

        return digits.Length == 6 && digits.All(char.IsAsciiHexDigit) ? $"#{digits}" : null;
    }
}
