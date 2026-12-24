// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace PaulTechGuy.MQ.Themes;

/// <summary>What checking a theme file produced: the theme, if there is one, and what is wrong with it.</summary>
public sealed record ThemeCheck(ColorTheme? Theme, IReadOnlyList<ThemeFinding> Findings)
{
    /// <summary>True when the theme may be used.</summary>
    public bool Passed => Theme is not null && Findings.Count == 0;
}

/// <summary>
/// Everything a theme has to pass, and the one place it is written down.
///
/// The themes Marqora ships and the ones its users make are held to the same rules by the same
/// code: the tests run these over every built-in theme. <see cref="ThemeReader"/> goes on being
/// forgiving, because a built-in theme with a fault is better shown than dropped; this is the
/// strict half, for a file nobody has tested.
///
/// Passing means "as good as a built-in theme", not "readable everywhere". Links, bold, italics
/// and list markers are measured on the page, and not again on the fills they may land on.
/// </summary>
public static class ThemeRules
{
    /// <summary>The largest file read as a theme. A complete one is about 6 KB.</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>
    /// The least difference between a highlight's strongest and weakest channel. The cheapest
    /// honest measure of "has a hue": a neutral highlight reads as a stain, and passes every
    /// contrast check while doing so.
    /// </summary>
    public const int HighlightSpread = 24;

    private const string Highlight = "mark-fill";
    private const string DiagramText = "diagram-primary-text";

    /// <summary>
    /// Checks a theme file. The theme that comes back has its name tidied and carries the shared
    /// document colors, whether or not it passed.
    /// </summary>
    /// <param name="json">The file's text.</param>
    /// <param name="expectedId">
    /// The id its file name gives it, or null for a file being brought in from elsewhere, which
    /// may be called anything.
    /// </param>
    public static ThemeCheck CheckFile(string json, string? expectedId = null)
    {
        ArgumentNullException.ThrowIfNull(json);

        if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
        {
            return new ThemeCheck(null, [TooLarge]);
        }

        ThemeReadResult read = ThemeReader.Read(json, expectedId);

        if (read.Theme is null)
        {
            return new ThemeCheck(null, read.Findings);
        }

        ColorTheme theme = ThemeCatalog.WithSharedColors(read.Theme with
        {
            Name = ThemeNames.Clean(read.Theme.Name),
            Description = ThemeNames.Clean(read.Theme.Description),
        });

        // Check reports a missing slot itself. A color the reader could not use is reported as
        // that and not as missing too.
        HashSet<(PaletteMode?, string?)> unusable =
            [.. read.Findings.Where(f => f.Rule == ThemeRule.Color).Select(f => (f.Mode, f.Slot))];

        return new ThemeCheck(theme,
        [
            .. read.Findings.Where(f => f.Rule != ThemeRule.Missing),
            .. Check(theme).Where(f => f.Rule != ThemeRule.Missing || !unusable.Contains((f.Mode, f.Slot))),
        ]);
    }

    /// <summary>What is said of a file over <see cref="MaxBytes"/>, which need not be read to know it.</summary>
    public static ThemeFinding TooLarge { get; } =
        new(ThemeRule.File, $"The file is too large to be a theme. The most is {MaxBytes / 1024} KB.");

    /// <summary>Checks a theme already in memory: its id, name and description, and every color.</summary>
    public static IReadOnlyList<ThemeFinding> Check(ColorTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        List<ThemeFinding> findings = [];

        if (!ThemeNames.IsId(theme.Id))
        {
            findings.Add(new(
                ThemeRule.Id,
                $"The id \"{theme.Id}\" can't be used. Use up to {ThemeNames.MaxId} lowercase letters, digits and single hyphens, and not a name Windows keeps for itself, such as \"con\"."));
        }

        CheckText("name", theme.Name, ThemeNames.MaxName, findings);
        CheckText("description", theme.Description, ThemeNames.MaxDescription, findings);

        foreach (PaletteMode mode in new[] { PaletteMode.Light, PaletteMode.Dark })
        {
            foreach (ThemeSlot slot in ThemeSlots.RequiredFor(theme.UsesStockDiagrams))
            {
                findings.AddRange(CheckSlot(slot, theme.PaletteFor(mode), mode));
            }
        }

        return findings;
    }

    /// <summary>
    /// Checks that no other theme has this one's id or name, either as its id or as its name:
    /// the command line finds a theme by both. Leave the theme being replaced out of
    /// <paramref name="others"/>. The same colors under another name are no duplicate.
    /// </summary>
    public static IReadOnlyList<ThemeFinding> CheckAgainst(ColorTheme theme, IEnumerable<ColorTheme> others)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(others);

        return
        [
            .. others
                .Where(other => Same(theme.Name, other.Name) || Same(theme.Name, other.Id)
                    || Same(theme.Id, other.Name) || Same(theme.Id, other.Id))
                .Select(other => new ThemeFinding(
                    ThemeRule.Duplicate,
                    Same(theme.Name, other.Name)
                        ? $"There is already a theme named \"{other.Name}\". Choose another name."
                        : $"\"{theme.Name}\" ({theme.Id}) is too like another theme, \"{other.Name}\" ({other.Id}). Choose another name.")),
        ];
    }

    private static bool Same(string first, string second) =>
        string.Equals(ThemeNames.Clean(first), ThemeNames.Clean(second), StringComparison.OrdinalIgnoreCase);

    private static void CheckText(string what, string text, int most, List<ThemeFinding> findings)
    {
        if (ThemeNames.Clean(text).Length == 0)
        {
            findings.Add(new(ThemeRule.Text, $"The theme needs a {what}."));
        }
        else if (ThemeNames.HasInvisible(text))
        {
            findings.Add(new(ThemeRule.Text, $"The {what} has a character that can't be seen, such as a line break. Type it again."));
        }
        else if (text.Length > most)
        {
            findings.Add(new(ThemeRule.Text, $"The {what} is {text.Length} characters long. The most is {most}."));
        }
    }

    /// <summary>What is wrong with one color, where it stands in its palette.</summary>
    internal static IEnumerable<ThemeFinding> CheckSlot(ThemeSlot slot, ThemePalette palette, PaletteMode mode)
    {
        string subject = $"{slot.Label} ({mode})";

        if (!palette.TryGet(slot.Id, out string hex))
        {
            yield return new(ThemeRule.Missing, $"{subject} is missing. Choose a color for it.") { Mode = mode, Slot = slot.Id };
            yield break;
        }

        if (IsPureTone(slot, hex))
        {
            string tone = hex == ThemeSuggestions.Black ? "black" : "white";
            string direction = hex == ThemeSuggestions.Black ? "lighter" : "darker";
            string example = ThemeSuggestions.For(slot, palette, mode) is { } softer ? $", such as {softer}" : string.Empty;
            string use = IsTaskBox(slot) ? "a task box" : "text";

            yield return new(
                ThemeRule.BlackOrWhite,
                $"{subject} is pure {tone}. Themes can't use pure black or pure white for {use}. Choose a slightly {direction} color{example}.")
            {
                Mode = mode,
                Slot = slot.Id,
            };
        }

        if (IsGrayHighlight(slot, hex))
        {
            yield return new(
                ThemeRule.GrayHighlight,
                $"{subject} is gray. A highlight needs a visible color so that it stands out from the page. Choose one with more color, such as a yellow or a blue.")
            {
                Mode = mode,
                Slot = slot.Id,
            };
        }

        if (Worst(slot, hex, palette, mode) is { } worst)
        {
            yield return new(ThemeRule.Contrast, ContrastMessage(slot, subject, hex, worst))
            {
                Mode = mode,
                Slot = slot.Id,
                Ratio = worst.Ratio,
                Needed = worst.Needed,
            };
        }
    }

    /// <summary>True when this color breaks no rule of its own slot.</summary>
    internal static bool Passes(ThemeSlot slot, string hex, ThemePalette palette, PaletteMode mode) =>
        !IsPureTone(slot, hex) && !IsGrayHighlight(slot, hex) && Worst(slot, hex, palette, mode) is null;

    /// <summary>
    /// True for a fill with a rule of its own: text whose color the theme does not choose has to
    /// read on it. Such a fill is measured against fixed colors only.
    /// </summary>
    internal static bool IsRuledFill(ThemeSlot slot) =>
        slot.Contrast?.Against == ThemeSlots.BodyText || ThemeSlots.ColoredTextFills.Contains(slot.Id);

    /// <summary>One measurement that fell short: the ratio, the one needed, and what it was against.</summary>
    private sealed record Shortfall(double Ratio, double Needed, string Against, string AgainstHex);

    /// <summary>The measurement furthest below what it needs, or null when all of them pass.</summary>
    private static Shortfall? Worst(ThemeSlot slot, string hex, ThemePalette palette, PaletteMode mode) =>
        Readings(slot, palette, mode)
            .Select(reading => new Shortfall(Contrast.Ratio(hex, reading.Hex), reading.Needed, reading.Against, reading.Hex))
            .Where(result => result.Ratio < result.Needed)
            .MinBy(result => result.Ratio / result.Needed);

    /// <summary>Everything a slot is measured against.</summary>
    private static IEnumerable<(string Hex, double Needed, string Against)> Readings(ThemeSlot slot, ThemePalette palette, PaletteMode mode)
    {
        if (slot.Contrast is { } rule)
        {
            switch (rule.Against)
            {
                case ThemeSlots.Page:
                    yield return (ThemeNeutrals.Page(mode), rule.Minimum, "the page");
                    break;

                case ThemeSlots.BodyText:
                    yield return (ThemeNeutrals.BodyText(mode), rule.Minimum, "the document's text");
                    break;

                // A missing fill is reported as missing; there is nothing to measure against.
                default:
                    if (palette.TryGet(rule.Against, out string fill))
                    {
                        yield return (fill, rule.Minimum, $"its background, {fill}");
                    }

                    break;
            }
        }

        // mermaid draws the text outside a node - edge labels, sequence messages - in the same
        // color as the text inside one, straight onto the page.
        if (slot.Id == DiagramText)
        {
            yield return (ThemeNeutrals.Page(mode), Contrast.Text, "the page");
        }

        if (ThemeSlots.ColoredTextFills.Contains(slot.Id))
        {
            foreach (string name in ThemeSlots.TextColorNames)
            {
                if (palette.TryGet(ThemeSlots.TextColor(name), out string ink))
                {
                    yield return (ink, Contrast.Text, $"{name} text");
                }
            }
        }
    }

    private static string ContrastMessage(ThemeSlot slot, string subject, string hex, Shortfall worst)
    {
        // Further the way it already leans, unless even black or white that way would fall short:
        // a nearly black highlight has nowhere darker to go that dark text could be read on.
        bool lighter = Contrast.IsLighter(hex, worst.AgainstHex);

        if (Contrast.Ratio(lighter ? ThemeSuggestions.White : ThemeSuggestions.Black, worst.AgainstHex) < worst.Needed)
        {
            lighter = !lighter;
        }

        string direction = lighter ? "lighter" : "darker";
        string needed = worst.Needed.ToString("0.0", CultureInfo.InvariantCulture);

        // Cut rather than rounded, or 4.49 would be reported as "4.5:1, and it needs 4.5:1".
        string reached = (Math.Floor(worst.Ratio * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture);

        return IsRuledFill(slot)
            ? $"{subject} makes text on it hard to read: {worst.Against} reaches {reached}:1 against it, and it needs {needed}:1. Choose a {direction} color."
            : $"{subject} is too faint: {reached}:1 against {worst.Against}, and it needs {needed}:1. Choose a {direction} color.";
    }

    /// <summary>
    /// Text that is pure black or pure white passes every contrast check while throwing the
    /// theme's hue away, and has almost always been pushed as far as it would go by something
    /// meant to nudge it.
    /// </summary>
    private static bool IsPureTone(ThemeSlot slot, string hex) =>
        slot.Contrast is not null && !IsRuledFill(slot) && hex is (ThemeSuggestions.Black or ThemeSuggestions.White);

    private static bool IsTaskBox(ThemeSlot slot) => slot.Id is "task-check" or "task-box";

    private static bool IsGrayHighlight(ThemeSlot slot, string hex) => slot.Id == Highlight && Contrast.Spread(hex) < HighlightSpread;
}
