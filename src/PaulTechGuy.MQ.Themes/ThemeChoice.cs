// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// The themes in force, worked out from the two ids the settings hold.
///
/// An id whose theme is not there - deleted, or refused - gives Default on screen, and for
/// exports gives the screen's theme, as naming none does. Every window and every export asks
/// here, so a Word file and an HTML file made a moment apart cannot answer it differently. The
/// ids themselves are left as they were saved: the theme coming back brings the choice back.
/// </summary>
public sealed record ThemeChoice(ColorTheme Screen, ColorTheme Export)
{
    public static ThemeChoice Resolve(ThemeCatalog catalog, string? screenId, string? exportId)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        ColorTheme screen = catalog.Find(screenId);

        return new ThemeChoice(screen, catalog.Contains(exportId) ? catalog.Find(exportId) : screen);
    }
}
