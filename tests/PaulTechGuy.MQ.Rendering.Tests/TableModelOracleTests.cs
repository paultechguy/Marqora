// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PaulTechGuy.MQ.Markdown;
using Shouldly;
using Xunit;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;

namespace PaulTechGuy.MQ.Rendering.Tests;

/// <summary>
/// <see cref="MarkdownTable"/> against Markdig, run through Marqora's own pipeline.
///
/// The editor's table commands and Format Document read tables through the model, and what a
/// reader sees is whatever Markdig renders. Where the two disagree the editor would "fix" a
/// table into something that displays differently, so the renderer is the oracle: for every
/// table the model finds, Markdig must find the same table, on the same line, with the same
/// rows and the same cell text. The model may miss a table Markdig renders - it is conservative
/// on purpose - but it may never invent one.
/// </summary>
public sealed class TableModelOracleTests
{
    private static readonly MarkdownPipeline Pipeline = MarqoraMarkdownPipeline.CreateBuilder().Build();

    public static TheoryData<string, string> Cases => new()
    {
        { "pipe in a code span", "| Name | Code |\n| --- | --- |\n| x | `a|b` |" },
        { "escaped pipe", "| A | B |\n| --- | --- |\n| a\\|b | c |" },
        { "more cells than the header", "| One | Two |\n| --- | --- |\n| a | b | c |" },
        { "header wider than the divider", "| One | Two | Three |\n| --- | --- |\n| a | b | c |" },
        { "no outer pipes", "One | Two\n--- | ---\na | b" },
        { "in a quote", "> | One | Two |\n> | --- | --- |\n> | a | b |" },
        { "text straight after", "| One | Two |\n| --- | --- |\n| a | b |\nlazy line" },
        { "text straight before", "Some text\n| One | Two |\n| --- | --- |\n| a | b |" },
        { "one column without pipes", "One\n---\na" },
        { "heading after", "| a | b |\n| --- | --- |\n| 1 | 2 |\n## next" },
        { "list after", "| a | b |\n| --- | --- |\n| 1 | 2 |\n- item" },
        { "fence after", "| a | b |\n| --- | --- |\n| 1 | 2 |\n```\ncode\n```" },
        { "row without a pipe in the middle", "| a | b |\n| --- | --- |\n| 1 | 2 |\nno pipe\n| 3 | 4 |" },
        { "unclosed backtick", "| `a | b |\n| --- | --- |\n| 1 | 2 |" },
        { "body rows without a leading pipe", "| a | b |\n| --- | --- |\n1 | 2\n3 \\| x | 4" },
        { "one column with pipes", "| a |\n| --- |\n| 1 |" },
        { "divider without a pipe", "a | b\n---\n1 | 2" },
        { "header without a pipe", "a\n| --- |\n1" },
        { "quote then lazy text", "> | a | b |\n> | --- | --- |\n> | 1 | 2 |\nlazy" },
        { "only an escaped pipe in a body row", "| a | b |\n| --- | --- |\nx \\| y" },
        { "spaces inside the divider's dashes", "| a | b |\n| - - | --- |\n| 1 | 2 |" },
        { "indented code", "text\n\n    | a | b |\n    | --- | --- |" },
        { "single dashes in the divider", "| a | b |\n| - | :- |\n| 1 | 2 |" },
        { "thematic break before", "***\n| a | b |\n| --- | --- |" },
        { "in a code fence", "```\n| a | b |\n| --- | --- |\n```" },
        { "in a quoted code fence", "> ```\n> | a | b |\n> | --- | --- |\n> ```" },
        { "in an html block", "<div>\n| a | b |\n| --- | --- |\n</div>" },
        { "front matter", "---\n| a | b |\n| --- | --- |\n---\n\nText" },
        { "double backtick code span", "| A | B |\n| --- | --- |\n| `` a ` | b `` | c |" },
        { "two tables", "| a | b |\n| --- | --- |\n\n| c | d |\n| --- | --- |\n| 1 | 2 |" },
        { "in a list item", "- item\n\n  | a | b |\n  | --- | --- |\n  | 1 | 2 |" },
        { "empty cells", "| a | b |\n| --- | --- |\n|  | 2 |\n| 1 |  |" },
        { "alignment colons", "| L | C | R |\n|:--|:-:|--:|\n| x | y | z |" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_model_reads_each_case_as_Markdig_renders_it(string name, string markdown)
    {
        _ = name;
        AssertAgrees(markdown, requireEveryTable: true);
    }

    /// <summary>
    /// The fixture document holds every kind of table the app has been asked to show, and some
    /// the model deliberately leaves alone (a header on a list item's own line, grid tables), so
    /// here the model may find fewer. Every one it finds must be Markdig's.
    /// </summary>
    [Fact]
    public void The_model_never_invents_a_table_in_the_fixture_document()
    {
        string markdown = File.ReadAllText(FindFixture());

        int matched = AssertAgrees(markdown, requireEveryTable: false);

        matched.ShouldBeGreaterThan(10);
    }

    private static int AssertAgrees(string markdown, bool requireEveryTable)
    {
        string text = markdown.Replace("\r\n", "\n");
        string[] lines = text.Split('\n');
        int[] lineStarts = LineStarts(text);

        MarkdownDocument document = Markdig.Markdown.Parse(text, Pipeline);

        // Grid tables are Markdig tables too, and the model does not read them.
        var rendered = document.Descendants<MdTable>()
            .Where(t => !lines[t.Line].TrimStart(' ', '>').StartsWith('+'))
            .ToList();

        IReadOnlyList<MarkdownTable> model = MarkdownTable.FindAll(lines);

        foreach (MarkdownTable table in model)
        {
            MdTable? match = rendered.FirstOrDefault(t => HeaderLineOf(t, lineStarts) == table.HeaderLine);

            match.ShouldNotBeNull($"The model found a table at line {table.HeaderLine + 1} that Markdig does not render.");

            var rows = match.OfType<MdTableRow>().ToList();
            IReadOnlyList<IReadOnlyList<string>> texts = table.Texts;

            texts.Count.ShouldBe(rows.Count, $"Rows of the table at line {table.HeaderLine + 1}.");

            for (int r = 0; r < rows.Count; r++)
            {
                var cells = rows[r].OfType<MdTableCell>().Select(c => CellText(c, text)).ToList();

                for (int c = 0; c < Math.Max(cells.Count, texts[r].Count); c++)
                {
                    string expected = c < cells.Count ? cells[c] : string.Empty;
                    string actual = c < texts[r].Count ? texts[r][c] : string.Empty;

                    if (AttributesTakenOff(actual, expected))
                    {
                        continue;
                    }

                    actual.ShouldBe(expected,$"Cell {c + 1} of row {r + 1} of the table at line {table.HeaderLine + 1}.");
                }
            }
        }

        if (requireEveryTable)
        {
            model.Count.ShouldBe(rendered.Count, "Tables Markdig renders that the model does not find.");
        }

        return model.Count;
    }

    /// <summary>
    /// The line the header is on. Markdig's table starts where its paragraph does, which is above
    /// the header when lines of text come first, so this is read from the first cell instead.
    /// </summary>
    private static int HeaderLineOf(MdTable table, int[] lineStarts)
    {
        int position = table.OfType<MdTableRow>().First().Span.Start;
        int line = Array.BinarySearch(lineStarts, position);

        return line >= 0 ? line : ~line - 1;
    }

    /// <summary>
    /// The cell's text as it stands in the source. The cell's own span when Markdig gives one;
    /// otherwise from its first inline to its last.
    /// </summary>
    private static string CellText(MdTableCell cell, string source)
    {
        if (cell.Span.Length > 0)
        {
            return source[cell.Span.Start..(cell.Span.End + 1)].Trim().Trim('|').Trim();
        }

        var spans = cell.Descendants<ParagraphBlock>()
            .SelectMany(p => p.Inline?.Descendants<Inline>() ?? [])
            .Where(i => i.Parent is not null && i.Span.Length > 0)
            .Select(i => i.Span)
            .ToList();

        if (spans.Count == 0)
        {
            return string.Empty;
        }

        int start = spans.Min(s => s.Start);
        int end = spans.Max(s => s.End);

        return source[start..(end + 1)].Trim();
    }

    /// <summary>
    /// The generic attributes extension takes a trailing <c>{.class}</c> off the text it follows,
    /// so Markdig's cell ends before it while the source cell still holds it.
    /// </summary>
    private static bool AttributesTakenOff(string actual, string expected) =>
        actual.StartsWith(expected, StringComparison.Ordinal)
        && System.Text.RegularExpressions.Regex.IsMatch(actual[expected.Length..], @"^\{[^{}]*\}$");

    private static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }

    private static string FindFixture()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "docs", "UltimateMarkdownContent.md")))
        {
            directory = directory.Parent;
        }

        directory.ShouldNotBeNull("The repository root was not found above the test's folder.");

        return Path.Combine(directory.FullName, "docs", "UltimateMarkdownContent.md");
    }
}
