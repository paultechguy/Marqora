// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Markdown.Tests;

/// <summary>
/// The source pane's table keys find cells with <c>webshell/table-cells.js</c>, a second reading of
/// tables that has to agree with <see cref="MarkdownTable"/>. Neither can call the other, so both
/// are held to one fixture, <c>table-cells-fixture.json</c> beside this file: this test checks the
/// model against it, and <c>build/Test-TableCells.ps1</c> runs the script against it under node.
///
/// Each case is a document, and the tables the model finds in it with every row's cells. After a
/// deliberate change to the model, set MQ_REWRITE_TABLE_FIXTURE=1 and run this test once to write
/// the new answers, read the diff, then run the node check to see whether the script agrees.
///
/// HTML and math blocks are not in the fixture: the model keeps out of them and the script does
/// not look for them, which its header explains.
/// </summary>
public sealed class TableCellsFixtureTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact]
    public void The_model_gives_the_answers_the_fixture_records()
    {
        string path = FixturePath();
        JsonArray cases = JsonNode.Parse(File.ReadAllText(path))!.AsArray();

        foreach (JsonNode? item in cases)
        {
            string[] lines = [.. item!["lines"]!.AsArray().Select(l => (string)l!)];
            item["tables"] = Describe(lines);
        }

        string actual = cases.ToJsonString(Indented).Replace("\r\n", "\n") + "\n";

        if (Environment.GetEnvironmentVariable("MQ_REWRITE_TABLE_FIXTURE") == "1")
        {
            File.WriteAllText(path, actual);
        }

        actual.ShouldBe(File.ReadAllText(path).Replace("\r\n", "\n"));
    }

    private static JsonArray Describe(string[] lines)
    {
        var tables = new JsonArray();

        foreach (MarkdownTable table in MarkdownTable.FindAll(lines))
        {
            var rows = new JsonArray();

            foreach (TableRow row in table.Rows)
            {
                var cells = new JsonArray();

                foreach (TableCell cell in row.Cells)
                {
                    cells.Add(new JsonArray(cell.Start, cell.End, cell.TextStart, cell.TextEnd));
                }

                rows.Add(new JsonObject { ["line"] = row.Line, ["cells"] = cells });
            }

            tables.Add(new JsonObject
            {
                ["header"] = table.HeaderLine,
                ["last"] = table.LastLine,
                ["columns"] = table.ColumnCount,
                ["rows"] = rows,
            });
        }

        return tables;
    }

    private static string FixturePath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PaulTechGuy.MQ.slnx")))
        {
            directory = directory.Parent;
        }

        directory.ShouldNotBeNull("The repository root was not found above the test's folder.");

        return Path.Combine(directory.FullName, "tests", "PaulTechGuy.MQ.Markdown.Tests", "table-cells-fixture.json");
    }
}
