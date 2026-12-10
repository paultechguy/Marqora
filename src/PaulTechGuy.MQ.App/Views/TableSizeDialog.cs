// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.Abstractions.Ui;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// Asks Insert Table how many columns and rows to make. It opens on the size asked for last time
/// in this session, so a run of tables of one shape is Enter each time.
///
/// Built in code rather than XAML, matching <see cref="ListNumberingDialog"/>: the buttons come
/// from the ContentDialog template, which owns their order and emphasis, and Enter in a number
/// box commits the number and then the dialog.
/// </summary>
internal sealed class TableSizeDialog : ContentDialog
{
    // The same limits as the editor's, which brings any larger number within them anyway.
    private const int MaxColumns = 20;
    private const int MaxRows = 100;

    private readonly NumberBox _columns;
    private readonly NumberBox _rows;

    public TableSizeDialog(TableSize suggested)
    {
        Title = "Insert Table";
        PrimaryButtonText = "Insert";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        _columns = SizeBox("Columns", suggested.Columns, MaxColumns);
        _rows = SizeBox("Rows under the header", suggested.Rows, MaxRows);

        var panel = new StackPanel { Spacing = 14, MinWidth = 320 };
        panel.Children.Add(_columns);
        panel.Children.Add(_rows);
        panel.Children.Add(new TextBlock
        {
            Text = "The table goes in lined up, with the first heading selected to type over. "
                + "Tab moves to the next cell, and Tab in the last cell adds a row.",
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12,
        });

        Content = panel;
        Opened += (_, _) => _columns.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    /// <summary>The size chosen. Only meaningful when the dialog returned Primary.</summary>
    public TableSize Size => new(Read(_columns, MaxColumns), Read(_rows, MaxRows));

    private static NumberBox SizeBox(string header, int value, int maximum) => new()
    {
        Header = header,
        Value = Math.Clamp(value, 1, maximum),
        Minimum = 1,
        Maximum = maximum,
        SmallChange = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
    };

    // A box cleared to nothing reads as NaN; it means the smallest table rather than none.
    private static int Read(NumberBox box, int maximum) =>
        double.IsNaN(box.Value) ? 1 : (int)Math.Clamp(Math.Round(box.Value), 1, maximum);
}
