// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Repositories;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Services.Tests;

/// <summary>
/// The bookmarks store (docs/Bookmarks-Plan.md, WP-2): when it writes, what it refuses, and what
/// renames, deletes, Save As, clears and the preference do to it. Real files where the question is
/// about the disk; only the JSON is stood in for.
/// </summary>
public sealed class BookmarksServiceTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeBookmarksRepository _repository = new();
    private readonly BookmarksService _bookmarks;
    private readonly DocumentWorkspace _workspace;

    public BookmarksServiceTests()
    {
        _bookmarks = FakeBookmarks.Create(_repository);
        _workspace = new DocumentWorkspace(
            new FakeFileWatcherFactory(),
            new FakeSettingsService(),
            new FakeDocumentLocks(),
            new FakeDocumentPins(),
            _bookmarks,
            new FakeRecycleBin(),
            NullLogger<DocumentWorkspace>.Instance);
    }

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Bookmark M(string id, int line, string text = "text", bool moved = false) => new(id, line, text, moved);

    private string Key(string name) => _bookmarks.KeyFor(_folder.Write(name, "# Notes\n"), Guid.NewGuid());

    // ------------------------------------------------------------------ writing

    [Fact]
    public async Task Adding_a_bookmark_is_written_at_once()
    {
        string key = Key("a.md");

        await _bookmarks.ReportAsync(key, 0, [M("1", 3)], Token);

        _repository.SaveCount.ShouldBe(1);
        _repository.Saved!.Files.ShouldHaveSingleItem().Marks.ShouldBe([M("1", 3)]);
    }

    [Fact]
    public async Task Lines_moving_under_typing_are_written_once_on_the_delay()
    {
        string key = Key("a.md");
        await _bookmarks.ReportAsync(key, 0, [M("1", 3)], Token);

        await _bookmarks.ReportAsync(key, 0, [M("1", 4)], Token);
        await _bookmarks.ReportAsync(key, 0, [M("1", 5)], Token);
        await _bookmarks.ReportAsync(key, 0, [M("1", 6)], Token);

        _repository.SaveCount.ShouldBe(1);

        await _bookmarks.FlushAsync(Token);

        _repository.SaveCount.ShouldBe(2);
        _repository.Saved!.Files.ShouldHaveSingleItem().Marks.ShouldBe([M("1", 6)]);
    }

    [Fact]
    public async Task A_report_that_changes_nothing_writes_nothing()
    {
        string key = Key("a.md");
        await _bookmarks.ReportAsync(key, 0, [M("1", 3)], Token);

        await _bookmarks.ReportAsync(key, 0, [M("1", 3)], Token);
        await _bookmarks.FlushAsync(Token);

        _repository.SaveCount.ShouldBe(1);
    }

    [Fact]
    public async Task A_report_older_than_the_last_generation_is_ignored()
    {
        string key = Key("a.md");
        _bookmarks.Place(key, 2, [M("1", 10)]);

        (await _bookmarks.ReportAsync(key, 1, [M("1", 4)], Token)).ShouldBeFalse();
        _bookmarks.MarksOf(key).ShouldBe([M("1", 10)]);

        (await _bookmarks.ReportAsync(key, 2, [M("1", 11)], Token)).ShouldBeTrue();
        _bookmarks.MarksOf(key).ShouldBe([M("1", 11)]);
    }

    [Fact]
    public async Task A_stale_report_is_refused_even_after_the_last_bookmark_went()
    {
        string key = Key("a.md");
        _bookmarks.Place(key, 3, []);

        (await _bookmarks.ReportAsync(key, 2, [M("1", 4)], Token)).ShouldBeFalse();
        _bookmarks.MarksOf(key).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tab_opened_again_counts_its_generations_from_the_start()
    {
        string key = Key("a.md");
        _bookmarks.Place(key, 5, [M("1", 10)]);

        _bookmarks.RestartGenerations(key);

        (await _bookmarks.ReportAsync(key, 1, [M("1", 12)], Token)).ShouldBeTrue();
        _bookmarks.MarksOf(key).ShouldBe([M("1", 12)]);
    }

    // ------------------------------------------------------------------ moved

    [Fact]
    public async Task A_moved_bookmark_stays_moved_until_its_line_is_edited()
    {
        string key = Key("a.md");
        _bookmarks.Place(key, 0, [M("1", 2, "old", moved: true)]);

        await _bookmarks.ReportAsync(key, 0, [M("1", 3, "old")], Token);
        _bookmarks.MarksOf(key).ShouldBe([M("1", 3, "old", moved: true)]);

        await _bookmarks.ReportAsync(key, 0, [M("1", 3, "edited")], Token);
        _bookmarks.MarksOf(key).ShouldBe([M("1", 3, "edited")]);
    }

    [Fact]
    public async Task A_long_line_placed_whole_stays_moved_when_the_source_pane_reports_it_cut()
    {
        // The relocator answers with whole lines; the source pane reports them cut at the limit.
        string key = Key("a.md");
        string line = new('x', Bookmark.TextLimit + 40);
        _bookmarks.Place(key, 0, [M("1", 2, line, moved: true)]);

        await _bookmarks.ReportAsync(key, 0, [M("1", 2, Bookmark.Cut(line))], Token);

        _bookmarks.MarksOf(key).ShouldBe([M("1", 2, Bookmark.Cut(line), moved: true)]);
    }

    [Fact]
    public void Arriving_at_a_moved_bookmark_settles_it()
    {
        string key = Key("a.md");
        _bookmarks.Place(key, 0, [M("1", 2, moved: true), M("2", 5, moved: true)]);

        _bookmarks.Arrived(key, "1");

        _bookmarks.MarksOf(key).ShouldBe([M("1", 2), M("2", 5, moved: true)]);
    }

    // ------------------------------------------------------------------ order

    [Fact]
    public async Task Removing_one_bookmark_writes_at_once_and_leaves_nothing_to_undo()
    {
        string key = Key("a.md");
        await _bookmarks.ReportAsync(key, 0, [M("1", 3), M("2", 8)], Token);

        (await _bookmarks.RemoveAsync(key, "1", Token)).ShouldBeTrue();

        _bookmarks.MarksOf(key).ShouldBe([M("2", 8)]);
        _repository.SaveCount.ShouldBe(2);
        _bookmarks.CanUndoClear.ShouldBeFalse();

        (await _bookmarks.RemoveAsync(key, "1", Token)).ShouldBeFalse();
        _repository.SaveCount.ShouldBe(2);
    }

    [Fact]
    public async Task Removing_a_files_last_bookmark_takes_the_file_out_of_the_order()
    {
        string key = Key("a.md");
        await _bookmarks.ReportAsync(key, 0, [M("1", 3)], Token);

        await _bookmarks.RemoveAsync(key, "1", Token);

        _bookmarks.Sorted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Files_are_ordered_by_their_first_bookmark_and_a_file_bookmarked_again_goes_last()
    {
        string a = Key("a.md");
        string b = Key("b.md");

        await _bookmarks.ReportAsync(a, 0, [M("1", 1)], Token);
        await _bookmarks.ReportAsync(b, 0, [M("2", 1)], Token);
        _bookmarks.Sorted.Select(file => file.Key).ShouldBe([a, b]);

        await _bookmarks.ReportAsync(a, 0, [], Token);
        await _bookmarks.ReportAsync(a, 0, [M("3", 1)], Token);

        _bookmarks.Sorted.Select(file => file.Key).ShouldBe([b, a]);
    }

    // ------------------------------------------------------------------ untitled

    [Fact]
    public async Task An_untitled_documents_bookmarks_are_never_written_and_go_with_its_tab()
    {
        MarkdownDocument untitled = _workspace.CreateUntitled("one\ntwo\n");
        string key = _bookmarks.KeyFor(untitled.Path, untitled.Id);

        await _bookmarks.ReportAsync(key, 0, [M("1", 2)], Token);
        await _bookmarks.FlushAsync(Token);

        _repository.SaveCount.ShouldBe(0);
        _bookmarks.MarksOf(key).ShouldHaveSingleItem();

        _workspace.Close(untitled.Id);

        _bookmarks.MarksOf(key).ShouldBeEmpty();
    }

    // ------------------------------------------------------------------ Save As, rename, delete

    [Fact]
    public async Task Save_As_of_an_untitled_document_files_its_bookmarks_under_the_path()
    {
        MarkdownDocument untitled = _workspace.CreateUntitled("one\ntwo\n");
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(null, untitled.Id), 0, [M("1", 2)], Token);
        string path = Path.Combine(_folder.Path, "saved.md");

        (await _workspace.SaveAsAsync(untitled.Id, path, Token)).ShouldBeTrue();

        _bookmarks.MarksOf(_bookmarks.KeyFor(path, untitled.Id)).ShouldBe([M("1", 2)]);
        _bookmarks.MarksOf(BookmarkKeys.Untitled(untitled.Id)).ShouldBeEmpty();
        _repository.Saved!.Files.ShouldHaveSingleItem().Key.ShouldBe(_bookmarks.KeyFor(path, untitled.Id));
    }

    [Fact]
    public async Task Save_As_moves_the_bookmarks_and_replaces_what_the_target_had()
    {
        string v1 = _folder.Write("v1.md", "one\ntwo\n");
        string v2 = _folder.Write("v2.md", "other\n");
        MarkdownDocument document = await _workspace.OpenAsync(v1, Token);

        await _bookmarks.ReportAsync(_bookmarks.KeyFor(v1, document.Id), 0, [M("1", 2)], Token);
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(v2, document.Id), 0, [M("old", 1)], Token);

        (await _workspace.SaveAsAsync(document.Id, v2, Token)).ShouldBeTrue();

        _bookmarks.MarksOf(_bookmarks.KeyFor(v1, document.Id)).ShouldBeEmpty();
        _bookmarks.MarksOf(_bookmarks.KeyFor(v2, document.Id)).ShouldBe([M("1", 2)]);
    }

    [Fact]
    public async Task Renaming_a_file_in_Marqora_moves_its_bookmarks()
    {
        string from = _folder.Write("a.md", "# A\n");
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(from, Guid.Empty), 0, [M("1", 1)], Token);
        string to = Path.Combine(_folder.Path, "b.md");

        (await _workspace.RenameAsync(from, to, Token)).Succeeded.ShouldBeTrue();

        _bookmarks.MarksOf(_bookmarks.KeyFor(from, Guid.Empty)).ShouldBeEmpty();
        _bookmarks.MarksOf(_bookmarks.KeyFor(to, Guid.Empty)).ShouldBe([M("1", 1)]);
    }

    [Fact]
    public async Task Renaming_a_folder_moves_the_bookmarks_of_every_file_under_it()
    {
        Directory.CreateDirectory(Path.Combine(_folder.Path, "docs", "deep"));
        string one = _folder.Write(Path.Combine("docs", "one.md"), "1\n");
        string two = _folder.Write(Path.Combine("docs", "deep", "two.md"), "2\n");
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(one, Guid.Empty), 0, [M("1", 1)], Token);
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(two, Guid.Empty), 0, [M("2", 1)], Token);

        string renamed = Path.Combine(_folder.Path, "notes");
        (await _workspace.RenameAsync(Path.Combine(_folder.Path, "docs"), renamed, Token)).Succeeded.ShouldBeTrue();

        _bookmarks.MarksOf(_bookmarks.KeyFor(Path.Combine(renamed, "one.md"), Guid.Empty)).ShouldBe([M("1", 1)]);
        _bookmarks.MarksOf(_bookmarks.KeyFor(Path.Combine(renamed, "deep", "two.md"), Guid.Empty)).ShouldBe([M("2", 1)]);
        _bookmarks.Sorted.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Deleting_a_file_in_Marqora_removes_its_bookmarks()
    {
        string path = _folder.Write("a.md", "# A\n");
        await _bookmarks.ReportAsync(_bookmarks.KeyFor(path, Guid.Empty), 0, [M("1", 1)], Token);

        (await _workspace.DeleteAsync(path, Token)).Succeeded.ShouldBeTrue();

        _bookmarks.Sorted.ShouldBeEmpty();
        _repository.Saved!.Files.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------ loading

    [Fact]
    public async Task Loading_prunes_nothing_not_even_a_file_that_is_gone()
    {
        string gone = Path.Combine(_folder.Path, "gone.md");
        _repository.Stored = new StoredBookmarks(5, [new BookmarkFile(gone, 4, [M("1", 1)])]);

        await _bookmarks.LoadAsync(Token);

        _bookmarks.Sorted.ShouldHaveSingleItem().Key.ShouldBe(gone);
        _repository.SaveCount.ShouldBe(0);
    }

    [Fact]
    public async Task The_sequence_counter_carries_on_from_the_file()
    {
        _repository.Stored = new StoredBookmarks(8, [new BookmarkFile(Path.Combine(_folder.Path, "x.md"), 7, [M("1", 1)])]);
        await _bookmarks.LoadAsync(Token);

        await _bookmarks.ReportAsync(Key("a.md"), 0, [M("2", 1)], Token);

        _repository.Saved!.NextSequence.ShouldBe(9);
        _bookmarks.Sorted[^1].Sequence.ShouldBe(8);
    }

    // ------------------------------------------------------------------ clearing and undo

    [Fact]
    public async Task Undo_Clear_merges_with_what_was_bookmarked_since_and_restores_the_order()
    {
        string a = Key("a.md");
        string b = Key("b.md");
        await _bookmarks.ReportAsync(a, 0, [M("1", 1), M("2", 5)], Token);
        await _bookmarks.ReportAsync(b, 0, [M("3", 1)], Token);

        (await _bookmarks.ClearAllAsync(Token)).ShouldBe(3);
        _bookmarks.CanUndoClear.ShouldBeTrue();

        // Bookmarked again after the clear: b first this time, then a line of a that was cleared.
        await _bookmarks.ReportAsync(b, 0, [M("4", 9)], Token);
        await _bookmarks.ReportAsync(a, 0, [M("5", 5)], Token);

        await _bookmarks.UndoClearAsync(Token);

        _bookmarks.Sorted.Select(file => file.Key).ShouldBe([a, b]);
        _bookmarks.MarksOf(a).ShouldBe([M("1", 1), M("5", 5)]);
        _bookmarks.MarksOf(b).ShouldBe([M("3", 1), M("4", 9)]);
        _bookmarks.CanUndoClear.ShouldBeFalse();
    }

    [Fact]
    public async Task A_clear_that_finds_nothing_keeps_the_last_ones_undo()
    {
        string a = Key("a.md");
        await _bookmarks.ReportAsync(a, 0, [M("1", 1)], Token);
        await _bookmarks.ClearFileAsync(a, Token);

        (await _bookmarks.ClearFileAsync(Key("b.md"), Token)).ShouldBe(0);

        _bookmarks.CanUndoClear.ShouldBeTrue();
        await _bookmarks.UndoClearAsync(Token);
        _bookmarks.MarksOf(a).ShouldBe([M("1", 1)]);
    }

    [Fact]
    public async Task Ending_the_undo_leaves_nothing_to_put_back()
    {
        string a = Key("a.md");
        await _bookmarks.ReportAsync(a, 0, [M("1", 1)], Token);
        await _bookmarks.ClearFileAsync(a, Token);

        _bookmarks.EndUndoClear();

        _bookmarks.CanUndoClear.ShouldBeFalse();
        (await _bookmarks.UndoClearAsync(Token)).ShouldBeEmpty();
        _bookmarks.MarksOf(a).ShouldBeEmpty();
    }

    [Fact]
    public async Task Removing_one_bookmark_after_a_clear_ends_its_undo()
    {
        string a = Key("a.md");
        string b = Key("b.md");
        await _bookmarks.ReportAsync(a, 0, [M("1", 1)], Token);
        await _bookmarks.ReportAsync(b, 0, [M("2", 1), M("3", 4)], Token);
        await _bookmarks.ClearFileAsync(a, Token);

        (await _bookmarks.RemoveAsync(b, "2", Token)).ShouldBeTrue();

        _bookmarks.CanUndoClear.ShouldBeFalse();
    }

    [Fact]
    public async Task Removing_a_bookmark_that_is_not_there_keeps_the_undo()
    {
        string a = Key("a.md");
        await _bookmarks.ReportAsync(a, 0, [M("1", 1)], Token);
        await _bookmarks.ClearFileAsync(a, Token);

        (await _bookmarks.RemoveAsync(a, "1", Token)).ShouldBeFalse();

        _bookmarks.CanUndoClear.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ missing files

    [Fact]
    public async Task Remove_Missing_clears_files_that_are_gone_and_keeps_those_out_of_reach()
    {
        string present = Key("here.md");
        string gone = Path.Combine(_folder.Path, "gone.md");
        string away = OnMissingDrive("away.md");

        _repository.Stored = new StoredBookmarks(4,
        [
            new BookmarkFile(present, 1, [M("1", 1)]),
            new BookmarkFile(gone, 2, [M("2", 1)]),
            new BookmarkFile(away, 3, [M("3", 1)]),
        ]);
        await _bookmarks.LoadAsync(Token);

        await _bookmarks.RefreshPresenceAsync(Token);

        _bookmarks.PresenceOf(present).ShouldBe(FilePresence.Present);
        _bookmarks.PresenceOf(gone).ShouldBe(FilePresence.NotFound);
        _bookmarks.PresenceOf(away).ShouldBe(FilePresence.NotReachable);

        (await _bookmarks.RemoveMissingAsync(Token)).ShouldBe(1);
        _bookmarks.Sorted.Select(file => file.Key).ShouldBe([present, away]);
    }

    [Fact]
    public void A_file_on_a_drive_that_is_not_there_is_not_reachable_rather_than_gone() =>
        DocumentPathKeys.Classify(OnMissingDrive("notes.md")).ShouldBe(FilePresence.NotReachable);

    // ------------------------------------------------------------------ the preference

    [Fact]
    public async Task Turning_the_preference_off_deletes_the_file_and_writes_nothing_more()
    {
        string key = Key("a.md");
        await _bookmarks.ReportAsync(key, 0, [M("1", 1)], Token);
        int writes = _repository.SaveCount;

        await _bookmarks.SetKeepingAsync(false, Token);
        await _bookmarks.ReportAsync(key, 0, [M("1", 1), M("2", 2)], Token);
        await _bookmarks.FlushAsync(Token);

        _repository.DeleteCount.ShouldBe(1);
        _repository.SaveCount.ShouldBe(writes);
        _bookmarks.MarksOf(key).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Turning_the_preference_back_on_writes_the_set_at_once()
    {
        string key = Key("a.md");
        await _bookmarks.SetKeepingAsync(false, Token);
        await _bookmarks.ReportAsync(key, 0, [M("1", 1)], Token);

        await _bookmarks.SetKeepingAsync(true, Token);

        _repository.SaveCount.ShouldBe(1);
        _repository.Saved!.Files.ShouldHaveSingleItem().Key.ShouldBe(key);
    }

    /// <summary>A path on the first drive letter, from Z down, that this machine does not have.</summary>
    private static string OnMissingDrive(string name)
    {
        for (char letter = 'Z'; letter >= 'D'; letter--)
        {
            string root = $"{letter}:\\";

            if (!Directory.Exists(root))
            {
                return Path.Combine(root, "marqora-tests", name);
            }
        }

        Assert.Skip("Every drive letter from D to Z is in use.");
        return string.Empty;
    }
}
