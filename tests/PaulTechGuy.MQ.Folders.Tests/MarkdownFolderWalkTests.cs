// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

public sealed class MarkdownFolderWalkTests
{
    [Fact]
    public void Files_come_in_the_panels_order_folders_first_and_by_natural_name()
    {
        using var temp = new TempFolder();
        temp.File("root/b10.md");
        temp.File("root/b2.md");
        temp.File("root/a.md");
        temp.File("root/zoo/inside.md");
        temp.File("root/art/deep/last.md");
        temp.File("root/art/first.md");

        Names(temp, "root").ShouldBe(
            ["art/deep/last.md", "art/first.md", "zoo/inside.md", "a.md", "b2.md", "b10.md"]);
    }

    [Fact]
    public void Only_markdown_counts_and_hidden_places_are_not_entered()
    {
        using var temp = new TempFolder();
        temp.File("root/yes.md");
        temp.File("root/notes.txt");
        temp.File("root/logo.png");
        temp.File("root/.draft.md");
        temp.File("root/node_modules/pkg/README.md");
        temp.File("root/.git/x.md");
        temp.File("root/bin/x.md");

        Names(temp, "root").ShouldBe(["yes.md"]);
    }

    [Fact]
    public void A_file_named_by_gitignore_counts()
    {
        using var temp = new TempFolder();
        temp.Folder("root/.git");
        temp.File("root/.gitignore", "plans/\n");
        temp.File("root/plans/next.md");

        Names(temp, "root").ShouldBe(["plans/next.md"]);
    }

    [Fact]
    public void A_junction_below_the_start_is_counted_and_not_followed()
    {
        using var temp = new TempFolder();
        temp.File("root/a.md");
        Junction(temp.Full("root/loop"), temp.Full("root"));

        var walk = new MarkdownFolderWalk(temp.Full("root"));

        walk.Files(TestContext.Current.CancellationToken).Count().ShouldBe(1);
        walk.SkippedLinks.ShouldBe(1);

        Directory.Delete(temp.Full("root/loop"));
    }

    [Fact]
    public void Starting_on_a_junction_is_allowed()
    {
        using var temp = new TempFolder();
        temp.File("real/a.md");
        Junction(temp.Full("link"), temp.Full("real"));

        new MarkdownFolderWalk(temp.Full("link")).Files(TestContext.Current.CancellationToken).Count().ShouldBe(1);

        Directory.Delete(temp.Full("link"));
    }

    [Fact]
    public void The_ceiling_counts_every_entry_and_says_it_was_reached()
    {
        using var temp = new TempFolder();

        for (int i = 0; i < 20; i++)
        {
            temp.File($"root/f{i:00}.cs");
        }

        var cut = new MarkdownFolderWalk(temp.Full("root"), ceiling: 19);
        cut.Files(TestContext.Current.CancellationToken).Count().ShouldBe(0);
        cut.IsIncomplete.ShouldBeTrue();

        var whole = new MarkdownFolderWalk(temp.Full("root"), ceiling: 20);
        whole.Files(TestContext.Current.CancellationToken).Count().ShouldBe(0);
        whole.IsIncomplete.ShouldBeFalse();
    }

    [Fact]
    public void A_folder_that_is_not_there_says_so()
    {
        using var temp = new TempFolder();
        var walk = new MarkdownFolderWalk(temp.Full("nowhere"));

        walk.Files(TestContext.Current.CancellationToken).ShouldBeEmpty();
        walk.IsMissing.ShouldBeTrue();
    }

    [Fact]
    public void A_canceled_walk_throws()
    {
        using var temp = new TempFolder();
        temp.File("root/a.md");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Should.Throw<OperationCanceledException>(
            () => new MarkdownFolderWalk(temp.Full("root")).Files(cancel.Token).Count());
    }

    [Theory]
    [InlineData(0x20, false)]
    [InlineData(0x21, false)]
    [InlineData(0x420, false)]
    [InlineData(0x1000, true)]
    [InlineData(0x40000, true)]
    [InlineData(0x400020, true)]
    public void Content_kept_elsewhere_is_known_by_its_attributes(int attributes, bool expected) =>
        MarkdownFolderWalk.IsOnlineOnly((FileAttributes)attributes).ShouldBe(expected);

    [Fact]
    public void An_offline_file_is_handed_over_marked()
    {
        using var temp = new TempFolder();
        File.SetAttributes(temp.File("root/away.md"), FileAttributes.Offline);

        new MarkdownFolderWalk(temp.Full("root"))
            .Files(TestContext.Current.CancellationToken).Single().IsOnlineOnly.ShouldBeTrue();
    }

    private static string[] Names(TempFolder temp, string folder) =>
        [.. new MarkdownFolderWalk(temp.Full(folder)).Files(TestContext.Current.CancellationToken)
            .Select(f => Path.GetRelativePath(temp.Full(folder), f.FullPath).Replace('\\', '/'))];

    /// <summary>A junction, which unlike a symbolic link needs no privilege to make.</summary>
    private static void Junction(string link, string target)
    {
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", link, target },
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;

        made.WaitForExit();
        made.ExitCode.ShouldBe(0);
    }
}
