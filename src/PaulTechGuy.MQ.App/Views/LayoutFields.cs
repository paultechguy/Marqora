// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The three <see cref="ExportLayout"/> boxes, as both export dialogs and Print show them, and
/// the Document name box the cover and the header carry.
///
/// One class rather than three checkboxes written into each dialog, because the record is
/// shared and the labels, order and defaults must be too: a box called "Title page" in one
/// dialog and "Cover page" in the other would read as two settings when it is one. The name
/// box is here for the same reason - one rule (<see cref="DocumentTitle"/>), one message, in
/// all three dialogs.
/// </summary>
internal sealed class LayoutFields
{
    private readonly CheckBox _headerAndFooter;
    private readonly CheckBox _tableOfContents;
    private readonly CheckBox _coverPage;
    private readonly TextBox _name;
    private readonly TextBlock _nameError;

    /// <param name="suggestedTitle">
    /// What the name box starts with: the front matter's title, or the file name without its
    /// extension. Not remembered from the last export - a name typed for one document has no
    /// business turning up on the next.
    /// </param>
    public LayoutFields(ExportLayout current, string suggestedTitle)
    {
        ArgumentNullException.ThrowIfNull(current);

        _headerAndFooter = new CheckBox { Content = "Header and page numbers", IsChecked = current.IncludeHeaderAndFooter };
        _tableOfContents = new CheckBox { Content = "Table of contents", IsChecked = current.IncludeTableOfContents };
        _coverPage = new CheckBox { Content = "Title page", IsChecked = current.IncludeCoverPage };

        _name = new TextBox
        {
            Text = suggestedTitle ?? string.Empty,
            PlaceholderText = "The name on the title page and header",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // Styled as Print's page-range error is: the inherited foreground reads in both themes,
        // and the sentence with the disabled button carries the warning.
        _nameError = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.9,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        StackPanel nameField = DialogFields.Labeled("Document name", _name);

        nameField.Children.Add(_nameError);
        NameField = nameField;

        _name.TextChanged += (_, _) => Check();

        Check();
    }

    /// <summary>
    /// Raised when the name goes from usable to not, or back. The dialog answers by enabling or
    /// graying its primary button: an export cannot start with a name it would have to refuse.
    /// </summary>
    public event EventHandler? ValidityChanged;

    /// <summary>The boxes, in the order a dialog shows them.</summary>
    public IEnumerable<CheckBox> Boxes => [_headerAndFooter, _tableOfContents, _coverPage];

    /// <summary>The name box with its caption and error line, for the dialog to place.</summary>
    public FrameworkElement NameField { get; }

    /// <summary>True when the name box holds a name <see cref="DocumentTitle"/> accepts.</summary>
    public bool IsValid { get; private set; }

    /// <summary>The name as it will be used, trimmed. Only meaningful when <see cref="IsValid"/>.</summary>
    public string ChosenTitle => DocumentTitle.Clean(_name.Text);

    /// <summary>What the boxes say now.</summary>
    public ExportLayout Layout => new()
    {
        IncludeHeaderAndFooter = _headerAndFooter.IsChecked ?? true,
        IncludeTableOfContents = _tableOfContents.IsChecked ?? false,
        IncludeCoverPage = _coverPage.IsChecked ?? false,
    };

    private void Check()
    {
        string? problem = DocumentTitle.Problem(_name.Text);

        _nameError.Text = problem ?? string.Empty;
        _nameError.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        bool valid = problem is null;

        if (valid != IsValid)
        {
            IsValid = valid;
            ValidityChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
