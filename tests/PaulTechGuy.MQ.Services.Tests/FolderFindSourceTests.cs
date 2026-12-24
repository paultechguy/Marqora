// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Services.Tests;

/// <summary>What Find All reads from a folder, on a real disk.</summary>
public sealed class FolderFindSourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("marqora-find-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_file_open_in_a_tab_is_searched_as_the_tab_has_it()
    {
        MarkdownDocument tab = Tab(Write("a.md", "on disk"), "typed, not saved");
        var source = new FolderFindSource(_root, [tab]);

        FindDocument found = Read(source).Single();

        found.Text.ShouldBe("typed, not saved");
        found.Id.ShouldBe(tab.Id);
        source.Searched.Single().Tab.ShouldBeSameAs(tab);
    }

    [Fact]
    public void A_closed_file_is_read_and_stamped_as_the_workspace_would()
    {
        string path = Write("a.md", "text");
        var source = new FolderFindSource(_root, []);

        Read(source).Single().Text.ShouldBe("text");

        SearchedDocument searched = source.Searched.Single();
        searched.Tab.ShouldBeNull();
        searched.Stamp.ShouldBe(DocumentFileReader.Read(path).Stamp);
    }

    [Fact]
    public void Tabs_outside_the_folder_and_untitled_ones_are_left_out()
    {
        Write("a.md", "text");
        MarkdownDocument untitled = Tab(null, "loose");
        MarkdownDocument elsewhere = Tab(@"C:\elsewhere\b.md", "far");

        Read(new FolderFindSource(_root, [untitled, elsewhere])).Single().Name.ShouldBe("a.md");
    }

    [Fact]
    public void What_is_passed_over_is_counted_but_never_a_file_a_tab_holds()
    {
        Write("big.md", "0123456789");
        string bigOpen = Write("big-open.md", "0123456789");
        File.SetAttributes(Write("away.md", "x"), FileAttributes.Offline);
        string awayOpen = Write("away-open.md", "x");
        File.SetAttributes(awayOpen, FileAttributes.Offline);
        string held = Write("held.md", "x");

        using FileStream locked = File.Open(held, FileMode.Open, FileAccess.Read, FileShare.None);

        var source = new FolderFindSource(_root, [Tab(bigOpen, "big"), Tab(awayOpen, "away")], maximumLength: 5);

        Read(source).Select(d => d.Name).ShouldBe(["away-open.md", "big-open.md"]);
        source.Coverage.ShouldBe(new FindCoverage(
            Path.GetFileName(_root), Files: 2, UnreadableFiles: 1, OnlineOnly: 1, TooLarge: 1));
    }

    [Fact]
    public void A_folder_that_is_not_there_is_missing_rather_than_empty()
    {
        var source = new FolderFindSource(Path.Combine(_root, "gone"), []);

        Read(source).ShouldBeEmpty();
        source.IsMissing.ShouldBeTrue();
    }

    private static List<FindDocument> Read(FolderFindSource source) =>
        [.. source.Documents(TestContext.Current.CancellationToken)];

    private string Write(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static MarkdownDocument Tab(string? path, string text) => new()
    {
        Id = Guid.NewGuid(),
        Path = path,
        Text = text,
        SavedText = text,
        LoadedUtc = DateTimeOffset.UtcNow,
    };
}
