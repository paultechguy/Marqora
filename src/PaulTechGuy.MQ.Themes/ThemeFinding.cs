// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>Which rule a theme broke.</summary>
public enum ThemeRule
{
    /// <summary>The file is not a theme file, or says something about itself that it may not.</summary>
    File,

    /// <summary>The id is not one a file could be named by.</summary>
    Id,

    /// <summary>The name or the description is empty, too long, or holds something invisible.</summary>
    Text,

    /// <summary>A color that is not a slot, is not the theme's to set, or is not #rrggbb.</summary>
    Color,

    /// <summary>A slot the theme has to name and does not.</summary>
    Missing,

    /// <summary>Text or a mark too close to what it is seen on, or a fill too close to its text.</summary>
    Contrast,

    /// <summary>Text that is pure black or pure white.</summary>
    BlackOrWhite,

    /// <summary>A highlight with no hue.</summary>
    GrayHighlight,

    /// <summary>The id or the name belongs to another theme.</summary>
    Duplicate,
}

/// <summary>
/// One thing wrong with a theme, and a sentence saying so to the person who made it.
///
/// The sentence is written here, beside the rule, so that wherever a theme is refused the
/// reason reads the same. The rest is for whoever wants to show it as something other than a
/// sentence: the color it is about, and how far that color got.
/// </summary>
public sealed record ThemeFinding(ThemeRule Rule, string Message)
{
    /// <summary>The palette it is in, or null when it is about the file.</summary>
    public PaletteMode? Mode { get; init; }

    /// <summary>The slot it is about, or null.</summary>
    public string? Slot { get; init; }

    /// <summary>The contrast reached, for <see cref="ThemeRule.Contrast"/>.</summary>
    public double? Ratio { get; init; }

    /// <summary>The contrast needed, for <see cref="ThemeRule.Contrast"/>.</summary>
    public double? Needed { get; init; }
}
