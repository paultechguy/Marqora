// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The Document name box, with its caption and the line that says what is wrong with a name -
/// in Export to Word, Export to PDF, Print and Export to HTML.
///
/// One class so the four cannot drift: one rule (<see cref="DocumentTitle"/>), one message,
/// one way of graying the dialog's button. It lived inside <see cref="LayoutFields"/> while only
/// the paper exports had it; Export to HTML has the name and none of the paper boxes.
/// </summary>
internal sealed class DocumentNameField
{
    private readonly TextBox _name;
    private readonly TextBlock _error;

    /// <param name="suggestedTitle">
    /// What the box starts with: the front matter's title, or the file name without its
    /// extension. Not remembered from the last export - a name typed for one document has no
    /// business turning up on the next.
    /// </param>
    /// <param name="placeholder">What the empty box says the name is for, which differs by export.</param>
    public DocumentNameField(string suggestedTitle, string placeholder)
    {
        _name = new TextBox
        {
            Text = suggestedTitle ?? string.Empty,
            PlaceholderText = placeholder,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // Styled as Print's page-range error is: the inherited foreground reads in both themes,
        // and the sentence with the disabled button carries the warning.
        _error = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.9,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        StackPanel field = DialogFields.Labeled("Document name", _name);

        field.Children.Add(_error);
        Element = field;

        _name.TextChanged += (_, _) => Check();

        Check();
    }

    /// <summary>
    /// Raised when the name goes from usable to not, or back. The dialog answers by enabling or
    /// graying its primary button: an export cannot start with a name it would have to refuse.
    /// </summary>
    public event EventHandler? ValidityChanged;

    /// <summary>The box with its caption and error line, for the dialog to place.</summary>
    public FrameworkElement Element { get; }

    /// <summary>True when the box holds a name <see cref="DocumentTitle"/> accepts.</summary>
    public bool IsValid { get; private set; }

    /// <summary>The name as it will be used, trimmed. Only meaningful when <see cref="IsValid"/>.</summary>
    public string ChosenTitle => DocumentTitle.Clean(_name.Text);

    private void Check()
    {
        string? problem = DocumentTitle.Problem(_name.Text);

        _error.Text = problem ?? string.Empty;
        _error.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        bool valid = problem is null;

        if (valid != IsValid)
        {
            IsValid = valid;
            ValidityChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
