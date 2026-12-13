// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;
using PaulTechGuy.MQ.Rendering;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Copy Table As: the table at the caret, or the one right-clicked in the preview, onto the
/// clipboard as CSV, semicolon CSV, tab-separated text or Markdown, and Save Table as CSV File.
///
/// All of it reads and nothing writes, so it stays lit on a read-only document and during a
/// review, and none of it goes through <c>RunEditAsync</c>, which refuses both. The format is
/// chosen at each copy; the one used last is remembered so the keyboard's list starts on it.
/// </summary>
public partial class MainViewModel
{
    /// <summary>The text each document's preview was last drawn from, by reference.</summary>
    private readonly Dictionary<Guid, string> _renderedText = [];

    /// <summary>
    /// Body rows the selection covers, counted from zero, when it covers two or more of one table;
    /// null otherwise. Copy Table As then copies those rows, under the header.
    /// </summary>
    private (int First, int Last)? _selectedTableRows;

    /// <summary>Whether the caret's table can be copied: in the source pane's views, read-only included.</summary>
    public bool CanCopyTableAtCaret => HasDocument && CaretInTable && ViewMode is not ViewMode.Preview;

    /// <summary>What the Copy Table As submenus are called just now: "Copy 3 Rows As" while rows are selected.</summary>
    public string CopyTableMenuTitle => _selectedTableRows is { } rows
        ? $"Copy {rows.Last - rows.First + 1} Rows As"
        : "Copy Table As";

    /// <summary>The format Copy Table As used last.</summary>
    public TableCopyFormat LastTableCopyFormat => _settings.Current.LastTableCopyFormat;

    /// <summary>The shortcut text a Copy Table As item shows: the caret list's, beside the format it starts on.</summary>
    public static string TableCopyShortcut(string format, TableCopyFormat last) =>
        Enum.TryParse(format, out TableCopyFormat which) && which == last ? TableCopyShortcutKeys : string.Empty;

    /// <summary>The keys that open Copy Table As at the caret.</summary>
    public const string TableCopyShortcutKeys = "Ctrl+Shift+Alt+C";

    /// <summary>The menus' name for a format.</summary>
    public static string TableCopyFormatName(TableCopyFormat format) => format switch
    {
        TableCopyFormat.CsvSemicolon => "CSV (Semicolon)",
        TableCopyFormat.Tsv => "Tab-Separated",
        TableCopyFormat.Markdown => "Markdown",
        _ => "CSV (Comma)",
    };

    /// <summary>
    /// Works out, from the selection last reported, whether Copy Table As would narrow to rows.
    /// Called with the caret's table from <see cref="RefreshCaretTable"/>.
    /// </summary>
    private void RefreshSelectedTableRows(MarkdownTable? table)
    {
        (int First, int Last)? rows = null;

        if (table is not null
            && _caretSelection is { } selection
            && _workspace.Active?.Id == _caretSelectionDocument)
        {
            rows = BodyRowsCovered(table, selection);
        }

        if (rows != _selectedTableRows)
        {
            _selectedTableRows = rows;
            OnPropertyChanged(nameof(CopyTableMenuTitle));
        }
    }

    /// <summary>The body rows a selection covers, by <see cref="TableExport.BodyRowsCovered"/>.</summary>
    private static (int First, int Last)? BodyRowsCovered(MarkdownTable table, TextRange selection)
    {
        bool forward = selection.Start.Line < selection.End.Line
            || (selection.Start.Line == selection.End.Line && selection.Start.Column <= selection.End.Column);
        TextPosition first = forward ? selection.Start : selection.End;
        TextPosition last = forward ? selection.End : selection.Start;

        return TableExport.BodyRowsCovered(table, first.Line, last.Line, last.Column);
    }

    /// <summary>
    /// Copy Table As, for the table at the caret. The parameter is the format's name. Reads the
    /// document the editor holds at this moment, not the app's copy, which lags by a debounce.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyTableAtCaret))]
    private async Task CopyTableAsync(string? parameter)
    {
        if (!Enum.TryParse(parameter, ignoreCase: true, out TableCopyFormat format) || !Enum.IsDefined(format))
        {
            format = LastTableCopyFormat;
        }

        if (await CaretTableAsync().ConfigureAwait(true) is not { } found)
        {
            return;
        }

        CopyTable(found.Table, format, found.Rows);
    }

    /// <summary>Gives the editor the keyboard back, after the list at the caret closes.</summary>
    public Task FocusEditorAsync() => _host?.FocusEditorAsync() ?? Task.CompletedTask;

    /// <summary>Asks the source pane for the caret's position, which opens Copy Table As's list there.</summary>
    [RelayCommand]
    private async Task RequestTableCopyAsync()
    {
        if (_host is not null && CanCopyTableAtCaret)
        {
            await _host.RequestTableCopyAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Copy Table As from the preview's right-click: the table drawn at that source line, read from
    /// the text the preview was drawn from, so it is exactly the table that was clicked even while
    /// the source is being typed in.
    /// </summary>
    public void CopyPreviewTable(int line, TableCopyFormat format)
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        string text = _renderedText.TryGetValue(document.Id, out string? drawn) ? drawn : document.Text;

        if (TableExport.ReadAt(text, line) is not { } table)
        {
            StatusText = "There is no table there to copy";

            return;
        }

        CopyTable(table, format, rows: null);
    }

    /// <summary>The table at the caret, read from the editor's text, and the rows the selection narrows it to.</summary>
    private async Task<(TableData Table, (int First, int Last)? Rows)?> CaretTableAsync()
    {
        if (_host is null || await _host.GetEditContextAsync(EditContextScope.Document).ConfigureAwait(true) is not { } context)
        {
            return null;
        }

        string text = string.Join("\n", context.Lines);
        int line = context.Selection.End.Line - context.FirstLine;

        if (MarkdownTable.At([.. context.Lines], line) is not { } model || TableExport.ReadAt(text, model.HeaderLine) is not { } table)
        {
            StatusText = "The caret is not in a table";

            return null;
        }

        return (table, BodyRowsCovered(model, context.Selection with
        {
            Start = context.Selection.Start with { Line = context.Selection.Start.Line - context.FirstLine },
            End = context.Selection.End with { Line = context.Selection.End.Line - context.FirstLine },
        }));
    }

    private void CopyTable(TableData table, TableCopyFormat format, (int First, int Last)? rows)
    {
        AppSettings settings = _settings.Current;
        TableCopy copy = TableExport.Format(table, new TableCopyOptions(
            format,
            settings.TableCopyCellText,
            settings.TableCopyIncludesHtml,
            settings.TableCopyGuardsFormulas,
            rows?.First,
            rows?.Last));

        bool written = copy.Html is { } html
            ? ClipboardHtml.Set(html, copy.Text, _logger)
            : ClipboardText.Set(copy.Text, _logger);

        if (!written)
        {
            StatusText = "The clipboard is in use by another app; try again";

            return;
        }

        RememberTableCopyFormat(format);

        string what = rows is not null ? $"Copied {copy.Rows} rows" : "Table copied";
        string guarded = copy.Guarded switch
        {
            0 => string.Empty,
            1 => " (1 cell kept from running as a formula)",
            int n => $" ({n} cells kept from running as formulas)",
        };

        StatusText = $"{what} as {Describe(format)}{guarded}";
    }

    private static string Describe(TableCopyFormat format) => format switch
    {
        TableCopyFormat.CsvSemicolon => "semicolon CSV",
        TableCopyFormat.Tsv => "tab-separated text",
        TableCopyFormat.Markdown => "Markdown",
        _ => "CSV",
    };

    private void RememberTableCopyFormat(TableCopyFormat format)
    {
        if (format != _settings.Current.LastTableCopyFormat)
        {
            _settings.Update(s => s with { LastTableCopyFormat = format });
            OnPropertyChanged(nameof(LastTableCopyFormat));
        }
    }

    /// <summary>
    /// Save Table as CSV File: the table at the caret, written as UTF-8 with a byte order mark -
    /// which is how a spreadsheet knows to read accents - and CRLF after every row. The type is
    /// chosen in the Save dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyTableAtCaret))]
    private async Task SaveTableAsCsvAsync()
    {
        if (_workspace.Active is not { } document || await CaretTableAsync().ConfigureAwait(true) is not { } found)
        {
            return;
        }

        await SaveTableAsync(document, document.Text, found.Table, found.Rows).ConfigureAwait(true);
    }

    /// <summary>
    /// Save Table as CSV File from the preview's right-click: the table drawn at that source line,
    /// read from the text the preview was drawn from, as <see cref="CopyPreviewTable"/> reads it.
    /// </summary>
    public async Task SavePreviewTableAsync(int line)
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        string text = _renderedText.TryGetValue(document.Id, out string? drawn) ? drawn : document.Text;

        if (TableExport.ReadAt(text, line) is not { } table)
        {
            StatusText = "There is no table there to save";

            return;
        }

        await SaveTableAsync(document, text, table, rows: null).ConfigureAwait(true);
    }

    private async Task SaveTableAsync(MarkdownDocument document, string text, TableData table, (int First, int Last)? rows)
    {
        (string Label, string Extension, TableCopyFormat Format)[] types =
        [
            ("CSV, comma-separated", ".csv", TableCopyFormat.Csv),
            ("CSV, semicolon-separated", ".csv", TableCopyFormat.CsvSemicolon),
            ("Tab-separated text", ".tsv", TableCopyFormat.Tsv),
        ];

        // The command says CSV, so the dialog opens on CSV: the semicolon kind when that is what the
        // last copy used, otherwise the comma kind. Tab-separated is there to pick, never the start.
        int start = LastTableCopyFormat is TableCopyFormat.CsvSemicolon ? 1 : 0;
        int index = MarkdownTable.FindAll(text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            .ToList()
            .FindIndex(t => t.HeaderLine == table.HeaderLine);
        string stem = SuggestedExportName(document, string.Empty);
        string suggested = $"{stem}-table-{(index < 0 ? 1 : index + 1)}{types[start].Extension}";

        if (await _fileDialogs.PickExportFileOfTypeAsync(suggested, "Save Table as CSV File", [.. types.Select(t => (t.Label, t.Extension))], start).ConfigureAwait(true) is not { } chosen)
        {
            return;
        }

        TableCopyFormat format = types[chosen.Type].Format;
        AppSettings settings = _settings.Current;
        TableCopy copy = TableExport.Format(table, new TableCopyOptions(
            format,
            settings.TableCopyCellText,
            IncludeHtml: false,
            settings.TableCopyGuardsFormulas,
            rows?.First,
            rows?.Last));

        try
        {
            await File.WriteAllTextAsync(chosen.Path, copy.Text + "\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save the table to {Path}.", chosen.Path);
            StatusText = $"Could not save {Path.GetFileName(chosen.Path)}: {ex.Message}";

            return;
        }

        StatusText = $"Table saved as {Path.GetFileName(chosen.Path)}";
    }
}
