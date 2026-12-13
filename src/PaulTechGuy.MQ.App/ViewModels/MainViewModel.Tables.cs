// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Editing;
using PaulTechGuy.MQ.Markdown;
using Windows.ApplicationModel.DataTransfer;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// The table commands: Format > Table, the source pane's Table submenu, and the requests the
/// shell sends while someone works in a table.
///
/// Every edit is computed by the editor from the document the shell hands over at that moment,
/// never from the view model's own copy, which lags by a debounce. That copy is only read to
/// decide whether the caret is in a table, which is a question about graying menu items: an
/// answer one keystroke stale grays an item a beat late, and the command itself still asks
/// the editor, which refuses with a reason when the caret is not in a table after all.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Whether the caret is in a pipe table, as of the last caret report.</summary>
    public bool CaretInTable { get; private set; }

    /// <summary>What grays Format > Table: a table at the caret, and a document the menu may write to.</summary>
    public bool CanEditTable => CaretInTable && CanFormat;

    /// <summary>Whether line <paramref name="line"/>, counted from zero, is part of a table; for the right-click menu.</summary>
    public bool TableAt(int line) => TableAtLine(line) is not null;

    /// <summary>The table holding line <paramref name="line"/>, counted from zero, in the app's copy of the document.</summary>
    private MarkdownTable? TableAtLine(int line) =>
        _workspace.Active is { Text: { } text }
        && CaretSourceLines(text) is { } lines
        && line >= 0 && line < lines.Length
        && lines[line].Contains('|', StringComparison.Ordinal)
            ? MarkdownTable.At(lines, line)
            : null;

    /// <summary>
    /// Reads whether the caret is in a table again. A line without a pipe cannot be a table row,
    /// so most caret reports end there without reading the document.
    /// </summary>
    private void RefreshCaretTable()
    {
        MarkdownTable? table = TableAtLine(CursorLine - 1);

        CaretInTable = table is not null;

        OnPropertyChanged(nameof(CaretInTable));
        OnPropertyChanged(nameof(CanEditTable));
        OnPropertyChanged(nameof(CanCopyTableAtCaret));
        ApplyTableCommand.NotifyCanExecuteChanged();
        CopyTableCommand.NotifyCanExecuteChanged();
        SaveTableAsCsvCommand.NotifyCanExecuteChanged();

        RefreshSelectedTableRows(table);
    }

    /// <summary>
    /// Runs one table command. The parameter is the command's name, and the shell's Align adds
    /// the line of the table it means after an at sign, because by the time it asks the caret
    /// has left the cell and may have left the table: <c>Align@12</c>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEditTable))]
    private async Task ApplyTableAsync(string? parameter)
    {
        if (!TryParseTableCommand(parameter, out TableCommand command, out int? line))
        {
            _logger.LogDebug("Ignoring unknown table command {Command}.", parameter);

            return;
        }

        await RunEditAsync(
            context =>
            {
                EditResult result = _editor.ApplyTable(command, context, line);

                // Align is asked for by the shell as the caret leaves a cell, not by a person.
                // If the table stopped being one in the meantime there is nothing to say about it.
                return command == TableCommand.Align && result.Refusal is not null ? EditResult.None : result;
            },
            TableCommandTitle(command),
            EditContextScope.Document).ConfigureAwait(true);
    }

    private static bool TryParseTableCommand(string? parameter, out TableCommand command, out int? line)
    {
        command = default;
        line = null;

        if (string.IsNullOrWhiteSpace(parameter))
        {
            return false;
        }

        string name = parameter.Trim();
        int at = name.IndexOf('@', StringComparison.Ordinal);

        if (at >= 0)
        {
            if (!int.TryParse(name[(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
            {
                return false;
            }

            line = parsed;
            name = name[..at];
        }

        // Enum.TryParse would take "3" and hand back whatever is third.
        return name.Length > 0
            && !char.IsDigit(name[0])
            && Enum.TryParse(name, ignoreCase: true, out command)
            && Enum.IsDefined(command);
    }

    /// <summary>
    /// Edit &gt; Paste as Table: the cells on the clipboard as a lined-up pipe table, whatever the
    /// preference for Ctrl+V says. Takes any text with a row in it, a single column included,
    /// because someone asked for a table.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task PasteAsTableAsync()
    {
        if (RefuseActiveIfReadOnly("Paste as Table") || _workspace.Active is not { Id: var documentId })
        {
            return;
        }

        try
        {
            DataPackageView view = Clipboard.GetContent();

            // Text that is not tab-separated cells, from somewhere other than a spreadsheet, and
            // that splits on something else with confidence: CSV copied from a text file or a web
            // page. That goes through the dialog, so the separator can be checked first.
            if (await DelimitedOnClipboardAsync(view).ConfigureAwait(true) is { } delimited)
            {
                (ConvertToTableOptions start, TableSeparator? detected) = ConvertStart(delimited, null);

                await InsertConvertedAsync(delimited, start, detected, [], "Paste as Table", "Paste", documentId).ConfigureAwait(true);

                return;
            }

            if (!await TryPasteTableAsync(view, requireGrid: false, documentId).ConfigureAwait(true))
            {
                StatusText = "The clipboard holds no cells to make a table from";
            }
        }
        catch (Exception ex)
        {
            // The clipboard is shared and can be held open by another process.
            _logger.LogWarning(ex, "Could not read the clipboard.");
        }
    }

    /// <summary>
    /// The clipboard's text when Paste as Table should ask how to split it; null when it should
    /// paste straight away, as it always has:
    ///
    /// - any row with a tab between cells is a spreadsheet's copy, and pastes as one;
    /// - a copy from Excel carries its own formats beside the text, and its text is tab-separated
    ///   even when there is only one column - "Smith, John" in a single cell must not open a
    ///   dialog about commas;
    /// - text that splits on no other separator with confidence is one column, pasted as one.
    ///
    /// What is left is delimited text that is not a spreadsheet's: that is the dialog's.
    /// </summary>
    private static async Task<string?> DelimitedOnClipboardAsync(DataPackageView view)
    {
        if (!view.Contains(StandardDataFormats.Text) || view.Contains("XML Spreadsheet") || view.Contains("Csv"))
        {
            return null;
        }

        string text = await view.GetTextAsync();

        if (TabularPaste.Read(text, requireGrid: false) is { } rows && rows.Any(r => r.Count >= 2))
        {
            return null;
        }

        return DelimitedText.Detect(text) is { Best: not null and not '\t', Confident: true } ? text : null;
    }

    /// <summary>
    /// Puts the clipboard's text in as a table when it is cells. False, with nothing written, when
    /// it is not, so an ordinary paste can carry on.
    ///
    /// The text goes in through the editor's own paste, at the selection as it is when it lands,
    /// so a key pressed meanwhile cannot drop it. The blank lines around it are decided from the
    /// app's copy of the document, which may be a keystroke behind; the cost of a wrong guess is a
    /// blank line too many or too few, never a broken table.
    /// </summary>
    private async Task<bool> TryPasteTableAsync(DataPackageView view, bool requireGrid, Guid documentId)
    {
        if (_host is null || !view.Contains(StandardDataFormats.Text))
        {
            return false;
        }

        string text = await view.GetTextAsync();

        if (TabularPaste.ToMarkdown(text, requireGrid) is not { } table)
        {
            return false;
        }

        if (_workspace.Active?.Id != documentId)
        {
            StatusText = "Nothing pasted: a different tab is now in front";

            return true;
        }

        await _host.InsertTextAsync(SurroundedByBlankLines(table), documentId).ConfigureAwait(true);

        return true;
    }

    /// <summary>
    /// A table needs a line of its own and, after it, a blank line or the start of another block:
    /// a line of text straight after the last row turns the whole table into a paragraph.
    /// </summary>
    private string SurroundedByBlankLines(string table)
    {
        string[] lines = _workspace.Active is { Text: { } text } ? CaretSourceLines(text) : [];
        int line = CursorLine - 1;
        string current = line >= 0 && line < lines.Length ? lines[line] : string.Empty;
        int column = Math.Clamp(CursorColumn - 1, 0, current.Length);

        bool textBefore = current[..column].Trim().Length > 0;
        bool textAfter = current[column..].Trim().Length > 0;
        bool lineAbove = line > 0 && line - 1 < lines.Length && lines[line - 1].Trim().Length > 0;
        bool lineBelow = line + 1 < lines.Length && lines[line + 1].Trim().Length > 0;

        string before = textBefore ? "\n\n" : lineAbove ? "\n" : string.Empty;
        string after = textAfter ? "\n\n" : lineBelow ? "\n" : string.Empty;

        return before + table + after;
    }

    /// <summary>The size Insert Table opens on: three by two, then whatever was asked for last.</summary>
    private TableSize _lastTableSize = new(3, 2);

    /// <summary>
    /// Insert &gt; Table: asks for a size, then puts in an empty table that size, lined up, with the
    /// first heading selected. The question comes first and the editor is read after, so text
    /// typed meanwhile is not lost; nothing can be typed while the prompt is up anyway.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task InsertTableAsync()
    {
        if (RefuseActiveIfReadOnly("Insert Table"))
        {
            return;
        }

        if (await _formatDialogs.RequestTableSizeAsync(_lastTableSize).ConfigureAwait(true) is not { } size)
        {
            if (_host is not null)
            {
                await _host.FocusEditorAsync().ConfigureAwait(true);
            }

            return;
        }

        _lastTableSize = size;

        await RunEditAsync(
                context => _editor.InsertTable(context, size.Columns, size.Rows),
                "Insert Table",
                EditContextScopes.For(MarkdownEditCommand.Table))
            .ConfigureAwait(true);
    }

    /// <summary>The command's name as the menus show it, for the read-only refusal.</summary>
    private static string TableCommandTitle(TableCommand command) => command switch
    {
        TableCommand.Align => "Align Table",
        TableCommand.InsertRowAbove => "Insert Row Above",
        TableCommand.InsertRowBelow => "Insert Row Below",
        TableCommand.DeleteRow => "Delete Row",
        TableCommand.MoveRowUp => "Move Row Up",
        TableCommand.MoveRowDown => "Move Row Down",
        TableCommand.InsertColumnLeft => "Insert Column Left",
        TableCommand.InsertColumnRight => "Insert Column Right",
        TableCommand.DeleteColumn => "Delete Column",
        TableCommand.MoveColumnLeft => "Move Column Left",
        TableCommand.MoveColumnRight => "Move Column Right",
        TableCommand.AlignColumnNone => "Column Alignment",
        TableCommand.AlignColumnLeft => "Column Alignment",
        TableCommand.AlignColumnCenter => "Column Alignment",
        TableCommand.AlignColumnRight => "Column Alignment",
        TableCommand.SortAscending => "Sort Ascending",
        TableCommand.SortDescending => "Sort Descending",
        _ => "Table",
    };
}
