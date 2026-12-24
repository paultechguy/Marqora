// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// The two colors no theme owns: the page, and the running text on it.
///
/// app.css is where the page is chosen. They are stated again here because the rules a theme
/// has to pass are measured against them wherever a theme is checked, which is not always
/// somewhere with a stylesheet to read; a test holds the two to each other.
/// </summary>
public static class ThemeNeutrals
{
    public static string Page(PaletteMode mode) => mode == PaletteMode.Dark ? "#1f1f1f" : "#ffffff";

    public static string BodyText(PaletteMode mode) => mode == PaletteMode.Dark ? "#e6e6e6" : "#1b1b1b";
}
