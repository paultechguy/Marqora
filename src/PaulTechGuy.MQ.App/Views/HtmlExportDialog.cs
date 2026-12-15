// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// What an HTML export asks before the Save As picker: the name the page goes by, and whether
/// it opens with a contents list.
///
/// Built in code, as <see cref="WordExportDialog"/> is, and opened on the setup held in
/// preferences, which the caller saves again afterwards. One column: there is no page to set
/// up, so none of the paper questions the other two export dialogs ask, and none of the shared
/// <see cref="ExportLayout"/> boxes - a web page has no cover and no running header, and its
/// contents box is its own (<see cref="HtmlExportSetup"/>).
/// </summary>
internal sealed class HtmlExportDialog : ContentDialog
{
    private readonly DocumentNameField _name;
    private readonly CheckBox _contents;

    public HtmlExportDialog(string documentName, string suggestedTitle, HtmlExportSetup current)
    {
        ArgumentNullException.ThrowIfNull(current);

        Title = "Export to HTML";
        PrimaryButtonText = "Export";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        _name = new DocumentNameField(suggestedTitle, "The name a browser shows for the page");
        _contents = new CheckBox { Content = "Table of contents", IsChecked = current.IncludeTableOfContents };

        // Export stays gray while the Document name box holds nothing usable.
        IsPrimaryButtonEnabled = _name.IsValid;
        _name.ValidityChanged += (_, _) => IsPrimaryButtonEnabled = _name.IsValid;

        Content = BuildContent(documentName);
    }

    /// <summary>
    /// What the user chose. Only meaningful when the dialog returned Primary. The layout slot
    /// carries the default and is not read: an HTML export draws none of it.
    /// </summary>
    public ExportChoice<HtmlExportSetup> Choice => new(
        new HtmlExportSetup { IncludeTableOfContents = _contents.IsChecked ?? false },
        ExportLayout.Default,
        _name.ChosenTitle);

    private StackPanel BuildContent(string documentName)
    {
        StackPanel content = DialogFields.Column();

        content.Children.Add(new TextBlock
        {
            Text = documentName,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        content.Children.Add(_name.Element);
        content.Children.Add(DialogFields.Group([_contents]));

        content.Children.Add(new TextBlock
        {
            Text = "The document name is the page's title, which a browser shows on its tab "
                + "and in a bookmark. The contents list goes after the document's title, "
                + "before its first section, and links to each heading.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7,
        });

        return content;
    }
}
