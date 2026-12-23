// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Select in Source and Go to Source, from the preview's right-click menu: the words selected in
/// the preview selected in the source, or the caret put at the block that was clicked.
///
/// Only the source pane's selection moves. The preview never changes the text, and neither does
/// anything here.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Goes to a place the preview reported, opening the source beside it if need be.</summary>
    public void SelectInSource(PreviewPlace? place)
    {
        if (place is null || IsActiveDocumentUnderReview || _workspace.Active is not { } document)
        {
            return;
        }

        Guid documentId = document.Id;

        _workspaceChain = SelectInSourceAfterAsync(_workspaceChain, documentId, place);
    }

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task SelectInSourceAfterAsync(Task previous, Guid documentId, PreviewPlace place)
    {
        await previous.ConfigureAwait(true);

        if (_host is null || _workspace.Active is not { } document || document.Id != documentId)
        {
            return;
        }

        try
        {
            string text = document.Text;
            PassageLocator.Passage found = PassageLocator.Find(text, SpotOf(place.First), SpotOf(place.Last));

            (int line, int column) = PositionOf(text, found.Start);
            (int endLine, int endColumn) = place.IsSelection ? PositionOf(text, found.End) : (line, column);

            // Before the selection, for the reason a Find All match gives: a pane that is not on
            // screen cannot be scrolled to a line.
            if (ViewMode == ViewMode.Preview)
            {
                await ApplyViewModeAsync(ViewMode.SideBySide, persist: true, takeFocus: false).ConfigureAwait(true);
            }

            await _host.SelectSpanAsync(documentId, line, column, endLine, endColumn).ConfigureAwait(true);

            // Said every time: the bar keeps its last message, and one about an earlier selection
            // would read as being about this one.
            StatusText = !place.IsSelection ? $"Went to line {line + 1} in the source"
                : found.Exact ? "Selected in the source"
                : "Could not match the exact words, so the whole block is selected";

            // The closing menu hands the keyboard back to where it was, so it is asked for again.
            SetActivePane(EditorPane.Source);
            RestoreDocumentFocusAfterChrome();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go from the preview to the source.");
        }
    }

    private static PassageLocator.Spot SpotOf(PreviewSpot spot) =>
        new(spot.Line, spot.NextLine, spot.Cell, spot.IsCode, spot.Before, spot.Quote, spot.After);

    /// <summary>An offset as the zero-based line and column the shell takes.</summary>
    private static (int Line, int Column) PositionOf(string text, int offset)
    {
        ReadOnlySpan<char> before = text.AsSpan(0, offset);

        return (before.Count('\n'), offset - (before.LastIndexOf('\n') + 1));
    }
}
