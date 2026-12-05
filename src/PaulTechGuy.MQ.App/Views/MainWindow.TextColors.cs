// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.App.ViewModels;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The format bar's Text Color and Background Color split buttons (docs/TextColor-Plan.md, D5
/// and D7): the stripe under each glyph, and the swatches each arrow opens.
///
/// Every color shown here comes from the catalog's shared document colors, in the mode the
/// window is wearing, so a swatch is the color the preview will draw. None is written here.
/// They are plain brushes from the theme file rather than theme resources looked up in code,
/// for the reason the color-theme gallery gives.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How many swatches a row of the flyout holds.</summary>
    private const int SwatchesPerRow = 5;

    private void InitializeTextColors()
    {
        TextColorFlyout.Opening += (_, _) => TextColorFlyout.Content = BuildSwatches(ColorKind.Text, TextColorFlyout);
        FillColorFlyout.Opening += (_, _) => FillColorFlyout.Content = BuildSwatches(ColorKind.Fill, FillColorFlyout);
        TextColorFlyout.Opened += (_, _) => FocusCurrentSwatch(TextColorFlyout);
        FillColorFlyout.Opened += (_, _) => FocusCurrentSwatch(FillColorFlyout);

        // A double-click keeps the brush painting. Windows raises it on the second press, after the
        // first click has armed the brush once, and sends no second click. handledEventsToo because
        // the button marks the pointer events it uses as handled.
        FormatBrushButton.AddHandler(
            UIElement.DoubleTappedEvent,
            new Microsoft.UI.Xaml.Input.DoubleTappedEventHandler((_, _) => ViewModel.ToggleFormatBrushCommand.Execute("sticky")),
            handledEventsToo: true);


        ViewModel.PropertyChanged += OnTextColorSettingChanged;
        RootGrid.ActualThemeChanged += (_, _) => PaintColorStripes();

        PaintColorStripes();
    }

    private void OnTextColorSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModel.LastTextColor) or nameof(ViewModel.LastFillColor))
        {
            PaintColorStripes();
        }
    }

    /// <summary>The stripes under the two glyphs: what a click on each button's main part will apply.</summary>
    private void PaintColorStripes()
    {
        TextColorStripe.Fill = SwatchBrush(ColorKind.Text, ViewModel.LastTextColor);
        FillColorStripe.Fill = SwatchBrush(ColorKind.Fill, ViewModel.LastFillColor);

        ToolTipService.SetToolTip(TextColorButton, $"Text color: {ColorTitle(ViewModel.LastTextColor)} (Ctrl+Shift+J)");
        ToolTipService.SetToolTip(FillColorButton, $"Background color: {ColorTitle(ViewModel.LastFillColor)} (Ctrl+Shift+G)");
    }

    /// <summary>
    /// A grid of swatches, each with its name under it, and None last. Arrow keys move between
    /// them and Enter picks one, which is GridView's own keyboard handling.
    ///
    /// The last color picked, the one the stripe shows, is the selected swatch, and the arrow
    /// keys start from it. The selection stays on it while focus moves, so the grid keeps saying
    /// which color is current; a pick goes through ItemClick, never through the selection.
    /// </summary>
    private GridView BuildSwatches(ColorKind kind, Flyout flyout)
    {
        var grid = new GridView
        {
            SelectionMode = ListViewSelectionMode.Single,
            SingleSelectionFollowsFocus = false,
            IsItemClickEnabled = true,
            ItemsPanel = SwatchPanel(),
        };

        AutomationProperties.SetName(grid, kind == ColorKind.Text ? "Text colors" : "Background colors");

        string current = kind == ColorKind.Text ? ViewModel.LastTextColor : ViewModel.LastFillColor;

        foreach (string name in MainViewModel.ColorNames(kind))
        {
            StackPanel swatch = Swatch(kind, name);
            grid.Items.Add(swatch);

            if (name == current)
            {
                grid.SelectedItem = swatch;
            }
        }

        grid.Items.Add(Swatch(kind, null));

        grid.ItemClick += (_, e) =>
        {
            flyout.Hide();

            if (e.ClickedItem is FrameworkElement { Tag: string parameter })
            {
                ViewModel.ApplyColorCommand.Execute(parameter);
            }
        };

        return grid;
    }

    /// <summary>
    /// Puts focus on the current color's swatch, so the arrow keys start there. Queued, because
    /// the flyout moves focus to its first item as it opens and the swatches are not laid out
    /// until then.
    /// </summary>
    private void FocusCurrentSwatch(Flyout flyout) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (flyout.Content is GridView { SelectedItem: { } current } grid
                && grid.ContainerFromItem(current) is GridViewItem item)
            {
                item.Focus(FocusState.Programmatic);
            }
        });

    private static ItemsPanelTemplate SwatchPanel() =>
        (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <ItemsPanelTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <ItemsWrapGrid Orientation="Horizontal" MaximumRowsOrColumns="{SwatchesPerRow}" />
            </ItemsPanelTemplate>
            """));

    /// <summary>
    /// One swatch. A text color is a letter in that color on the page; a background is a chip of
    /// that color. None is an empty chip with a slash. The name sits under each, because a
    /// color alone does not say which of two close ones it is.
    /// </summary>
    private StackPanel Swatch(ColorKind kind, string? name)
    {
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        string label = name is null ? "None" : ColorTitle(name);
        string spoken = name is null
            ? (kind == ColorKind.Text ? "No text color" : "No background color")
            : $"{label} {(kind == ColorKind.Text ? "text" : "background")}";

        var chip = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Shared("table-border", dark),
            Background = kind == ColorKind.Fill && name is not null
                ? SwatchBrush(kind, name)
                : new SolidColorBrush(PageColor(dark)),
        };

        if (kind == ColorKind.Text && name is not null)
        {
            chip.Child = new TextBlock
            {
                Text = "A",
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = SwatchBrush(kind, name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else if (name is null)
        {
            chip.Child = new FontIcon
            {
                Glyph = "",
                FontSize = 14,
                Foreground = Shared("table-border", dark),
            };
        }

        var swatch = new StackPanel
        {
            Width = 52,
            Spacing = 3,
            Padding = new Thickness(0, 4, 0, 4),
            Tag = $"{(kind == ColorKind.Text ? "text" : "fill")}:{name ?? "none"}",
            Children =
            {
                chip,
                new TextBlock
                {
                    Text = label,
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };

        AutomationProperties.SetName(swatch, spoken);
        ToolTipService.SetToolTip(swatch, spoken);

        return swatch;
    }

    /// <summary>A shared color in the window's mode. Every theme carries the same values, so the theme in force is as good as any.</summary>
    private SolidColorBrush SwatchBrush(ColorKind kind, string name) =>
        Shared(kind == ColorKind.Text ? ThemeSlots.TextColor(name) : ThemeSlots.TextFill(name), RootGrid.ActualTheme == ElementTheme.Dark);

    private SolidColorBrush Shared(string slot, bool dark)
    {
        ColorTheme theme = ViewModel.ColorThemes.FirstOrDefault(t => t.Id == ViewModel.ColorThemeId) ?? ViewModel.ColorThemes[0];
        ThemePalette palette = theme.PaletteFor(dark ? PaletteMode.Dark : PaletteMode.Light);

        return new SolidColorBrush(HexColor.Parse(palette[slot], theme.Id));
    }

    private static string ColorTitle(string name) => char.ToUpperInvariant(name[0]) + name[1..];
}
