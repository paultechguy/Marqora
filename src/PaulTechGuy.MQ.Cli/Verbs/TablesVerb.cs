// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Text;
using PaulTechGuy.MQ.Cli.Commands;
using PaulTechGuy.MQ.Cli.Inputs;
using PaulTechGuy.MQ.Cli.Outputs;
using PaulTechGuy.MQ.Cli.Reporting;
using PaulTechGuy.MQ.Cli.Settings;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Rendering;

namespace PaulTechGuy.MQ.Cli.Verbs;

/// <summary>
/// tables: a document's pipe tables as CSV, semicolon CSV, tab-separated text or Markdown, as
/// Copy Table As makes them in the app.
///
/// One table goes to standard output. Several need a folder (--out-dir), where each is written as
/// <c>&lt;document&gt;-table-&lt;n&gt;</c>, or --json, which carries every table's rows; CSV has no
/// way to say where one table ends and the next begins, so printing several would only be a guess.
/// Files are UTF-8 with a byte order mark, which is how a spreadsheet knows to read accents, and
/// end every row with CRLF. Standard output carries no byte order mark.
/// </summary>
internal static class TablesVerb
{
    private const string StandardOutput = "-";

    internal sealed record Options(
        InputOptions Inputs,
        Option<string> Format,
        Option<int?> Table,
        Option<string?> Cells,
        Option<bool> NoGuard,
        Option<string?> Output,
        Option<string?> OutDir,
        Option<bool> Overwrite);

    private sealed record Found(Document Document, int Index, TableData Table);

    public static async Task<ExitCode> RunAsync(RunContext context, ParseResult parse, Options options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(options);

        string? output = parse.GetValue(options.Output);
        string? outDir = parse.GetValue(options.OutDir);
        int? only = parse.GetValue(options.Table);
        TableCopyFormat format = FormatNamed(parse.GetValue(options.Format));

        if (output is not null && outDir is not null)
        {
            throw new UsageException("-o and --out-dir cannot be combined: -o names one output, --out-dir a folder for several.");
        }

        AppSettings settings = (await SettingsSource.LoadAsync(context).ConfigureAwait(false)).Settings;
        TableCopyCellText cells = parse.GetValue(options.Cells) switch
        {
            "plain" => TableCopyCellText.Plain,
            "markdown" => TableCopyCellText.Markdown,
            _ => settings.TableCopyCellText,
        };
        bool guard = settings.TableCopyGuardsFormulas && !parse.GetValue(options.NoGuard);

        (IReadOnlyList<InputFile> files, ExitCode worst) = Documents.Resolve(context, parse, options.Inputs);

        if (files.Count == 0)
        {
            return ExitCodes.Worst(worst, ExitCode.Input);
        }

        if (outDir is not null && files.Any(f => f.IsStandardInput))
        {
            throw new UsageException("Standard input has no name to give its tables' files; use -o, or name the document.");
        }

        string? baseDir = parse.GetValue(options.Inputs.BaseDir);
        var documents = new List<(Document Document, IReadOnlyList<Found> Tables)>();

        foreach (InputFile input in files)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (await Documents.ReadAsync(context, input, baseDir).ConfigureAwait(false) is not { } document)
            {
                worst = ExitCodes.Worst(worst, ExitCode.Input);

                if (context.FailFast)
                {
                    return worst;
                }

                continue;
            }

            IReadOnlyList<TableData> tables = TableExport.ReadAll(document.File.Text);

            if (tables.Count == 0)
            {
                context.Reporter.Notice(document.Display, "has no tables.");
            }

            List<Found> chosen = [.. tables.Select((t, i) => new Found(document, i + 1, t))];

            if (only is { } n)
            {
                if (n > tables.Count)
                {
                    context.Reporter.Error(document.Display, $"has {tables.Count} table{(tables.Count == 1 ? string.Empty : "s")}, so there is no table {n}.");
                    worst = ExitCodes.Worst(worst, ExitCode.Input);

                    if (context.FailFast)
                    {
                        return worst;
                    }

                    chosen = [];
                }
                else if (tables.Count > 0)
                {
                    chosen = [chosen[n - 1]];
                }
            }

            documents.Add((document, chosen));
        }

        List<Found> all = [.. documents.SelectMany(d => d.Tables)];
        var copyOptions = new TableCopyOptions(format, cells, IncludeHtml: false, GuardFormulas: guard);
        var written = new Dictionary<Document, List<string>>();

        if (outDir is not null)
        {
            string folder = context.FullPath(outDir);
            PlannedOutput[] planned = [.. all.Select(f => new PlannedOutput(
                f.Document.Display,
                Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(f.Document.Input.FullPath!)}-table-{f.Index}{Extension(format)}"),
                OutputKind.File))];

            ExitCode checkedOut = OutputPlan.Check(context, files, planned, parse.GetValue(options.Overwrite));

            if (checkedOut != ExitCode.Success)
            {
                return ExitCodes.Worst(worst, checkedOut);
            }

            Directory.CreateDirectory(folder);

            for (int i = 0; i < all.Count; i++)
            {
                if (!await WriteFileAsync(context, all[i], planned[i].FullPath, copyOptions, format).ConfigureAwait(false))
                {
                    return ExitCodes.Worst(worst, ExitCode.Output);
                }

                Remember(written, all[i].Document, planned[i].FullPath);
            }
        }
        else if (output is not null && output != StandardOutput)
        {
            Found one = Single(all, context.Results.IsJson);
            string path = context.FullPath(output);
            ExitCode checkedOut = OutputPlan.Check(context, files, [new PlannedOutput(one.Document.Display, path, OutputKind.File)], parse.GetValue(options.Overwrite));

            if (checkedOut != ExitCode.Success)
            {
                return ExitCodes.Worst(worst, checkedOut);
            }

            if (!await WriteFileAsync(context, one, path, copyOptions, format).ConfigureAwait(false))
            {
                return ExitCodes.Worst(worst, ExitCode.Output);
            }

            Remember(written, one.Document, path);
        }
        else if (!context.Results.IsJson && all.Count > 0)
        {
            Found one = Single(all, json: false);
            TableCopy copy = TableExport.Format(one.Table, copyOptions);

            ReportGuarded(context, one, copy);
            context.Results.Text(copy.Text + "\r\n");
        }

        foreach ((Document document, IReadOnlyList<Found> tables) in documents)
        {
            context.Results.Json(new JsonLine
            {
                Path = document.Display,
                Verb = context.Verb,
                Outcome = written.ContainsKey(document) ? Outcomes.Exported : Outcomes.Passed,
                Outputs = written.TryGetValue(document, out List<string>? paths) ? paths : [],
                BaseDir = document.Input.IsStandardInput ? document.BaseFolder : null,
                Tables = [.. tables.Select(f => new JsonTable(
                    f.Index,
                    f.Table.HeaderLine + 1,
                    cells == TableCopyCellText.Markdown ? f.Table.Source : f.Table.Plain))],
            });
        }

        return worst;
    }

    private static TableCopyFormat FormatNamed(string? name) => name switch
    {
        "csv-semicolon" => TableCopyFormat.CsvSemicolon,
        "tsv" => TableCopyFormat.Tsv,
        "markdown" => TableCopyFormat.Markdown,
        _ => TableCopyFormat.Csv,
    };

    private static string Extension(TableCopyFormat format) => format switch
    {
        TableCopyFormat.Tsv => ".tsv",
        TableCopyFormat.Markdown => ".md",
        _ => ".csv",
    };

    /// <summary>The one table a single output can hold, or a usage error that says how to ask for more.</summary>
    private static Found Single(IReadOnlyList<Found> all, bool json)
    {
        if (all.Count == 1)
        {
            return all[0];
        }

        if (all.Count == 0)
        {
            throw new UsageException("There is no table to write.");
        }

        throw new UsageException(json
            ? $"{all.Count} tables were found, and -o names one file. Pick one with --table, or use --out-dir."
            : $"{all.Count} tables were found. Pick one with --table, or use --out-dir or --json.");
    }

    private static async Task<bool> WriteFileAsync(RunContext context, Found found, string path, TableCopyOptions options, TableCopyFormat format)
    {
        TableCopy copy = TableExport.Format(found.Table, options);

        // A spreadsheet reads a CSV's accents correctly only when the file says it is UTF-8. A
        // markdown file needs no such mark, and Marqora writes its own without one.
        Encoding encoding = format == TableCopyFormat.Markdown ? new UTF8Encoding(false) : new UTF8Encoding(true);

        try
        {
            await File.WriteAllTextAsync(path, copy.Text + "\r\n", encoding, context.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Reporter.Error(found.Document.Display, $"Could not write {path}: {ex.Message}");

            return false;
        }

        ReportGuarded(context, found, copy);
        context.Reporter.Summary(found.Document.Display, $"table {found.Index} written to {path}.");

        return true;
    }

    private static void ReportGuarded(RunContext context, Found found, TableCopy copy)
    {
        if (copy.Guarded > 0)
        {
            context.Reporter.Detail(found.Document.Display, $"table {found.Index}: {copy.Guarded} cell{(copy.Guarded == 1 ? string.Empty : "s")} kept from running as a formula.");
        }
    }

    private static void Remember(Dictionary<Document, List<string>> written, Document document, string path)
    {
        if (!written.TryGetValue(document, out List<string>? list))
        {
            written[document] = list = [];
        }

        list.Add(path);
    }
}
