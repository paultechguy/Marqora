// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Repositories;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Repositories.Tests;

/// <summary>The bookmarks file (docs/Bookmarks-Plan.md, D1, D3 and WP-2).</summary>
public sealed class BookmarksRepositoryTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "marqora-bookmarks", Guid.NewGuid().ToString("n"));

    private readonly AppPaths _paths;
    private readonly JsonBookmarksRepository _repository;

    public BookmarksRepositoryTests()
    {
        Directory.CreateDirectory(_root);
        _paths = new AppPaths(_root, _root);
        _paths.EnsureCreated();
        _repository = new JsonBookmarksRepository(_paths, NullLogger<JsonBookmarksRepository>.Instance);
    }

    public void Dispose()
    {
        _repository.Dispose();

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_file_yet_reads_as_empty()
    {
        StoredBookmarks loaded = await _repository.LoadAsync(Token);

        loaded.Files.ShouldBeEmpty();
        loaded.NextSequence.ShouldBe(1);
    }

    [Fact]
    public async Task What_is_written_reads_back()
    {
        var stored = new StoredBookmarks(6,
        [
            new BookmarkFile(@"C:\docs\a.md", 2, [new Bookmark("x1", 4, "## Setup"), new Bookmark("x2", 9, "| a |", Moved: true)]),
            new BookmarkFile(@"C:\docs\b.md", 5, [new Bookmark("y1", 1, string.Empty)]),
        ]);

        await _repository.SaveAsync(stored, Token);
        StoredBookmarks loaded = await _repository.LoadAsync(Token);

        loaded.NextSequence.ShouldBe(6);
        loaded.Files.Count.ShouldBe(2);
        loaded.Files[0].ShouldSatisfyAllConditions(
            file => file.Key.ShouldBe(@"C:\docs\a.md"),
            file => file.Sequence.ShouldBe(2),
            file => file.Marks.ShouldBe([new Bookmark("x1", 4, "## Setup"), new Bookmark("x2", 9, "| a |", Moved: true)]));
        loaded.Files[1].Marks.ShouldBe([new Bookmark("y1", 1, string.Empty)]);
    }

    [Fact]
    public async Task Untitled_documents_and_long_lines_are_not_written_whole()
    {
        string longLine = new('x', Bookmark.TextLimit + 50);

        await _repository.SaveAsync(
            new StoredBookmarks(3,
            [
                new BookmarkFile(BookmarkKeys.Untitled(Guid.NewGuid()), 1, [new Bookmark("u", 1, "draft")]),
                new BookmarkFile(@"C:\docs\a.md", 2, [new Bookmark("a", 1, longLine)]),
            ]),
            Token);

        StoredBookmarks loaded = await _repository.LoadAsync(Token);

        loaded.Files.ShouldHaveSingleItem().Marks.ShouldHaveSingleItem().Text.ShouldBe(longLine[..Bookmark.TextLimit]);
    }

    [Fact]
    public async Task A_file_from_a_newer_build_is_read_rather_than_lost()
    {
        await File.WriteAllTextAsync(
            _paths.BookmarksFilePath,
            """{ "schemaVersion": 99, "nextSequence": 3, "files": [ { "path": "C:\\a.md", "sequence": 2, "marks": [ { "id": "1", "line": 7, "text": "t", "futureField": true } ] } ] }""",
            Token);

        (await _repository.LoadAsync(Token)).Files.ShouldHaveSingleItem().Marks.ShouldHaveSingleItem().Line.ShouldBe(7);
    }

    [Fact]
    public async Task Damaged_entries_are_skipped_and_the_counter_stays_ahead_of_every_file()
    {
        await File.WriteAllTextAsync(
            _paths.BookmarksFilePath,
            """
            { "schemaVersion": 1, "nextSequence": 1, "files": [
              { "path": "C:\\a.md", "sequence": 4, "marks": [
                { "id": "1", "line": 7, "text": "kept" },
                { "id": "1", "line": 8, "text": "same id" },
                { "id": "2", "line": 7, "text": "same line" },
                { "id": "", "line": 9, "text": "no id" },
                { "id": "3", "line": 0, "text": "no line" } ] },
              { "path": "", "sequence": 5, "marks": [ { "id": "4", "line": 1, "text": "no path" } ] },
              { "path": "C:\\b.md", "sequence": 6, "marks": [] } ] }
            """,
            Token);

        StoredBookmarks loaded = await _repository.LoadAsync(Token);

        loaded.Files.ShouldHaveSingleItem().Marks.ShouldBe([new Bookmark("1", 7, "kept")]);
        loaded.NextSequence.ShouldBe(5);
    }

    [Fact]
    public async Task A_corrupt_file_is_kept_aside_rather_than_written_over()
    {
        await File.WriteAllTextAsync(_paths.BookmarksFilePath, "{ not json", Token);

        (await _repository.LoadAsync(Token)).Files.ShouldBeEmpty();
        await _repository.SaveAsync(StoredBookmarks.Empty, Token);

        (await File.ReadAllTextAsync(_paths.BookmarksFilePath + ".corrupt", Token)).ShouldBe("{ not json");
    }

    [Fact]
    public async Task Delete_removes_the_file_and_is_quiet_when_there_is_none()
    {
        await _repository.SaveAsync(new StoredBookmarks(2, [new BookmarkFile(@"C:\a.md", 1, [new Bookmark("1", 1, "t")])]), Token);
        File.Exists(_paths.BookmarksFilePath).ShouldBeTrue();

        await _repository.DeleteAsync(Token);
        await _repository.DeleteAsync(Token);

        File.Exists(_paths.BookmarksFilePath).ShouldBeFalse();
    }
}
