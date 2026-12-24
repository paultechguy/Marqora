// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.App;
using PaulTechGuy.MQ.Ui;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>
/// A color in the middle list. Changed in place as its color is, so that the list keeps its
/// scroll position and its selection through a drag.
/// </summary>
internal sealed partial class ColorRowView : ListViewItem
{
    private readonly Border _swatch = new()
    {
        Width = 22,
        Height = 22,
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),

        // Gray at half strength, which shows round a white swatch and a black one alike.
        BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0x80, 0x80, 0x80)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _hex = Parts.Caption();
    private readonly TextBlock _result = Parts.Caption();

    // Text rather than an icon, so that it can wear the error style.
    private readonly TextBlock _mark = new()
    {
        Text = "\uE7BA",
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        Style = MqStyles.ErrorCaptionText,
    };

    public ColorRowView(ColorRow row)
    {
        var label = new TextBlock
        {
            Text = row.Slot.Label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var outcome = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        outcome.Children.Add(_mark);
        outcome.Children.Add(_result);

        var grid = new Grid { ColumnSpacing = 10 };
        Parts.Columns(grid, GridLength.Auto, Parts.Star, new GridLength(62), new GridLength(134));
        Parts.Put(grid, _swatch, column: 0);
        Parts.Put(grid, label, column: 1);
        Parts.Put(grid, _hex, column: 2);
        Parts.Put(grid, outcome, column: 3);

        Content = grid;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        MinHeight = 34;
        Padding = new Thickness(10, 0, 10, 0);
        ToolTipService.SetToolTip(this, row.Slot.Meaning);

        Row = row;
        Show(row);
    }

    public ColorRow Row { get; private set; }

    public void Show(ColorRow row)
    {
        Row = row;

        bool fails = row.Problems.Count > 0;

        _swatch.Background = row.Hex is { } hex ? new SolidColorBrush(HexColor.Parse(hex, nameof(ColorRow))) : null;
        _hex.Text = row.Hex ?? string.Empty;
        _result.Text = row.Result;
        _result.Style = fails ? MqStyles.ErrorCaptionText : MqStyles.CaptionText;
        _result.FontWeight = fails ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        _mark.Visibility = fails ? Visibility.Visible : Visibility.Collapsed;

        AutomationProperties.SetName(this, row.Spoken);
    }
}
