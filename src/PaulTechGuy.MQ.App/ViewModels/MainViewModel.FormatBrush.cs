// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// The format painter's button on the format bar, called the brush here (docs/TextColor-Plan.md,
/// 8.3): the format painter for the mouse. A click copies the colors at the caret and arms the brush for one paint; a double-click
/// keeps it armed until Escape. While armed, letting the mouse go over the source pane's text
/// paints there, through Paste Format, so the brush can do nothing the keys cannot.
///
/// The state is held here and shown by the page. Anything that moves the user away from the
/// text they were painting puts the brush down: a tab or view switch, a read-only tab, a new copy,
/// or Escape, which is the page's to see and report. A click on the button does too.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Whether the brush is armed, which its button's checked state shows.</summary>
    [ObservableProperty]
    public partial bool IsFormatBrushArmed { get; set; }

    /// <summary>Armed by a double-click: it stays armed after a paint, until put down.</summary>
    private bool _formatBrushSticky;

    /// <summary>
    /// The brush button. <c>once</c> is a click: it puts an armed brush down, or copies the colors
    /// at the caret and arms it for one paint. <c>sticky</c> is a double-click. Windows reports it
    /// on the second press and sends no second click, so it finds the brush armed by the first
    /// click and keeps it armed to stay, copying again on the way.
    ///
    /// A copy that finds no colors leaves the brush down, with the reason on the status line. The
    /// button's checked state is announced again whatever happened, because a click on a toggle
    /// flips it before the command decides.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task ToggleFormatBrushAsync(string? mode)
    {
        bool sticky = mode == "sticky";

        try
        {
            if (IsFormatBrushArmed && !sticky)
            {
                IsFormatBrushArmed = false;
                StatusText = string.Empty;

                return;
            }

            if (RefuseActiveIfReadOnly("Format painter") || !CanFormat)
            {
                return;
            }

            if (await ReadFormatAsync().ConfigureAwait(true) is not { } colors)
            {
                return;
            }

            _formatBrushSticky = sticky;
            IsFormatBrushArmed = true;
            StatusText = sticky
                ? $"Format painter: {DescribeColors(colors)}. Click or select text to paint it, as often as you like; Escape stops."
                : $"Format painter: {DescribeColors(colors)}. Click or select text to paint it.";
        }
        finally
        {
            OnPropertyChanged(nameof(IsFormatBrushArmed));
        }
    }

    /// <summary>
    /// A paint from the page: the mouse let go over the source pane's text with the brush armed.
    /// A one-time brush is put down first, so a second click arriving before the paint returns
    /// finds it down and paints nothing.
    /// </summary>
    private async Task PaintWithFormatBrushAsync()
    {
        if (!IsFormatBrushArmed)
        {
            return;
        }

        if (!_formatBrushSticky)
        {
            IsFormatBrushArmed = false;
        }

        await PasteFormatCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    partial void OnIsFormatBrushArmedChanged(bool value)
    {
        if (!value)
        {
            _formatBrushSticky = false;
        }

        if (_host is not null)
        {
            _ = TellPageAboutBrushAsync(value);
        }
    }

    private async Task TellPageAboutBrushAsync(bool armed)
    {
        try
        {
            await _host!.SetFormatBrushAsync(armed).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell the page the format brush is {State}.", armed ? "armed" : "down");
        }
    }

    partial void OnViewModeChanged(ViewMode value) => IsFormatBrushArmed = false;

    partial void OnActiveTabIsReadOnlyChanged(bool value)
    {
        if (value)
        {
            IsFormatBrushArmed = false;
        }
    }
}
