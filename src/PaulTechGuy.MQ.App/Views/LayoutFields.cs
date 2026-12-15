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
/// box comes with them, from <see cref="DocumentNameField"/>, which Export to HTML shares.
/// </summary>
internal sealed class LayoutFields
{
    private readonly CheckBox _headerAndFooter;
    private readonly CheckBox _tableOfContents;
    private readonly CheckBox _coverPage;
    private readonly DocumentNameField _name;

    /// <param name="suggestedTitle">What the name box starts with; see <see cref="DocumentNameField"/>.</param>
    public LayoutFields(ExportLayout current, string suggestedTitle)
    {
        ArgumentNullException.ThrowIfNull(current);

        _headerAndFooter = new CheckBox { Content = "Header and page numbers", IsChecked = current.IncludeHeaderAndFooter };
        _tableOfContents = new CheckBox { Content = "Table of contents", IsChecked = current.IncludeTableOfContents };
        _coverPage = new CheckBox { Content = "Title page", IsChecked = current.IncludeCoverPage };

        _name = new DocumentNameField(suggestedTitle, "The name on the title page and header");
        _name.ValidityChanged += (_, _) => ValidityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raised when the name goes from usable to not, or back. The dialog answers by enabling or
    /// graying its primary button: an export cannot start with a name it would have to refuse.
    /// </summary>
    public event EventHandler? ValidityChanged;

    /// <summary>The boxes, in the order a dialog shows them.</summary>
    public IEnumerable<CheckBox> Boxes => [_headerAndFooter, _tableOfContents, _coverPage];

    /// <summary>The name box with its caption and error line, for the dialog to place.</summary>
    public FrameworkElement NameField => _name.Element;

    /// <summary>True when the name box holds a name <see cref="DocumentTitle"/> accepts.</summary>
    public bool IsValid => _name.IsValid;

    /// <summary>The name as it will be used, trimmed. Only meaningful when <see cref="IsValid"/>.</summary>
    public string ChosenTitle => _name.ChosenTitle;

    /// <summary>What the boxes say now.</summary>
    public ExportLayout Layout => new()
    {
        IncludeHeaderAndFooter = _headerAndFooter.IsChecked ?? true,
        IncludeTableOfContents = _tableOfContents.IsChecked ?? false,
        IncludeCoverPage = _coverPage.IsChecked ?? false,
    };
}
