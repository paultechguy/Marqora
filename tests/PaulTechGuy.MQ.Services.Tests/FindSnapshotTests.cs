// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Services.Tests;

public sealed class FindSnapshotTests
{
    private const string Root = @"C:\notes";
    private const string A = @"C:\notes\sub\a.md";
    private const string B = @"C:\notes\b.md";

    private static readonly FileStamp Read = new(DateTimeOffset.UnixEpoch, 10);
    private static readonly FileStamp Later = new(DateTimeOffset.UnixEpoch.AddDays(1), 10);

    // --------------------------------------------------------------- the tabs

    [Fact]
    public void Tabs_an_edit_makes_the_results_stale()
    {
        MarkdownDocument tab = Tab(A, "foo");
        FindSnapshot snapshot = OfTabs(tab);

        snapshot.Note(Event(WorkspaceChange.Edited, tab.WithText("foo!"))).IsStale.ShouldBeTrue();
    }

    [Fact]
    public void Tabs_an_event_that_kept_the_text_does_not()
    {
        MarkdownDocument tab = Tab(A, "foo");
        FindSnapshot snapshot = OfTabs(tab);

        snapshot.Note(Event(WorkspaceChange.Edited, tab with { IsPinned = true })).IsStale.ShouldBeFalse();
        snapshot.Note(Event(WorkspaceChange.Saved, tab)).ShouldBe(FindNote.Nothing);
        snapshot.Note(Event(WorkspaceChange.Renamed, tab with { Path = B })).ShouldBe(FindNote.Nothing);
        snapshot.Note(Event(WorkspaceChange.Opened, Tab(B, "foo"))).ShouldBe(FindNote.Nothing);
    }

    [Fact]
    public void Tabs_a_closed_one_is_gone_and_no_longer_offered_for_replacing()
    {
        MarkdownDocument tab = Tab(A, "foo");
        FindSnapshot snapshot = OfTabs(tab);
        snapshot.TextOf(tab.Id).ShouldBeSameAs(tab.Text);

        FindNote note = snapshot.Note(Closed(tab));

        note.IsStale.ShouldBeTrue();
        note.Rows.ShouldBe([tab.Id]);
        snapshot.StateOf(tab.Id)!.IsGone.ShouldBeTrue();
        snapshot.StateOf(tab.Id)!.Name.ShouldBe("a.md");
        snapshot.TextOf(tab.Id).ShouldBeNull();
    }

    [Fact]
    public void Tabs_replace_all_keeps_the_text_that_was_searched_after_an_edit()
    {
        MarkdownDocument tab = Tab(A, "foo");
        FindSnapshot snapshot = OfTabs(tab);
        snapshot.Note(Event(WorkspaceChange.Edited, tab.WithText("foo!")));

        snapshot.TextOf(tab.Id).ShouldBeSameAs(tab.Text);
    }

    // -------------------------------------------------------------- a folder

    [Fact]
    public void Opening_a_file_that_has_not_changed_marks_it_open_and_nothing_more()
    {
        (FindSnapshot snapshot, Guid row) = OfClosed("foo");
        MarkdownDocument tab = Tab(A, "foo", Read);

        FindNote note = snapshot.Note(Event(WorkspaceChange.Opened, tab));

        note.IsStale.ShouldBeFalse();
        note.Rows.ShouldBe([row]);
        snapshot.StateOf(row).ShouldBe(new FindRowState("a.md", A, "sub", tab.Id, false));

        // And from here on it is followed like any other tab.
        snapshot.Note(Event(WorkspaceChange.Edited, tab.WithText("x"))).IsStale.ShouldBeTrue();
    }

    [Fact]
    public void Opening_a_file_changed_on_disk_is_stale_only_if_a_match_moved()
    {
        (FindSnapshot moved, _) = OfClosed("foo");
        moved.Note(Event(WorkspaceChange.Opened, Tab(A, "new line\nfoo", Later))).IsStale.ShouldBeTrue();

        (FindSnapshot touched, _) = OfClosed("foo");
        touched.Note(Event(WorkspaceChange.Opened, Tab(A, "foo", Later))).IsStale.ShouldBeFalse();

        (FindSnapshot added, _) = OfClosed("foo");
        added.Note(Event(WorkspaceChange.Opened, Tab(A, "foo\r\nmore", Later))).IsStale.ShouldBeFalse();

        (FindSnapshot emptied, _) = OfClosed("foo");
        emptied.Note(Event(WorkspaceChange.Opened, Tab(A, "", Later))).IsStale.ShouldBeTrue();
    }

    [Fact]
    public void Closing_a_file_leaves_its_rows_working()
    {
        MarkdownDocument tab = Tab(A, "foo", Read);
        FindSnapshot snapshot = OfFolder(tab);

        FindNote note = snapshot.Note(Closed(tab));

        note.IsStale.ShouldBeFalse();
        snapshot.StateOf(tab.Id).ShouldBe(new FindRowState("a.md", A, "sub", null, false));

        // Opened again it has a new id, and the same rows.
        MarkdownDocument again = Tab(A, "foo", Read);
        snapshot.Note(Event(WorkspaceChange.Opened, again)).IsStale.ShouldBeFalse();
        snapshot.StateOf(tab.Id)!.DocumentId.ShouldBe(again.Id);
    }

    [Fact]
    public void Closing_without_saving_what_was_searched_is_stale()
    {
        MarkdownDocument tab = Tab(A, "saved", Read).WithText("foo");

        OfFolder(tab).Note(Closed(tab)).IsStale.ShouldBeTrue();
    }

    [Fact]
    public void Closing_after_saving_what_was_searched_is_not()
    {
        MarkdownDocument tab = Tab(A, "saved", Read).WithText("foo");
        FindSnapshot snapshot = OfFolder(tab);

        snapshot.Note(Event(WorkspaceChange.Saved, tab with { SavedText = tab.Text })).ShouldBe(FindNote.Nothing);
        snapshot.Note(Closed(tab)).IsStale.ShouldBeFalse();
    }

    [Fact]
    public void Save_as_leaves_the_rows_with_the_file_that_was_searched()
    {
        MarkdownDocument tab = Tab(A, "foo", Read);
        FindSnapshot snapshot = OfFolder(tab);

        FindNote note = snapshot.Note(Event(WorkspaceChange.Saved, tab with { Path = @"C:\other\c.md" }));

        note.IsStale.ShouldBeFalse();
        snapshot.StateOf(tab.Id)!.Path.ShouldBe(A);
        snapshot.StateOf(tab.Id)!.DocumentId.ShouldBeNull();
    }

    [Fact]
    public void Save_as_of_unsaved_text_is_stale()
    {
        MarkdownDocument tab = Tab(A, "saved", Read).WithText("foo");

        OfFolder(tab).Note(Event(WorkspaceChange.Saved, tab with { Path = B, SavedText = "foo" }))
            .IsStale.ShouldBeTrue();
    }

    [Fact]
    public void Save_as_over_a_searched_file_takes_its_rows()
    {
        (FindSnapshot snapshot, Guid row) = OfClosed("foo");
        MarkdownDocument other = Tab(A, "something else", Later);

        FindNote note = snapshot.Note(Event(WorkspaceChange.Saved, other));

        note.IsStale.ShouldBeTrue();
        snapshot.StateOf(row)!.DocumentId.ShouldBe(other.Id);
    }

    [Fact]
    public void A_renamed_file_keeps_its_rows_under_the_new_name()
    {
        MarkdownDocument tab = Tab(A, "foo", Read);
        FindSnapshot snapshot = OfFolder(tab);

        FindNote note = snapshot.Note(Event(WorkspaceChange.Renamed, tab with { Path = B }));

        note.IsStale.ShouldBeFalse();
        note.Rows.ShouldBe([tab.Id]);
        snapshot.StateOf(tab.Id).ShouldBe(new FindRowState("b.md", B, "", tab.Id, false));
    }

    // ------------------------------------------------------ during the search

    [Fact]
    public void What_happened_during_the_search_is_caught_up_with()
    {
        (FindSnapshot opened, Guid row) = OfClosed("foo");
        MarkdownDocument now = Tab(A, "foo", Read);
        opened.Reconcile([now]).ShouldBeFalse();
        opened.StateOf(row)!.DocumentId.ShouldBe(now.Id);

        MarkdownDocument tab = Tab(A, "foo", Read);
        OfFolder(tab).Reconcile([tab]).ShouldBeFalse();
        OfFolder(tab).Reconcile([tab.WithText("bar")]).ShouldBeTrue();

        FindSnapshot closed = OfFolder(tab);
        closed.Reconcile([]).ShouldBeFalse();
        closed.StateOf(tab.Id)!.DocumentId.ShouldBeNull();

        OfTabs(tab).Reconcile([]).ShouldBeTrue();
    }

    [Fact]
    public void An_opening_heard_of_twice_counts_once()
    {
        (FindSnapshot snapshot, _) = OfClosed("foo");
        MarkdownDocument tab = Tab(A, "foo", Read);
        snapshot.Reconcile([tab]);

        snapshot.Note(Event(WorkspaceChange.Opened, tab)).ShouldBe(FindNote.Nothing);
    }

    // ---------------------------------------------------------------- helpers

    private static FindSnapshot OfTabs(MarkdownDocument tab) =>
        new(null, [new SearchedDocument(tab.Id, tab.Path, tab, null)], Matches(tab.Id, tab.Text));

    private static FindSnapshot OfFolder(MarkdownDocument tab) =>
        new(Root, [new SearchedDocument(tab.Id, tab.Path, tab, null)], Matches(tab.Id, tab.Text));

    private static (FindSnapshot Snapshot, Guid Row) OfClosed(string text)
    {
        var row = Guid.NewGuid();

        return (new FindSnapshot(Root, [new SearchedDocument(row, A, null, Read)], Matches(row, text)), row);
    }

    private static FindDocumentMatches[] Matches(Guid id, string line) =>
        [new FindDocumentMatches(id, "a.md", A, [new FindMatch(0, 0, line.Length, line)])];

    private static MarkdownDocument Tab(string path, string text, FileStamp? stamp = null) => new()
    {
        Id = Guid.NewGuid(),
        Path = path,
        Text = text,
        SavedText = text,
        LoadedUtc = DateTimeOffset.UnixEpoch,
        Stamp = stamp,
    };

    private static WorkspaceChangedEventArgs Event(WorkspaceChange change, MarkdownDocument document) =>
        new(change, document, document.Id);

    /// <summary>As the workspace raises it: the id, and no document.</summary>
    private static WorkspaceChangedEventArgs Closed(MarkdownDocument document) =>
        new(WorkspaceChange.Closed, null, document.Id);
}
