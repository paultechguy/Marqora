// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Repositories;

/// <summary>
/// A theme being worked on. Kept apart from the installed one, so the theme in use never breaks
/// half way through an edit.
/// </summary>
/// <param name="DraftId">The draft's own id, which is its file name. Not the theme's.</param>
/// <param name="Replaces">The installed theme this will replace, or null for a new one.</param>
/// <param name="Start">What the draft began as: what Reset Color goes back to, and what an installed theme is compared with to see whether it has changed since.</param>
/// <param name="Current">What it is now.</param>
/// <param name="Chosen">The colors set by hand, which Fix All never changes.</param>
public sealed record ThemeDraft(
    string DraftId,
    string? Replaces,
    ColorTheme Start,
    ColorTheme Current,
    IReadOnlySet<(PaletteMode Mode, string Slot)> Chosen)
{
    /// <summary>A draft starting from a theme: to replace it, or as the start of a new one.</summary>
    public static ThemeDraft From(ColorTheme theme, string? replaces = null) => new(
        Guid.NewGuid().ToString("n"),
        replaces,
        theme,
        theme,
        new HashSet<(PaletteMode Mode, string Slot)>());

    /// <summary>The draft with one color set by hand.</summary>
    public ThemeDraft WithChosen(PaletteMode mode, string slot, string hex) => this with
    {
        Current = Current.WithColor(mode, slot, hex),
        Chosen = new HashSet<(PaletteMode Mode, string Slot)>(Chosen) { (mode, slot) },
    };

    /// <summary>
    /// The draft with one color as it began. A color the start did not have stays as it is:
    /// there is nothing to go back to.
    /// </summary>
    public ThemeDraft WithReset(PaletteMode mode, string slot)
    {
        if (!Start.PaletteFor(mode).TryGet(slot, out string hex))
        {
            return this;
        }

        HashSet<(PaletteMode Mode, string Slot)> chosen = [.. Chosen];
        chosen.Remove((mode, slot));

        return this with { Current = Current.WithColor(mode, slot, hex), Chosen = chosen };
    }
}
