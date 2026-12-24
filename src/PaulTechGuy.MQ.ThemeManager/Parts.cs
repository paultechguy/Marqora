// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.Ui;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>The small pieces the window is put together from.</summary>
internal static class Parts
{
    public static GridLength Star { get; } = new(1, GridUnitType.Star);

    /// <summary>Quieter text. By style, not by a brush looked up here, so it follows light and dark.</summary>
    public static TextBlock Caption(string text = "") => new() { Text = text, Style = MqStyles.CaptionText };

    public static Button Tool(string text, Action click)
    {
        var button = new Button { Content = text, Style = MqStyles.ToolButton };
        button.Click += (_, _) => click();

        return button;
    }

    /// <summary>
    /// A heading inside a list. Disabled, so that arrow keys and clicks pass it by; the list
    /// sets the disabled opacity to full, or it would look like an item that is unavailable.
    /// </summary>
    public static ListViewItem Heading(string text) => new()
    {
        Content = new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) },
        IsEnabled = false,
        IsTabStop = false,
        MinHeight = 0,
        Padding = new Thickness(10, 0, 10, 0),
    };

    /// <summary>A sentence in a list, in place of items.</summary>
    public static ListViewItem Remark(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
        IsEnabled = false,
        IsTabStop = false,
        Padding = new Thickness(10, 4, 10, 4),
    };

    public static ListView List(string name)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        list.Resources["ListViewItemDisabledThemeOpacity"] = 1.0;
        AutomationProperties.SetName(list, name);

        return list;
    }

    public static void Columns(Grid grid, params GridLength[] widths)
    {
        foreach (GridLength width in widths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
    }

    public static void Rows(Grid grid, params GridLength[] heights)
    {
        foreach (GridLength height in heights)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
        }
    }

    public static void Put(Grid grid, FrameworkElement element, int row = 0, int column = 0)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
}
