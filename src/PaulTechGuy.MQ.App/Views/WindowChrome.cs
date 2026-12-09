// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The caption and the page behind it, for any window that is not the main one: the palette
/// windows through <see cref="PaletteWindow"/>, and the image window, which is not a palette
/// but shows its own background just the same (docs/ImagePopout-Plan.md, D2).
///
/// One copy, because both traps it holds cost a long session to find: a code lookup of the
/// page brush follows Windows' theme rather than Marqora's, and a caption's mode is decided by
/// <see cref="AppWindowTitleBar.PreferredTheme"/>, not by its colors.
/// </summary>
internal static class WindowChrome
{
    /// <summary>An opaque color from three bytes.</summary>
    public static Windows.UI.Color Rgb(byte r, byte g, byte b) =>
        Windows.UI.Color.FromArgb(0xFF, r, g, b);

    /// <summary>
    /// The page behind a window's content.
    ///
    /// WinUI's own two values, written out rather than looked up, and this is a trap worth
    /// knowing about. A code lookup of ApplicationPageBackgroundThemeBrush resolves against the
    /// *application's* theme, which is the operating system's - but these windows follow the
    /// theme the user chose in Marqora. With Windows dark and Marqora set to light, the lookup
    /// paints a black page under light controls.
    ///
    /// It is invisible in the cheatsheet and the diagram window, which both do that lookup,
    /// because a WebView covers every pixel of them. It is extremely visible anywhere else, so
    /// any window that shows its own background should use this.
    /// </summary>
    public static SolidColorBrush SurfaceBrush(AppTheme theme) =>
        new(theme == AppTheme.Dark ? Rgb(0x20, 0x20, 0x20) : Rgb(0xF3, 0xF3, 0xF3));

    /// <summary>
    /// Paints the caption to match the page below it.
    ///
    /// Left alone, Windows draws the caption in the user's accent color, which on a window
    /// that is almost entirely one document reads as a stripe of unrelated color. The main
    /// window sidesteps this by extending its content into the title bar; these are too small
    /// to give up the caption, so the caption is colored instead.
    /// </summary>
    public static void ApplyTitleBarTheme(AppWindowTitleBar bar, AppTheme theme)
    {
        ArgumentNullException.ThrowIfNull(bar);

        bool dark = theme == AppTheme.Dark;

        /*
            Say which mode the caption is in, before saying what to paint it.

            This is the line that actually decides. PreferredTheme defaults to
            UseDefaultAppMode, which follows the *system* app mode rather than the app's - so on
            a machine with Windows in dark mode and Marqora set to light, the caption came up
            dark no matter what the colors below said. The colors were being applied inside a
            dark title bar rather than replacing it.

            The colors still earn their place: they match the caption to the page beneath it
            rather than to the stock light or dark gray, which is the whole reason this method
            exists. PreferredTheme decides the mode; the rest decides the shade.
        */
        bar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;

        Windows.UI.Color surface = dark ? Rgb(0x27, 0x27, 0x27) : Rgb(0xF6, 0xF6, 0xF6);
        Windows.UI.Color text = dark ? Rgb(0xE6, 0xE6, 0xE6) : Rgb(0x1B, 0x1B, 0x1B);
        Windows.UI.Color muted = Rgb(0x8A, 0x8A, 0x8A);
        Windows.UI.Color hover = dark ? Rgb(0x38, 0x38, 0x38) : Rgb(0xE6, 0xE6, 0xE6);
        Windows.UI.Color pressed = dark ? Rgb(0x4A, 0x4A, 0x4A) : Rgb(0xD0, 0xD0, 0xD0);

        bar.BackgroundColor = surface;
        bar.InactiveBackgroundColor = surface;
        bar.ForegroundColor = text;
        bar.InactiveForegroundColor = muted;

        bar.ButtonBackgroundColor = surface;
        bar.ButtonInactiveBackgroundColor = surface;
        bar.ButtonForegroundColor = text;
        bar.ButtonInactiveForegroundColor = muted;
        bar.ButtonHoverBackgroundColor = hover;
        bar.ButtonHoverForegroundColor = text;
        bar.ButtonPressedBackgroundColor = pressed;
        bar.ButtonPressedForegroundColor = text;
    }
}
