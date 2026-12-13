// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Cli.Tests.Harness;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Cli.Tests.Verbs;

/// <summary>tables: a document's pipe tables as CSV, tab-separated text, Markdown or JSON.</summary>
public sealed class TablesVerbTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Two =
        "# Stock\n\n" +
        "| Name | Qty |\n| ---- | --: |\n| **Pens** | 12 |\n| =1+1 | 3 |\n\n" +
        "| Note |\n| ---- |\n| Ink, blue |\n";

    [Fact]
    public async Task One_table_prints_as_csv_with_the_formula_guarded()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "--table", "1", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(0, result.ToString());
        result.Out.ShouldBe("Name,Qty\r\nPens,12\r\n'=1+1,3\r\n");
    }

    [Fact]
    public async Task No_guard_and_markdown_cells_copy_what_is_written()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "--table", "1", "--no-guard", "--cells", "markdown", "--format", "tsv", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(0, result.ToString());
        result.Out.ShouldBe("Name\tQty\r\n**Pens**\t12\r\n=1+1\t3\r\n");
    }

    [Fact]
    public async Task Several_tables_to_standard_output_is_a_usage_error_that_says_what_to_do()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(2);
        result.Error.ShouldContain("2 tables were found");
        result.Out.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_table_past_the_end_is_an_input_error()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "--table", "3", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(3);
        result.Error.ShouldContain("no table 3");
    }

    [Fact]
    public async Task Out_dir_writes_each_table_with_a_byte_order_mark_and_refuses_to_overwrite()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult first = await CliRunner.RunAsync(["tables", "--out-dir", "out", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        first.ExitCode.ShouldBe(0, first.ToString());
        byte[] bytes = File.ReadAllBytes(Path.Combine(workspace.Root, "out", "stock-table-2.csv"));
        bytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
        workspace.Read("out/stock-table-2.csv").ShouldEndWith("Note\r\n\"Ink, blue\"\r\n");

        CliResult second = await CliRunner.RunAsync(["tables", "--out-dir", "out", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        second.ExitCode.ShouldBe(4);
    }

    [Fact]
    public async Task Json_carries_every_tables_rows_and_header_line()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "--json", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(0, result.ToString());
        result.Out.ShouldContain("\"tables\":[{\"index\":1,\"line\":3,\"rows\":[[\"Name\",\"Qty\"],[\"Pens\",\"12\"],[\"=1+1\",\"3\"]]},{\"index\":2,\"line\":8,\"rows\":[[\"Note\"],[\"Ink, blue\"]]}]");
    }

    [Fact]
    public async Task A_document_without_tables_is_not_an_error()
    {
        using var workspace = new Workspace();
        workspace.Text("plain.md", "# Just text\n");

        CliResult result = await CliRunner.RunAsync(["tables", "plain.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.ExitCode.ShouldBe(0, result.ToString());
        result.Error.ShouldContain("has no tables");
        result.Out.ShouldBeEmpty();
    }

    [Fact]
    public async Task Markdown_format_prints_a_lined_up_table()
    {
        using var workspace = new Workspace();
        workspace.Text("stock.md", Two);

        CliResult result = await CliRunner.RunAsync(["tables", "--table", "2", "--format", "markdown", "stock.md"], currentDirectory: workspace.Root, cancellationToken: Ct);

        result.Out.ShouldBe("| Note      |\r\n| --------- |\r\n| Ink, blue |\r\n");
    }
}
