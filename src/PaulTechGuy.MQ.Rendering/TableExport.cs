// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;
using MarkdigDocument = Markdig.Syntax.MarkdownDocument;
using MarkdigTable = Markdig.Extensions.Tables.Table;
using MarkdigTableCell = Markdig.Extensions.Tables.TableCell;
using MarkdigTableRow = Markdig.Extensions.Tables.TableRow;

namespace PaulTechGuy.MQ.Rendering;

/// <summary>
/// One table of a document, read for copying out: every cell three ways, header row first.
/// </summary>
/// <param name="HeaderLine">The zero-based source line of the header row.</param>
/// <param name="Plain">The words each cell reads as, the way the preview shows them.</param>
/// <param name="Source">Each cell exactly as written between its pipes, trimmed.</param>
/// <param name="Html">Each cell as a small piece of HTML that spreadsheets and Word paste cleanly.</param>
/// <param name="Alignments">One per column.</param>
public sealed record TableData(
    int HeaderLine,
    IReadOnlyList<IReadOnlyList<string>> Plain,
    IReadOnlyList<IReadOnlyList<string>> Source,
    IReadOnlyList<IReadOnlyList<string>> Html,
    IReadOnlyList<TableAlignment> Alignments)
{
    /// <summary>The columns every row is padded to.</summary>
    public int ColumnCount => Alignments.Count;

    /// <summary>Body rows, not counting the header.</summary>
    public int BodyRowCount => Plain.Count - 1;
}

/// <summary>What one copy produced.</summary>
/// <param name="Text">The table in the chosen format.</param>
/// <param name="Html">An HTML table to put beside it, or null when none goes on the clipboard.</param>
/// <param name="Rows">Body rows copied.</param>
/// <param name="Guarded">Cells the formula guard changed.</param>
public sealed record TableCopy(string Text, string? Html, int Rows, int Guarded);

/// <summary>How to copy a table.</summary>
/// <param name="FirstBodyRow">With <paramref name="LastBodyRow"/>, the body rows to copy, counted from zero; null for all.</param>
public sealed record TableCopyOptions(
    TableCopyFormat Format,
    TableCopyCellText Cells = TableCopyCellText.Plain,
    bool IncludeHtml = true,
    bool GuardFormulas = true,
    int? FirstBodyRow = null,
    int? LastBodyRow = null);

/// <summary>
/// Copies a pipe table out of a document as CSV, semicolon CSV, tab-separated text or Markdown,
/// with an HTML table beside the first three.
///
/// The cells are read by Markdig from the whole document, never from the table's lines alone: a
/// reference link or a footnote defined further down only resolves in the whole document, and
/// the preview resolves them. What the reader sees in a cell is what copies, which is why this has
/// its own walk over the inlines rather than <see cref="InlinePlainText"/>: a table cell has to keep
/// a <c>&lt;br&gt;</c> as a line break, an equation as its TeX and an autolink as its address, and
/// that walker, which also names headings and their anchors, must not start doing any of it.
///
/// Two things here are about spreadsheets rather than tables. A cell that starts like a formula is
/// run as one when pasted into a spreadsheet, from HTML and from plain text alike, so the guard
/// writes such a cell so it stays text: an apostrophe in plain text, and the spreadsheet's own text
/// format in HTML, where an apostrophe would show. And a spreadsheet turns <c>02134</c> into 2134
/// and <c>1/2</c> into a date; in HTML those cells are marked as text too, so they arrive as written.
/// Both were seen in Excel itself, not assumed.
/// </summary>
public static partial class TableExport
{
    private static readonly MarkdownPipeline Pipeline = MarqoraMarkdownPipeline.CreateBuilder().Build();

    /// <summary>Every table in a document, top to bottom.</summary>
    public static IReadOnlyList<TableData> ReadAll(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        string[] lines = SplitLines(markdown);
        MarkdigDocument document = Markdig.Markdown.Parse(markdown, Pipeline);
        var found = new List<TableData>();

        foreach (MarkdownTable model in MarkdownTable.FindAll(lines))
        {
            if (Read(document, model) is { } table)
            {
                found.Add(table);
            }
        }

        return found;
    }

    /// <summary>The table that holds a zero-based source line, or null when the line is not in one.</summary>
    public static TableData? ReadAt(string markdown, int line)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        string[] lines = SplitLines(markdown);

        if (MarkdownTable.At(lines, line) is not { } model)
        {
            return null;
        }

        return Read(Markdig.Markdown.Parse(markdown, Pipeline), model);
    }

    /// <summary>
    /// The body rows, counted from zero, that a selection from <paramref name="startLine"/> to
    /// <paramref name="endLine"/> covers, when it covers two or more; null otherwise, and the whole
    /// table copies. A selection inside one row never narrows: copying one word should never
    /// quietly become copying one row. A selection ending at column 0 has not reached that line,
    /// as an editor's whole-line selections end, so it does not count it.
    /// </summary>
    public static (int First, int Last)? BodyRowsCovered(MarkdownTable table, int startLine, int endLine, int endColumn)
    {
        ArgumentNullException.ThrowIfNull(table);

        int last = endColumn == 0 && endLine > startLine ? endLine - 1 : endLine;
        int[] body = [.. table.Rows.Skip(2).Select(r => r.Line)];
        int[] covered = [.. Enumerable.Range(0, body.Length).Where(i => body[i] >= startLine && body[i] <= last)];

        return covered.Length >= 2 ? (covered[0], covered[^1]) : null;
    }

    /// <summary>The table in the chosen format, and an HTML table when one belongs beside it.</summary>
    public static TableCopy Format(TableData table, TableCopyOptions options)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(options);

        int first = Math.Clamp(options.FirstBodyRow ?? 0, 0, Math.Max(0, table.BodyRowCount - 1));
        int last = Math.Clamp(options.LastBodyRow ?? table.BodyRowCount - 1, first, Math.Max(0, table.BodyRowCount - 1));
        int[] rows = table.BodyRowCount == 0
            ? [0]
            : [0, .. Enumerable.Range(first + 1, last - first + 1)];

        if (options.Format == TableCopyFormat.Markdown)
        {
            // For another markdown document, so the cells are the markdown and nothing is guarded:
            // no spreadsheet runs a pipe table. No HTML either: anything that takes HTML when it is
            // offered would paste a drawn table instead of the markdown that was asked for.
            List<IReadOnlyList<string>> cells = [.. rows.Select(r => (IReadOnlyList<string>)[.. Pad(table.Source[r], table.ColumnCount)])];
            string text = string.Join("\r\n", MarkdownTable.Write(string.Empty, cells, table.Alignments));

            return new TableCopy(text, null, rows.Length - 1, 0);
        }

        IReadOnlyList<IReadOnlyList<string>> source = options.Cells == TableCopyCellText.Markdown
            ? [.. table.Source.Select(r => (IReadOnlyList<string>)[.. r.Select(SourceCell)])]
            : table.Plain;
        int guarded = 0;
        var lines = new List<string>(rows.Length);
        char separator = options.Format switch
        {
            TableCopyFormat.CsvSemicolon => ';',
            TableCopyFormat.Tsv => '\t',
            _ => ',',
        };

        foreach (int r in rows)
        {
            var fields = new List<string>(table.ColumnCount);

            foreach (string cell in Pad(source[r], table.ColumnCount))
            {
                string value = cell;

                if (options.GuardFormulas && RunsAsFormula(value))
                {
                    value = "'" + value;
                    guarded++;
                }

                fields.Add(separator == '\t' ? TsvField(value) : CsvField(value, separator));
            }

            lines.Add(string.Join(separator, fields));
        }

        string? html = options.IncludeHtml ? HtmlTable(table, rows, options.GuardFormulas) : null;

        return new TableCopy(string.Join("\r\n", lines), html, rows.Length - 1, guarded);
    }

    /// <summary>
    /// Whether a spreadsheet would run the cell as a formula: it starts with one of the characters
    /// a formula can start with, or a full-width form of one, and is not simply a number. A lone
    /// dash, often written for "nothing" in a table, is not one either.
    /// </summary>
    public static bool RunsAsFormula(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.Length == 0 || value[0] is not ('=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '＝' or '＋' or '－' or '＠'))
        {
            return false;
        }

        return !PlainNumber().IsMatch(value) && !OnlySigns().IsMatch(value);
    }

    /// <summary>
    /// Whether a spreadsheet would change the cell on the way in: a leading zero, digits joined
    /// the way a date or a time is, or more digits than it keeps.
    /// </summary>
    public static bool ChangedBySpreadsheet(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        string trimmed = value.Trim();

        return LeadingZero().IsMatch(trimmed) || DateLike().IsMatch(trimmed) || LongDigits().IsMatch(trimmed);
    }

    private static TableData? Read(MarkdigDocument document, MarkdownTable model)
    {
        MarkdigTable? parsed = document.Descendants<MarkdigTable>().FirstOrDefault(t => t.Line == model.HeaderLine);

        IReadOnlyList<IReadOnlyList<string>> source = model.Texts;
        int columns = Math.Max(model.ColumnCount, parsed?.ColumnDefinitions.Count ?? 0);

        if (parsed is null)
        {
            // The model and Markdig agree about tables - the model's tests hold it to that - so
            // this is a table Markdig has not read, such as one inside an HTML block's reach. Its
            // source is still the best account of its cells there is.
            return new TableData(model.HeaderLine, [.. source.Select(r => (IReadOnlyList<string>)[.. r.Select(SourceCell)])], source, [.. source.Select(r => (IReadOnlyList<string>)[.. r.Select(c => WebUtility.HtmlEncode(SourceCell(c)))])], Alignments(model, columns));
        }

        var plain = new List<IReadOnlyList<string>>();
        var html = new List<IReadOnlyList<string>>();

        foreach (MarkdigTableRow row in parsed.OfType<MarkdigTableRow>())
        {
            plain.Add([.. row.OfType<MarkdigTableCell>().Select(PlainCell)]);
            html.Add([.. row.OfType<MarkdigTableCell>().Select(HtmlCell)]);
        }

        columns = Math.Max(columns, plain.Count == 0 ? 0 : plain.Max(r => r.Count));

        return new TableData(model.HeaderLine, plain, source, html, Alignments(model, columns));
    }

    private static List<TableAlignment> Alignments(MarkdownTable model, int columns) =>
        [.. Enumerable.Range(0, columns).Select(c => c < model.Alignments.Count ? model.Alignments[c] : TableAlignment.None)];

    private static IEnumerable<string> Pad(IReadOnlyList<string> row, int columns) =>
        Enumerable.Range(0, columns).Select(c => c < row.Count ? row[c] : string.Empty);

    /// <summary>A cell as written, its escaped pipes and line breaks undone, for CSV and tab-separated text.</summary>
    private static string SourceCell(string text) =>
        BrTag().Replace(text.Replace("\\|", "|", StringComparison.Ordinal), "\n");

    private static string PlainCell(MarkdigTableCell cell)
    {
        var builder = new StringBuilder();

        foreach (ParagraphBlock paragraph in cell.Descendants<ParagraphBlock>())
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            AppendPlain(paragraph.Inline, builder);
        }

        return builder.ToString().Trim(' ');
    }

    private static string HtmlCell(MarkdigTableCell cell)
    {
        var builder = new StringBuilder();

        foreach (ParagraphBlock paragraph in cell.Descendants<ParagraphBlock>())
        {
            if (builder.Length > 0)
            {
                builder.Append(SameCellBreak);
            }

            AppendHtml(paragraph.Inline, builder);
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// A line break a spreadsheet keeps inside the cell. Without the style, a pasted <c>&lt;br&gt;</c>
    /// starts a new row.
    /// </summary>
    private const string SameCellBreak = "<br style=\"mso-data-placement:same-cell\">";

    private static void AppendPlain(ContainerInline? container, StringBuilder builder)
    {
        if (container is null)
        {
            return;
        }

        foreach (Inline inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    builder.Append(literal.Content.AsSpan());
                    break;
                case CodeInline code:
                    builder.Append(code.Content);
                    break;
                case LineBreakInline:
                    builder.Append(' ');
                    break;
                case HtmlEntityInline entity:
                    builder.Append(entity.Transcoded.AsSpan());
                    break;
                case HtmlInline tag when BrTag().IsMatch(tag.Tag):
                    builder.Append('\n');
                    break;
                case HtmlInline:
                    // Any other tag goes; the words between an opening and closing tag are
                    // literals of their own and stay.
                    break;
                case MathInline math:
                    builder.Append(math.Content.AsSpan());
                    break;
                case AutolinkInline autolink:
                    builder.Append(autolink.Url);
                    break;
                case FootnoteLink:
                    break;
                case AbbreviationInline abbreviation:
                    builder.Append(abbreviation.Abbreviation?.Label);
                    break;
                case LinkDelimiterInline delimiter:
                    builder.Append(delimiter.ToLiteral());
                    AppendPlain(delimiter, builder);
                    break;
                case ContainerInline nested:
                    // Emphasis, a link's text, an image's alt text.
                    AppendPlain(nested, builder);
                    break;
            }
        }
    }

    private static void AppendHtml(ContainerInline? container, StringBuilder builder)
    {
        if (container is null)
        {
            return;
        }

        foreach (Inline inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    builder.Append(WebUtility.HtmlEncode(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    builder.Append("<code>").Append(WebUtility.HtmlEncode(code.Content)).Append("</code>");
                    break;
                case LineBreakInline:
                    builder.Append(' ');
                    break;
                case HtmlEntityInline entity:
                    builder.Append(WebUtility.HtmlEncode(entity.Transcoded.ToString()));
                    break;
                case HtmlInline tag when BrTag().IsMatch(tag.Tag):
                    builder.Append(SameCellBreak);
                    break;
                case HtmlInline:
                    break;
                case MathInline math:
                    builder.Append(WebUtility.HtmlEncode(math.Content.ToString()));
                    break;
                case AutolinkInline autolink:
                    string target = autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url;
                    AppendLink(builder, target, WebUtility.HtmlEncode(autolink.Url));
                    break;
                case FootnoteLink:
                    break;
                case AbbreviationInline abbreviation:
                    builder.Append(WebUtility.HtmlEncode(abbreviation.Abbreviation?.Label ?? string.Empty));
                    break;
                case LinkDelimiterInline delimiter:
                    builder.Append(WebUtility.HtmlEncode(delimiter.ToLiteral()));
                    AppendHtml(delimiter, builder);
                    break;
                case LinkInline { IsImage: true } image:
                    // A picture's address means nothing once pasted elsewhere; its words do.
                    var alt = new StringBuilder();
                    AppendPlain(image, alt);
                    builder.Append(WebUtility.HtmlEncode(alt.ToString()));
                    break;
                case LinkInline link:
                    var label = new StringBuilder();
                    AppendHtml(link, label);
                    AppendLink(builder, link.Url, label.ToString());
                    break;
                case EmphasisInline emphasis:
                    string? element = EmphasisElement(emphasis);

                    if (element is not null)
                    {
                        builder.Append('<').Append(element).Append('>');
                    }

                    AppendHtml(emphasis, builder);

                    if (element is not null)
                    {
                        builder.Append("</").Append(element).Append('>');
                    }

                    break;
                case ContainerInline nested:
                    AppendHtml(nested, builder);
                    break;
            }
        }
    }

    /// <summary>Only web and mail addresses stay links: a relative path points at nothing once pasted.</summary>
    private static void AppendLink(StringBuilder builder, string? url, string label)
    {
        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto))
        {
            builder.Append("<a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">").Append(label).Append("</a>");
        }
        else
        {
            builder.Append(label);
        }
    }

    private static string? EmphasisElement(EmphasisInline emphasis) => (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
    {
        ('*' or '_', 2) => "strong",
        ('*' or '_', 1) => "em",
        ('~', 2) => "del",
        ('~', 1) => "sub",
        ('^', 1) => "sup",
        _ => null,
    };

    private static string HtmlTable(TableData table, int[] rows, bool guard)
    {
        // No fills and no theme colors: a table pasted into a spreadsheet or a letter takes the
        // destination's own look. The border is the system's window-text color, named rather than
        // written, so no document color is spelled out here.
        const string Cell = "border:1px solid windowtext;padding:2px 6px;vertical-align:top;";
        var builder = new StringBuilder("<table style=\"border-collapse:collapse\">");

        for (int i = 0; i < rows.Length; i++)
        {
            int r = rows[i];
            string tag = i == 0 ? "th" : "td";

            builder.Append(i == 0 ? "<thead><tr>" : i == 1 ? "<tbody><tr>" : "<tr>");

            for (int c = 0; c < table.ColumnCount; c++)
            {
                string plain = c < table.Plain[r].Count ? table.Plain[r][c] : string.Empty;
                string html = c < table.Html[r].Count ? table.Html[r][c] : string.Empty;
                var style = new StringBuilder(Cell);

                if (table.Alignments[c] is not TableAlignment.None)
                {
                    style.Append("text-align:").Append(table.Alignments[c].ToString().ToLowerInvariant()).Append(';');
                }

                // The spreadsheet's text format: it shows the cell exactly as written and runs
                // nothing. An apostrophe here would be shown, not obeyed.
                if ((guard && RunsAsFormula(plain)) || ChangedBySpreadsheet(plain))
                {
                    style.Append("mso-number-format:\"\\@\";");
                }

                builder.Append('<').Append(tag).Append(" style=\"").Append(WebUtility.HtmlEncode(style.ToString()))
                    .Append("\">").Append(html).Append("</").Append(tag).Append('>');
            }

            builder.Append(i == 0 ? "</tr></thead>" : "</tr>");
        }

        if (rows.Length > 1)
        {
            builder.Append("</tbody>");
        }

        return builder.Append("</table>").ToString();
    }

    /// <summary>RFC 4180: quoted when it holds the separator, a quote, a line break, or spaces at either end.</summary>
    private static string CsvField(string value, char separator)
    {
        bool quote = value.Contains(separator, StringComparison.Ordinal)
            || value.Contains('"', StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal)
            || (value.Length > 0 && (value[0] == ' ' || value[^1] == ' '));

        return quote ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>
    /// The way spreadsheets copy their own cells, and so what Paste as Table reads back: quoted
    /// when it holds a tab or a line break, or starts with a quote.
    /// </summary>
    private static string TsvField(string value)
    {
        bool quote = value.Contains('\t', StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal)
            || value.StartsWith('"');

        return quote ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    [GeneratedRegex(@"^<br\s*/?>$|<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrTag();

    /// <summary>A number with either decimal mark, group separators, and an optional percent sign.</summary>
    [GeneratedRegex(@"^[+\-]?[\d\s.,]*\d[\d\s.,]*%?$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainNumber();

    [GeneratedRegex(@"^[+\-\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlySigns();

    [GeneratedRegex(@"^0\d", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingZero();

    [GeneratedRegex(@"^\d+([/:\-]\d+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex DateLike();

    [GeneratedRegex(@"^[+\-]?\d{16,}$", RegexOptions.CultureInvariant)]
    private static partial Regex LongDigits();
}
