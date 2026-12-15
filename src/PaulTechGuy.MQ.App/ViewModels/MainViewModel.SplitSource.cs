// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Rendering;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Split source: the source pane shown twice, one half above the other, and Go to Reference,
/// which goes to what the caret is on - in place in one pane, and in the other half when split
/// unless Preferences says otherwise.
///
/// The shell owns the split - which tab is split, where the bar is, which half is active - and
/// the host learns only what its chrome needs: the check mark on View > Split Source, whether the
/// item can be lit, and which half the status bar's line and column are from. The halves are not
/// panes to the host: <see cref="EditorPane"/> stays Source or Preview.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Whether the document in front has its source split. The menu item's check mark.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleSourceSplit))]
    public partial bool IsSourceSplit { get; set; }

    /// <summary>
    /// "Top" or "Bottom" while the source is split, for the status bar beside the line and column:
    /// the two halves usually have their carets on different lines. Empty otherwise.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceHalf))]
    public partial string SourceHalfLabel { get; set; } = string.Empty;

    public bool HasSourceHalf => SourceHalfLabel.Length > 0;

    /// <summary>Whether the source pane is tall enough for two halves; the shell measures it.</summary>
    private bool _sourceCanSplit = true;

    /// <summary>
    /// View > Split Source is lit with a document in Source or Split view and room for two halves.
    /// Not gated on read-only: splitting is reading.
    /// </summary>
    public bool CanToggleSourceSplit => HasContent && !IsPreviewView && (IsSourceSplit || _sourceCanSplit);

    /// <summary>Go to Reference reads the source, so it needs one on screen. Reading: lit on a read-only document.</summary>
    public bool CanGoToReference => HasContent && !IsPreviewView;

    private void AttachSourceSplitHost(IPreviewHost host)
    {
        host.SourceSplitChanged += OnSourceSplitChanged;
        host.ReferenceLookupRequested += OnReferenceLookupRequested;
    }

    private void OnSourceSplitChanged(object? sender, SourceSplitChangedEventArgs e) => _ui.Post(() =>
    {
        if (_workspace.Active?.Id != e.DocumentId)
        {
            return;
        }

        _sourceCanSplit = e.CanSplit;
        IsSourceSplit = e.IsOpen;

        if (!e.IsOpen)
        {
            SourceHalfLabel = string.Empty;
        }

        OnPropertyChanged(nameof(CanToggleSourceSplit));
    });

    /// <summary>Applied from the shell's caret reports, with the line and column.</summary>
    private void UpdateSourceHalf(string? half) =>
        SourceHalfLabel = half switch
        {
            "top" => "Top",
            "bottom" => "Bottom",
            _ => string.Empty,
        };

    /// <summary>View > Split Source and Ctrl+\ from the chrome: opens or closes the split.</summary>
    [RelayCommand]
    private async Task ToggleSourceSplitAsync()
    {
        if (!SourceSplitCanAnswer())
        {
            return;
        }

        await _host!.SetSourceSplitAsync(even: false).ConfigureAwait(true);
    }

    /// <summary>Ctrl+Shift+\ from the chrome: two equal halves, opening the split if it is closed.</summary>
    [RelayCommand]
    private async Task EvenSourceSplitAsync()
    {
        if (!SourceSplitCanAnswer())
        {
            return;
        }

        await _host!.SetSourceSplitAsync(even: true).ConfigureAwait(true);
    }

    /// <summary>
    /// F6 and Shift+F6 from the chrome: the keyboard to the next pane on screen, or the previous.
    /// The page decides which panes those are; this only gives it the keyboard to move.
    /// </summary>
    [RelayCommand]
    private async Task CyclePanesAsync(string? direction)
    {
        if (_host is null || !HasContent)
        {
            StatusText = "Nothing else to move to";
            return;
        }

        await _host.CyclePanesAsync(forward: direction != "previous").ConfigureAwait(true);
    }

    /// <summary>F12, Edit > Go to Reference and the source pane's right-click item.</summary>
    [RelayCommand]
    private async Task GoToReferenceAsync()
    {
        if (!SourceSplitCanAnswer())
        {
            return;
        }

        await _host!.GoToReferenceAsync().ConfigureAwait(true);
    }

    /// <summary>Shift+F12, Edit > Go to Next Use and the source pane's right-click item.</summary>
    [RelayCommand]
    private async Task GoToNextUseAsync()
    {
        if (!SourceSplitCanAnswer())
        {
            return;
        }

        await _host!.GoToNextUseAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Whether a split command can go to the page, saying why not when it cannot. In Preview view
    /// the items are grayed, but a key still arrives, and a key that does nothing at all reads as
    /// broken.
    /// </summary>
    private bool SourceSplitCanAnswer()
    {
        if (_host is null || !HasContent)
        {
            return false;
        }

        if (IsPreviewView)
        {
            StatusText = SourceSplitNeedsSourceMessage;
            return false;
        }

        return true;
    }

    private const string SourceSplitNeedsSourceMessage = "Split Source works in Source and Split views";

    /// <summary>
    /// The page's answers that are only words: <c>sourceSplitNeedsSource</c>, <c>sourceSplitNoRoom</c>
    /// and <c>nothingToMoveTo</c>, sent as commands. True when the command was one of them.
    /// </summary>
    private bool TryShowSourceSplitStatus(string command)
    {
        string? message = command switch
        {
            "sourceSplitNeedsSource" => SourceSplitNeedsSourceMessage,
            "sourceSplitNoRoom" => "The window is too short to split the source",
            "nothingToMoveTo" => "Nothing else to move to",
            _ => null,
        };

        if (message is null)
        {
            return false;
        }

        StatusText = message;
        return true;
    }

    /*
      Go to Reference, the host's half. The page sent the live text with the question, so the
      answer is about what is on screen; resolving is a parse of the whole document, so it runs off
      the UI thread. The answer carries the text's version back, and the page drops it if the text
      has moved on since.
    */
    private async void OnReferenceLookupRequested(object? sender, ReferenceLookupEventArgs e)
    {
        try
        {
            string? path = _workspace.Find(e.DocumentId)?.Path;

            ReferenceAnswer answer = await Task.Run(() => e.NextUse
                ? ReferenceResolver.NextUse(e.Text, e.Line, e.Column, path, e.AfterLine, e.AfterColumn)
                : ReferenceResolver.Resolve(e.Text, e.Line, e.Column, path)).ConfigureAwait(false);

            _ui.Post(() => ShowReferenceAnswer(e, answer));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Go to Reference could not read the document.");
        }
    }

    private void ShowReferenceAnswer(ReferenceLookupEventArgs e, ReferenceAnswer answer)
    {
        if (_workspace.Active?.Id != e.DocumentId || _host is null)
        {
            return;
        }

        if (answer.Target is not { } target)
        {
            StatusText = answer.Message;
            return;
        }

        // Several uses: say which one this is. F12 lands on the first; say how to reach the rest.
        if (answer.Count > 1)
        {
            StatusText = e.NextUse
                ? $"Use {answer.Index + 1} of {answer.Count}"
                : $"Use {answer.Index + 1} of {answer.Count}. Shift+F12 goes to the next";
        }

        _ = _host.RevealReferenceAsync(
            e.DocumentId, e.Version, target.Line, target.Column, target.Length, answer.Index, answer.Count,
            _settings.Current.GoToReferenceInOtherHalf);
    }
}
