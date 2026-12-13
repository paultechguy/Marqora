// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Editing;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// Asks Convert to Table how to split the text, and shows the table it will make before anything is
/// written. Paste as Table and Insert > Table from CSV File use it too, under their own titles.
///
/// The separator opens on what the text was found to use, marked "(detected)", or on the one used
/// last when nothing was sure enough. Every change redraws the preview straight away; the preview
/// is the first rows only, so a large file costs no more to look at than a small one, and the full
/// count for the summary is worked out off the UI thread.
///
/// Built in code, like <see cref="TableSizeDialog"/>: the buttons come from the ContentDialog
/// template, which owns their order and emphasis. Convert is the default, unless the table would
/// be large enough that Enter should not be the easy way to make it.
/// </summary>
internal sealed class ConvertToTableDialog : ContentDialog
{
    private const int PreviewRows = 40;

    private static readonly (TableSeparator Separator, string Label)[] Separators =
    [
        (TableSeparator.Tab, "Tab"),
        (TableSeparator.Comma, "Comma"),
        (TableSeparator.Semicolon, "Semicolon"),
        (TableSeparator.Pipe, "Pipe"),
        (TableSeparator.Aligned, "Aligned columns"),
        (TableSeparator.Other, "Other"),
    ];

    private readonly string _text;
    private readonly IReadOnlyList<string> _sourceNotes;
    private readonly RadioButtons _separator;
    private readonly TextBox _other;
    private readonly CheckBox _header;
    private readonly CheckBox _quotes;
    private readonly CheckBox _skipBlank;
    private readonly CheckBox _alignNumbers;
    private readonly TextBlock _preview;
    private readonly TextBlock _summary;
    private int _generation;

    /// <param name="text">The text to convert.</param>
    /// <param name="start">The options to open on.</param>
    /// <param name="detected">The separator the text was found to use, or null when nothing was sure.</param>
    /// <param name="notes">What was taken off the text before it reached here: list markers, a fence.</param>
    /// <param name="verb">The commit button's word: Convert, or Insert for a file.</param>
    public ConvertToTableDialog(string text, ConvertToTableOptions start, TableSeparator? detected, IReadOnlyList<string> notes, string title, string verb)
    {
        _text = text;
        _sourceNotes = notes;

        Title = title;
        PrimaryButtonText = verb;
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 900.0;

        _other = new TextBox
        {
            Text = start.OtherSeparator,
            MaxLength = 1,
            Width = 40,
            PlaceholderText = "^",
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(_other, "The character to split on, for Other");

        _separator = new RadioButtons { Header = "Separator", MaxColumns = 3 };

        foreach ((TableSeparator separator, string label) in Separators)
        {
            string name = separator == detected ? label + " (detected)" : label;

            if (separator != TableSeparator.Other)
            {
                _separator.Items.Add(name);
                continue;
            }

            // The character box is part of the Other choice, right beside its label, rather than
            // a control of its own after the group: with the choices in columns, that put it past
            // the right edge of the grid, far from the button it belongs to.
            var other = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            other.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            other.Children.Add(_other);
            _separator.Items.Add(other);
        }

        _separator.SelectedIndex = Array.FindIndex(Separators, s => s.Separator == start.Separator);

        _header = new CheckBox { Content = "First row is the header", IsChecked = start.FirstRowIsHeader };
        _quotes = new CheckBox { Content = "Text in double quotes is one cell", IsChecked = start.Quotes };
        _skipBlank = new CheckBox { Content = "Skip blank lines", IsChecked = start.SkipBlankLines };
        _alignNumbers = new CheckBox { Content = "Right-align number columns", IsChecked = start.AlignNumbers };

        _preview = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true,
        };

        _summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };

        var options = new StackPanel { Spacing = 2 };
        options.Children.Add(_header);
        options.Children.Add(_quotes);
        options.Children.Add(_skipBlank);
        options.Children.Add(_alignNumbers);

        var choices = new Grid { ColumnSpacing = 32 };
        choices.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        choices.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(options, 1);
        choices.Children.Add(_separator);
        choices.Children.Add(options);

        // About twelve rows of the preview, scrolling both ways; no wrapping, so columns stay lined up.
        var scroller = new ScrollViewer
        {
            Content = _preview,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            Height = 230,
            Padding = new Thickness(8),
        };

        Border previewBox = Frame();
        previewBox.Child = scroller;

        var panel = new StackPanel { Spacing = 14, MinWidth = 640 };
        panel.Children.Add(choices);
        panel.Children.Add(new TextBlock { Text = "Preview", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(previewBox);
        panel.Children.Add(_summary);

        Content = panel;

        _separator.SelectionChanged += (_, _) => Refresh();
        // Clicking into the box picks Other, as typing in it does.
        _other.GotFocus += (_, _) =>
        {
            if (Chosen != TableSeparator.Other)
            {
                _separator.SelectedIndex = Array.FindIndex(Separators, s => s.Separator == TableSeparator.Other);
            }
        };

        _other.TextChanged += (_, _) =>
        {
            if (_other.Text.Length > 0 && Chosen != TableSeparator.Other)
            {
                _separator.SelectedIndex = Array.FindIndex(Separators, s => s.Separator == TableSeparator.Other);
            }

            Refresh();
        };

        foreach (CheckBox box in new[] { _header, _quotes, _skipBlank, _alignNumbers })
        {
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
        }

        Opened += (_, _) => _separator.Focus(FocusState.Programmatic);
        Refresh();
    }

    /// <summary>The options chosen. Only meaningful when the dialog returned Primary.</summary>
    public ConvertToTableOptions Options => new(
        Chosen,
        _other.Text,
        _header.IsChecked == true,
        _quotes.IsChecked == true,
        _skipBlank.IsChecked == true,
        _alignNumbers.IsChecked == true);

    private TableSeparator Chosen =>
        _separator.SelectedIndex >= 0 ? Separators[_separator.SelectedIndex].Separator : TableSeparator.Tab;

    private void Refresh()
    {
        ConvertToTableOptions options = Options;
        TableConversion preview = TableFromDelimited.Build(_text, options, PreviewRows);
        int generation = ++_generation;

        _preview.Text = preview.IsEmpty ? string.Empty : string.Join("\n", preview.Lines);

        if (preview.IsEmpty)
        {
            ShowSummary(preview.Notes.Count > 0 ? preview.Notes[0] : "Nothing to convert", warning: false);
            IsPrimaryButtonEnabled = false;

            return;
        }

        IsPrimaryButtonEnabled = true;
        ShowSummary(Describe(preview.Columns, null, preview.Notes), warning: false);

        // The full count, for the summary and the size limits, off the UI thread: a 20 MB file is
        // read whole here and nowhere else before Convert.
        _ = Task.Run(() => TableFromDelimited.Build(_text, options)).ContinueWith(
            done =>
            {
                if (generation != _generation || done.IsFaulted)
                {
                    return;
                }

                TableConversion full = done.Result;

                if (full.Rows > TableFromDelimited.MaxRows)
                {
                    ShowSummary($"Too large for a markdown table: {TableFromDelimited.RowsText(full.Rows)}", warning: true);
                    IsPrimaryButtonEnabled = false;

                    return;
                }

                bool large = full.Rows > TableFromDelimited.LargeRows;

                DefaultButton = large ? ContentDialogButton.Close : ContentDialogButton.Primary;
                ShowSummary(
                    Describe(full.Columns, full.Rows, full.Notes) + (large ? ". A table this long is hard to read and edit as markdown" : string.Empty),
                    warning: large);
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    private string Describe(int columns, int? rows, IReadOnlyList<string> notes)
    {
        string size = (rows is { } r ? TableFromDelimited.RowsText(r) + ", " : string.Empty)
            + (columns == 1 ? "1 column" : $"{columns} columns");

        List<string> parts = [size, .. _sourceNotes, .. notes];

        if (columns == 1)
        {
            parts.Add("One column; choose a separator to split");
        }

        return string.Join(". ", parts);
    }

    /// <summary>
    /// The preview's frame. Its brushes are theme resources in markup rather than looked up in
    /// code: a lookup in code resolves against the operating system's theme, not the one chosen
    /// in Marqora, and a dark dialog would get a light frame.
    /// </summary>
    private static Border Frame() => (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' "
        + "BorderThickness='1' CornerRadius='4' "
        + "BorderBrush='{ThemeResource CardStrokeColorDefaultBrush}' "
        + "Background='{ThemeResource CardBackgroundFillColorSecondaryBrush}' />");

    private void ShowSummary(string text, bool warning)
    {
        _summary.Inlines.Clear();
        _summary.Inlines.Add(new Run { Text = text, FontWeight = warning ? FontWeights.Bold : FontWeights.Normal });
    }
}
