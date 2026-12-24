// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Themes;
using PaulTechGuy.MQ.Ui;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>The manager's questions.</summary>
internal static class ManagerDialogs
{
    private const double TextWidth = 420;

    /// <param name="problems">What was wrong, a line each.</param>
    public static Task TellAsync(FrameworkElement anchor, string title, string text, IEnumerable<string>? problems = null) =>
        new ContentDialog
        {
            Title = title,
            Content = Body(text, problems, MqStyles.ErrorText),
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        }.AnchorTo(anchor).ShowAsync().AsTask();

    /// <summary>A question whose answer loses something: Enter lands on the safe one.</summary>
    public static async Task<bool> ConfirmLossAsync(FrameworkElement anchor, string title, string text, string verb) =>
        await new ContentDialog
        {
            Title = title,
            Content = Body(text, null),
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        }.AnchorTo(anchor).ShowAsync() == ContentDialogResult.Primary;

    public static async Task<bool> ConfirmAsync(FrameworkElement anchor, string title, string text, IEnumerable<string> lines, string verb) =>
        await new ContentDialog
        {
            Title = title,
            Content = Body(text, lines),
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }.AnchorTo(anchor).ShowAsync() == ContentDialogResult.Primary;

    /// <summary>Whether an imported file updates the installed theme it matches (true), becomes a new one (false), or neither.</summary>
    /// <param name="hasDraft">The installed theme is already being edited, so there is nothing to put an update in.</param>
    public static async Task<bool?> AskImportAsync(FrameworkElement anchor, string installed, bool hasDraft)
    {
        ContentDialogResult answer = await new ContentDialog
        {
            Title = "You already have this theme",
            Content = Body(
                hasDraft
                    ? $"\"{installed}\" is installed and has a draft open. To update it from this file, install or delete that draft first. Or save the file as a new theme."
                    : $"\"{installed}\" is installed. Update it from this file, or save the file as a new theme? Either way it opens as a draft, and nothing changes until you install it.",
                null),
            PrimaryButtonText = $"Update \"{installed}\"",
            IsPrimaryButtonEnabled = !hasDraft,
            SecondaryButtonText = "Save as New",
            CloseButtonText = "Cancel",
            DefaultButton = hasDraft ? ContentDialogButton.Secondary : ContentDialogButton.Primary,
        }.AnchorTo(anchor).ShowAsync();

        return answer switch
        {
            ContentDialogResult.Primary => true,
            ContentDialogResult.Secondary => false,
            _ => null,
        };
    }

    /// <summary>
    /// Asks for a name and a description. The dialog stays up, saying why, until both can be used.
    /// </summary>
    public static async Task<(string Name, string Description)?> AskNameAsync(
        FrameworkElement anchor,
        string title,
        string verb,
        string name,
        string description,
        Func<string, string, IReadOnlyList<ThemeFinding>> check)
    {
        var nameBox = new TextBox { Header = "Name", Text = name, MaxLength = ThemeNames.MaxName };
        var descriptionBox = new TextBox
        {
            Header = "Description",
            Text = description,
            MaxLength = ThemeNames.MaxDescription,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "A few words about its colors",
        };
        var problem = new TextBlock { Style = MqStyles.ErrorText, TextWrapping = TextWrapping.Wrap };

        // The error is read out as it appears.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);

        var fields = new StackPanel { Spacing = 12, Width = TextWidth };
        fields.Children.Add(nameBox);
        fields.Children.Add(descriptionBox);
        fields.Children.Add(problem);

        ContentDialog dialog = new ContentDialog
        {
            Title = title,
            Content = fields,
            PrimaryButtonText = verb,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }.AnchorTo(anchor);

        dialog.PrimaryButtonClick += (_, e) =>
        {
            IReadOnlyList<ThemeFinding> findings = check(nameBox.Text, descriptionBox.Text);

            problem.Text = string.Join("\n", findings.Select(finding => finding.Message));
            e.Cancel = findings.Count > 0;
        };

        nameBox.Loaded += (_, _) => nameBox.SelectAll();

        return await dialog.ShowAsync() == ContentDialogResult.Primary ? (nameBox.Text, descriptionBox.Text) : null;
    }

    private static StackPanel Body(string text, IEnumerable<string>? lines, Style? lineStyle = null)
    {
        var body = new StackPanel { Spacing = 12, Width = TextWidth };
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });

        if (lines is not null)
        {
            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 300,
                Content = new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Style = lineStyle },
            });
        }

        return body;
    }
}
