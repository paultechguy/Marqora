// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Editing;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Convert to Table and Insert > Table from CSV File: delimited text made into a pipe table,
/// through a dialog that shows the table before anything is written.
///
/// Both write, so both gray on a read-only document (<see cref="CanFormat"/>). Convert reads the
/// lines before the dialog and the document again after it, as Renumber List does: the edit lands
/// where the lines now are, and is refused only when they themselves changed.
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// The options the dialog opens on for <paramref name="text"/>: the separator it was found to
    /// use when that is sure, otherwise the one used last, and whether it was found.
    /// </summary>
    private (ConvertToTableOptions Start, TableSeparator? Detected) ConvertStart(string text, char? hint)
    {
        ConvertToTableOptions last = _settings.Current.LastConvertToTable;
        DelimitedDetection found = DelimitedText.Detect(text, hint);

        // A .csv file or a csv fence names comma, but a spreadsheet set to a decimal comma saves
        // its "CSV" with semicolons. Detection decides between the two.
        char? best = hint == ',' && DelimitedText.Detect(text).Best == ';' ? ';' : found.Best;

        if (best is not { } separator || !(found.Confident || hint is not null))
        {
            return (last, null);
        }

        TableSeparator named = ConvertToTableOptions.SeparatorFor(separator);
        ConvertToTableOptions start = last with
        {
            Separator = named,
            OtherSeparator = named == TableSeparator.Other ? separator.ToString() : last.OtherSeparator,
        };

        return (start, named);
    }

    private void RememberConvertOptions(ConvertToTableOptions options)
    {
        if (options != _settings.Current.LastConvertToTable)
        {
            _settings.Update(s => s with { LastConvertToTable = options });
        }
    }

    /// <summary>
    /// Format &gt; Convert to Table: the selection's lines, the block at the caret, or the inside of a
    /// csv, tsv or psv fence, as a table.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task ConvertToTableAsync()
    {
        if (RefuseActiveIfReadOnly("Convert to Table") || _host is null || !CanFormat || _editInFlight)
        {
            return;
        }

        _editInFlight = true;

        try
        {
            if (await _host.GetEditContextAsync(EditContextScope.Document).ConfigureAwait(true) is not { } context)
            {
                return;
            }

            TableSource source = _editor.FindTableSource(context);

            if (source.Refusal is { } refusal)
            {
                StatusText = refusal;
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            (ConvertToTableOptions start, TableSeparator? detected) = ConvertStart(source.Text, source.Hint);

            if (await _formatDialogs.RequestConvertToTableAsync(source.Text, start, detected, source.Notes, "Convert to Table", "Convert")
                    .ConfigureAwait(true) is not { } options)
            {
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            RememberConvertOptions(options);

            // Read again: the lines are found where they now are, and the edit is checked against
            // this version rather than the one before the dialog.
            if (await _host.GetEditContextAsync(EditContextScope.Document).ConfigureAwait(true) is not { } fresh
                || fresh.DocumentId != context.DocumentId)
            {
                StatusText = "Convert to Table did nothing: a different tab is now in front";

                return;
            }

            EditResult result = _editor.ConvertToTable(fresh, source, options);

            if (result.Refusal is { } refused)
            {
                StatusText = refused;
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            if (!await _host.ApplyEditsAsync(result, fresh.DocumentId, fresh.Version).ConfigureAwait(true))
            {
                StatusText = "Convert to Table did nothing: the document changed while it was working";

                return;
            }

            TableConversion table = TableFromDelimited.Build(source.Text, options);

            StatusText = $"Converted to a table: {TableFromDelimited.RowsText(table.Rows)}, "
                + (table.Columns == 1 ? "1 column" : $"{table.Columns} columns")
                + ". Ctrl+Z undoes it";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Convert to Table failed.");
        }
        finally
        {
            _editInFlight = false;
        }
    }

    /// <summary>
    /// Whether the source pane's right-click offers Convert to Table at <paramref name="line"/>
    /// (zero-based): never in a table; always with a selection; otherwise only when the block
    /// there splits on something with confidence, so the item does not ride along on every
    /// paragraph of prose.
    /// </summary>
    public bool OffersConvertToTable(int line, bool hasSelection)
    {
        if (!HasDocument || _workspace.Active is not { Text: { } text } || TableAt(line))
        {
            return false;
        }

        if (hasSelection)
        {
            return true;
        }

        string[] lines = CaretSourceLines(text);

        if (line < 0 || line >= lines.Length)
        {
            return false;
        }

        var at = new TextPosition(line, 0);
        TableSource source = _editor.FindTableSource(new EditContext(lines, 0, new TextRange(at, at)));

        return source.Refusal is null
            && DelimitedText.Detect(source.Text, source.Hint) is { Best: not null, Confident: true };
    }

    /// <summary>
    /// Insert &gt; Table from CSV File: a delimited text file, through the same dialog, as a table at
    /// the caret. The file is checked and decoded before the dialog opens, so a workbook or a
    /// binary file is turned away rather than shown as a table of noise.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task InsertTableFromFileAsync()
    {
        if (RefuseActiveIfReadOnly("Table from CSV File") || _host is null || _workspace.Active is not { Id: var documentId })
        {
            return;
        }

        if (await _fileDialogs.PickImportFileAsync("Table from CSV File", "Delimited text", DelimitedFile.Extensions)
                .ConfigureAwait(true) is not { } path)
        {
            await _host.FocusEditorAsync().ConfigureAwait(true);

            return;
        }

        DelimitedFileText read;

        try
        {
            long size = new FileInfo(path).Length;

            if (size > DelimitedFile.MaxBytes)
            {
                StatusText = $"{Path.GetFileName(path)} is too large for a markdown table ({size / (1024 * 1024)} MB)";

                return;
            }

            byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);

            read = await Task.Run(() => DelimitedFile.Decode(bytes)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read {Path}.", path);
            StatusText = $"Could not read {Path.GetFileName(path)}: {ex.Message}";

            return;
        }

        if (read.Text is not { } text)
        {
            StatusText = read.Refusal ?? "That file could not be read";

            return;
        }

        (ConvertToTableOptions start, TableSeparator? detected) =
            await Task.Run(() => ConvertStart(text, DelimitedFile.HintFor(path))).ConfigureAwait(true);

        await InsertConvertedAsync(text, start, detected, read.Note is { } note ? [note] : [], "Table from CSV File", "Insert", documentId)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Shows the dialog for text that is not yet in the document - a file, or the clipboard - and
    /// puts the table in at the caret.
    /// </summary>
    private async Task InsertConvertedAsync(
        string text,
        ConvertToTableOptions start,
        TableSeparator? detected,
        IReadOnlyList<string> notes,
        string title,
        string verb,
        Guid documentId)
    {
        if (_host is null)
        {
            return;
        }

        if (await _formatDialogs.RequestConvertToTableAsync(text, start, detected, notes, title, verb).ConfigureAwait(true) is not { } options)
        {
            await _host.FocusEditorAsync().ConfigureAwait(true);

            return;
        }

        RememberConvertOptions(options);

        TableConversion table = await Task.Run(() => TableFromDelimited.Build(text, options)).ConfigureAwait(true);

        if (table.IsEmpty || table.Rows > TableFromDelimited.MaxRows)
        {
            StatusText = table.IsEmpty
                ? "Nothing to make a table from"
                : $"Too large for a markdown table: {TableFromDelimited.RowsText(table.Rows)}";

            return;
        }

        if (_workspace.Active?.Id != documentId)
        {
            StatusText = $"{title} did nothing: a different tab is now in front";

            return;
        }

        await _host.InsertTextAsync(SurroundedByBlankLines(string.Join("\n", table.Lines)), documentId).ConfigureAwait(true);

        StatusText = $"Inserted a table: {TableFromDelimited.RowsText(table.Rows)}. Ctrl+Z undoes it";
    }
}
