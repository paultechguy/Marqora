// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Themes;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The two ways to choose a color theme from the window: View > Color Theme, and the gallery
/// on the toolbar.
///
/// Both are built from the themes there are, so one added as a file shows up in each with
/// nothing to edit here. The user's own can come and go while the window is open: the menu is
/// built again when they do, and the gallery each time it opens. Both end with the way into the
/// theme manager. The menu is for the keyboard and for anyone who knows the name they want; the
/// gallery is for looking. Pointing at a card shows that theme on the real
/// preview without choosing it - the moment the feature exists for - and a click keeps it.
/// The previewed theme holds while the gallery is open, and the document under it still scrolls,
/// so more of it can be read in that theme. Closing the gallery any way but a click on a card -
/// Escape, a click elsewhere - puts back the theme that was in force.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The colors a card shows below its sample heading - one row that reads as the theme.</summary>
    private static readonly string[] CardSwatches =
        ["link", "callout-tip-bar", "callout-important-bar", "callout-warning-bar", "syntax-keyword"];

    /// <summary>The theme a gallery card is showing on the preview, or null when none is.</summary>
    private string? _galleryPreview;

    /// <summary>Set by a click on a card, so the flyout closing behind it does not put the old theme back.</summary>
    private bool _galleryKept;

    /// <summary>With more themes than this the gallery offers a filter. Fewer can be taken in at a glance.</summary>
    private const int ThemesWithoutFilter = 12;

    /// <summary>The mark on a theme the user made: a person.</summary>
    private const string UserThemeGlyph = "\uE77B";

    /// <summary>Each card's frame and the color its ring takes when it is the one being previewed.</summary>
    private readonly Dictionary<string, (Border Frame, Brush Ring)> _galleryRings = new(StringComparer.Ordinal);

    /// <summary>
    /// The page behind the preview, in the theme the window is wearing. Read by the WebView's
    /// own background and by the gallery's cards, which sit a theme's colors on the page they
    /// will be read against.
    /// </summary>
    private static Windows.UI.Color PageColor(bool dark) =>
        HexColor.Parse(ThemeNeutrals.Page(dark ? PaletteMode.Dark : PaletteMode.Light), nameof(ThemeNeutrals));

    /// <summary>What a theme's tooltip says: its description, and whose it is when it is the user's.</summary>
    private string DescribeColorTheme(ColorTheme theme) =>
        ViewModel.IsUserColorTheme(theme.Id) ? $"{theme.Description}\nYour theme" : theme.Description;

    /// <summary>Lists the themes on the menu, in place of the ones it listed before.</summary>
    private void FillColorThemeMenu()
    {
        ColorThemeMenu.Items.Clear();

        foreach (ColorTheme theme in ViewModel.UserColorThemes)
        {
            ToggleMenuFlyoutItem item = BuildMenuItem(theme);
            item.Icon = new FontIcon { Glyph = UserThemeGlyph };
            AutomationProperties.SetName(item, $"{theme.Name}, your theme");
            ColorThemeMenu.Items.Add(item);
        }

        if (ColorThemeMenu.Items.Count > 0)
        {
            ColorThemeMenu.Items.Add(new MenuFlyoutSeparator());
        }

        foreach (ColorTheme theme in ViewModel.BuiltInColorThemes)
        {
            ColorThemeMenu.Items.Add(BuildMenuItem(theme));
        }

        var manage = new MenuFlyoutItem { Text = "Manage Themes...", Command = ViewModel.ManageThemesCommand };
        ToolTipService.SetToolTip(manage, "Make, change, import and export color themes of your own");

        ColorThemeMenu.Items.Add(new MenuFlyoutSeparator());
        ColorThemeMenu.Items.Add(manage);

        ShowChosenColorTheme(ViewModel.ColorThemeId);
    }

    private ToggleMenuFlyoutItem BuildMenuItem(ColorTheme theme)
    {
        var item = new ToggleMenuFlyoutItem
        {
            Text = theme.Name,
            Tag = theme.Id,
            Command = ViewModel.SetColorThemeCommand,
            CommandParameter = theme.Id,
        };

        ToolTipService.SetToolTip(item, DescribeColorTheme(theme));

        // A toggle flips itself when clicked, which would leave the theme already in force
        // unchecked when it is picked again; putting the marks right here keeps exactly one.
        item.Click += (_, _) => ShowChosenColorTheme(theme.Id);

        return item;
    }

    /// <summary>Wires the gallery. Once, however often the themes change.</summary>
    private void WireColorThemeGallery()
    {
        // Built as the gallery opens rather than here, because a card shows the theme in the
        // mode the window is wearing, and that can change between one opening and the next.
        ColorThemeFlyout.Opening += (_, _) => FillGallery();
        ColorThemeFlyout.Closed += (_, _) =>
        {
            if (!_galleryKept)
            {
                EndGalleryPreview();
            }
        };

        ColorThemeGallery.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: string id })
            {
                _galleryKept = true;
                _galleryPreview = null;
                ColorThemeFlyout.Hide();
                ViewModel.SetColorThemeCommand.Execute(id);
            }
        };

        // The arrow keys preview as the pointer does. Keyboard focus only: the flyout puts
        // focus on the first card as it opens, and that is not the user pointing at Default.
        ColorThemeGallery.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is GridViewItem { FocusState: FocusState.Keyboard, Content: FrameworkElement { Tag: string id } })
            {
                PreviewFromGallery(id);
            }
        };

        // The document stays live under the open gallery, so the previewed theme can be read
        // further down than the screen showed: the wheel scrolls either pane, through the
        // flyout's light-dismiss overlay, which otherwise swallows it. The source and the
        // preview are one browser surface, so passing input to it covers both. A click there
        // still closes the gallery, and closing it without a click puts the old theme back.
        //
        // Which is also why leaving the cards does not end the preview: the pointer has to
        // cross onto the document to scroll it, and arriving to find the old theme back would
        // defeat the point. The preview holds until another card is pointed at, or the gallery
        // closes.
        ColorThemeFlyout.OverlayInputPassThroughElement = PreviewSurface;

        ColorThemeManage.Click += (_, _) => ManageThemesFromGallery(null);
        ColorThemeRefusedLink.Click += (_, _) => ManageThemesFromGallery(RefusedThemeToOpen());

        ColorThemeFilter.TextChanged += (_, _) => ShowCards();
        ColorThemeFilter.KeyDown += (_, e) =>
        {
            // Escape empties the box first, and closes the gallery when it is empty already.
            if (e.Key == VirtualKey.Escape && ColorThemeFilter.Text.Length > 0)
            {
                e.Handled = true;
                ColorThemeFilter.Text = string.Empty;
            }
            else if (e.Key == VirtualKey.Down && ColorThemeGallery.ContainerFromIndex(0) is GridViewItem first)
            {
                e.Handled = true;
                first.Focus(FocusState.Keyboard);
            }
        };

        // The theme in force in view, so a theme late in the list is not hidden below the fold.
        ColorThemeFlyout.Opened += (_, _) =>
        {
            if (ColorThemeGallery.Items.OfType<FrameworkElement>()
                    .FirstOrDefault(card => card.Tag as string == ViewModel.ColorThemeId) is { } chosen)
            {
                ColorThemeGallery.ScrollIntoView(chosen);
            }
        };
    }

    /// <summary>The check marks: on the menu now, and on the gallery the next time it opens.</summary>
    private void ShowChosenColorTheme(string themeId)
    {
        foreach (MenuFlyoutItemBase entry in ColorThemeMenu.Items)
        {
            if (entry is ToggleMenuFlyoutItem item)
            {
                item.IsChecked = string.Equals(item.Tag as string, themeId, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Closes the gallery, which puts the theme in force back, and opens the manager.</summary>
    private void ManageThemesFromGallery(string? themeId)
    {
        ColorThemeFlyout.Hide();
        ViewModel.ManageThemesCommand.Execute(themeId);
    }

    /// <summary>The first refused theme the manager can be sent to. One too broken to have an id has none.</summary>
    private string? RefusedThemeToOpen() =>
        ViewModel.RefusedColorThemes.Select(refused => refused.Theme?.Id).FirstOrDefault(id => id is not null);

    private void FillGallery()
    {
        _galleryKept = false;
        _galleryPreview = null;
        ViewModel.RefreshColorThemes();

        // Exports in a theme of their own: say so, or the gallery would be promising that what is
        // previewed here is what a PDF will look like.
        if (ViewModel.ExportColorThemeChoice is { } export)
        {
            string name = ViewModel.ColorThemes.FirstOrDefault(t => t.Id == export)?.Name ?? export;

            ColorThemeExportNote.Text = $"Exports use {name}, as chosen in Preferences, whatever is picked here.";
            ColorThemeExportNote.Visibility = Visibility.Visible;
        }
        else
        {
            ColorThemeExportNote.Visibility = Visibility.Collapsed;
        }

        int refused = ViewModel.RefusedColorThemes.Count;

        ColorThemeRefusedText.Text = refused == 1
            ? "1 of your themes needs attention."
            : $"{refused} of your themes need attention.";
        ColorThemeRefused.Visibility = refused > 0 ? Visibility.Visible : Visibility.Collapsed;

        ColorThemeFilter.Visibility = ViewModel.ColorThemes.Count > ThemesWithoutFilter ? Visibility.Visible : Visibility.Collapsed;

        // Emptying the box fills the gallery too, but only when there was something in it.
        ColorThemeFilter.Text = string.Empty;
        ShowCards();
    }

    /// <summary>
    /// Puts the themes the filter finds in the gallery: the user's own first, each group under
    /// its heading. Somebody with no themes of their own sees plain cards, since a single
    /// heading would tell them nothing.
    /// </summary>
    private void ShowCards()
    {
        _galleryRings.Clear();

        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        string wanted = ColorThemeFilter.Text.Trim();

        ColorThemeGroup Group(string title, IEnumerable<ColorTheme> themes, bool yours) => new(
            title,
            themes
                .Where(theme => theme.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)
                    || theme.Description.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
                .Select(theme => BuildCard(theme, dark, theme.Id == ViewModel.ColorThemeId, yours)));

        ColorThemeGroup yours = Group("Your themes", ViewModel.UserColorThemes, yours: true);
        ColorThemeGroup builtIn = Group("Built-in", ViewModel.BuiltInColorThemes, yours: false);

        ColorThemeGallery.ItemsSource = ViewModel.UserColorThemes.Any()
            ? new CollectionViewSource
            {
                IsSourceGrouped = true,
                Source = new List<ColorThemeGroup>(new[] { yours, builtIn }.Where(group => group.Count > 0)),
            }.View
            : builtIn;

        ColorThemeNoMatch.Text = $"No theme matches \"{wanted}\".";
        ColorThemeNoMatch.Visibility = yours.Count + builtIn.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // New cards, so the ring goes back on the one being previewed if it is still here.
        HighlightCard(_galleryPreview);
    }

    /// <summary>
    /// One card: the theme's heading color and a row of its accents on the page it will be read
    /// against, and its name beneath, checked when it is the theme in force.
    ///
    /// Drawn from the palette rather than from a picture, so a new theme needs no artwork. The
    /// brushes are plain colors from the theme file, not theme resources looked up in code -
    /// those resolve against Windows' theme rather than Marqora's, which is the trap
    /// Button-App-Standards.md records.
    /// </summary>
    private Border BuildCard(ColorTheme theme, bool dark, bool chosen, bool yours)
    {
        ThemePalette palette = theme.PaletteFor(dark ? PaletteMode.Dark : PaletteMode.Light);

        SolidColorBrush Brush(string slot) => new(HexColor.Parse(palette[slot], theme.Id));

        var swatches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 10, 10),
        };

        foreach (string slot in CardSwatches)
        {
            swatches.Children.Add(new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Brush(slot),
            });
        }

        var sample = new Grid
        {
            Width = 136,
            Height = 76,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("table-border"),
            Background = new SolidColorBrush(PageColor(dark)),
        };

        sample.Children.Add(new TextBlock
        {
            Text = "Aa",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("heading-1"),
            Margin = new Thickness(10, 4, 0, 0),
        });

        sample.Children.Add(swatches);

        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        if (yours)
        {
            name.Children.Add(new FontIcon { Glyph = UserThemeGlyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        }

        name.Children.Add(new TextBlock
        {
            Text = theme.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,

            // What the card's width leaves once the marks beside the name have theirs.
            MaxWidth = 136 - (yours ? 18 : 0) - (chosen ? 18 : 0),
        });

        if (chosen)
        {
            name.Children.Add(new FontIcon { Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        }

        var content = new StackPanel { Spacing = 6 };

        content.Children.Add(sample);
        content.Children.Add(name);

        // The ring the previewed card wears - see HighlightCard. Always two pixels and simply
        // transparent until then, so lighting it moves nothing. Its color is the card's own link
        // color, so the ring is part of the theme being shown rather than the app's chrome.
        var card = new Border
        {
            Child = content,
            Tag = theme.Id,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };

        _galleryRings[theme.Id] = (card, Brush("link"));

        ToolTipService.SetToolTip(card, DescribeColorTheme(theme));
        AutomationProperties.SetName(card, $"{theme.Name}{(yours ? ", your theme" : string.Empty)}{(chosen ? ", current theme" : string.Empty)}");

        card.PointerEntered += (_, _) => PreviewFromGallery(theme.Id);

        return card;
    }

    /// <summary>
    /// Shows a card's theme on the preview. The theme in force is put back rather than
    /// previewed, so pointing at its own card ends the preview instead of starting one.
    /// </summary>
    private void PreviewFromGallery(string themeId)
    {
        HighlightCard(themeId);

        if (themeId == _galleryPreview)
        {
            return;
        }

        if (themeId == ViewModel.ColorThemeId)
        {
            EndGalleryPreview();
            return;
        }

        _galleryPreview = themeId;
        _ = ViewModel.PreviewColorThemeAsync(themeId);
    }

    /// <summary>
    /// Rings the card being pointed at or reached with the keyboard, a step stronger than the
    /// hover tint every card already gets, and takes the ring off the rest. Null rings none.
    /// </summary>
    private void HighlightCard(string? themeId)
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        foreach ((string id, (Border frame, Brush ring)) in _galleryRings)
        {
            frame.BorderBrush = id == themeId ? ring : clear;
        }

        string? name = themeId is null ? null : ViewModel.ColorThemes.FirstOrDefault(t => t.Id == themeId)?.Name;

        ColorThemePreviewLabel.Text = name switch
        {
            null => string.Empty,
            _ when themeId == ViewModel.ColorThemeId => $"{name}, the current theme",
            _ => $"Previewing {name}",
        };
    }

    /// <summary>
    /// The themes changed with the gallery open, which put the chosen one back on the preview.
    /// The cards stay as they are - rebuilding them would move the one under the pointer - and
    /// the theme being looked at is shown again, unless it is the one that went.
    /// </summary>
    private void ResumeGalleryPreview()
    {
        if (_galleryPreview is not { } themeId)
        {
            return;
        }

        if (ViewModel.ColorThemes.Any(theme => theme.Id == themeId))
        {
            _ = ViewModel.PreviewColorThemeAsync(themeId);
        }
        else
        {
            _galleryPreview = null;
            HighlightCard(null);
        }
    }

    private void EndGalleryPreview()
    {
        if (_galleryPreview is null)
        {
            return;
        }

        _galleryPreview = null;
        _ = ViewModel.EndColorThemePreviewAsync();
    }
}
