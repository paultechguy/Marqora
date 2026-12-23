// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

/// <summary>When Git is asked, and when it is left alone.</summary>
public sealed class GitStatusServiceTests : IDisposable
{
    private readonly ManualTime _time = new();
    private readonly FakeReader _reader = new();
    private readonly GitStatusService _service;

    public GitStatusServiceTests()
    {
        _service = new GitStatusService(_reader, _time);
        _service.SetEnabled(true);
    }

    [Fact]
    public void A_new_root_is_asked_about_at_once()
    {
        int changes = 0;
        _service.SetRoot(@"C:\repo", false);
        _service.Changed += (_, _) => changes++;
        _reader.Next[@"C:\repo\a.md"] = GitFileState.Modified;

        _time.Advance(TimeSpan.Zero);

        _reader.Asked.ShouldBe([@"C:\repo"]);
        _service.RootMarks!.StateOf(@"C:\repo\a.md").ShouldBe(GitFileState.Modified);
        changes.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Off_means_Git_is_not_run_and_nothing_is_remembered()
    {
        Settled(@"C:\repo", @"C:\repo\a.md");
        _service.SetEnabled(false);

        _service.FileWritten();
        _service.Refresh();
        _service.SetDocument(@"C:\other\b.md");
        _time.Advance(TimeSpan.FromMinutes(1));

        _reader.Asked.ShouldBeEmpty();
        _service.RootMarks.ShouldBeNull();
        _service.DocumentState.ShouldBe(GitFileState.None);
    }

    [Fact]
    public void Runs_are_spaced_but_a_save_does_not_wait()
    {
        Settled(@"C:\repo");

        _service.FolderChanged();
        _service.FolderChanged();
        _time.Advance(TimeSpan.FromSeconds(1));
        _reader.Asked.ShouldBeEmpty();

        _time.Advance(TimeSpan.FromSeconds(1));
        _reader.Asked.ShouldBe([@"C:\repo"]);

        _service.FileWritten();
        _time.Advance(TimeSpan.Zero);
        _reader.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public void Requests_during_a_run_make_one_more()
    {
        Settled(@"C:\repo");
        _reader.Hold = new TaskCompletionSource();
        _service.FileWritten();
        _time.Advance(TimeSpan.Zero);

        _service.FileWritten();
        _service.FileWritten();
        _time.Advance(TimeSpan.Zero);
        _reader.Asked.Count.ShouldBe(1);

        TaskCompletionSource hold = _reader.Hold;
        _reader.Hold = null;
        hold.SetResult();
        _time.Advance(TimeSpan.Zero);

        _reader.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public void An_answer_about_the_folder_before_is_dropped()
    {
        _reader.Hold = new TaskCompletionSource();
        _service.SetRoot(@"C:\old", false);
        _time.Advance(TimeSpan.Zero);
        TaskCompletionSource hold = _reader.Hold;
        _reader.Hold = null;

        _service.SetRoot(@"C:\new", false);
        _time.Advance(TimeSpan.Zero);
        hold.SetResult();

        _service.RootMarks!.Root.ShouldBe(@"C:\new");
    }

    [Fact]
    public void A_document_below_the_root_is_answered_by_the_root()
    {
        _reader.Next[@"C:\repo\a.md"] = GitFileState.Modified;
        Settled(@"C:\repo");

        _service.SetDocument(@"C:\repo\a.md");
        _time.Advance(TimeSpan.Zero);

        _reader.Asked.ShouldBeEmpty();
        _service.DocumentState.ShouldBe(GitFileState.Modified);
    }

    [Theory]
    [InlineData(@"C:\elsewhere\b.md")]
    [InlineData(@"C:\repo\notes.txt")]
    [InlineData(@"C:\repo\.hidden\b.md")]
    public void A_document_the_root_cannot_answer_for_is_asked_about_alone(string file)
    {
        Settled(@"C:\repo");
        _reader.Next[file] = GitFileState.New;

        _service.SetDocument(file);
        _time.Advance(TimeSpan.Zero);

        _reader.Asked.ShouldBe([file]);
        _service.DocumentState.ShouldBe(GitFileState.New);
        _service.KnownStateOf(file).ShouldBe(GitFileState.New);
    }

    [Fact]
    public void A_document_in_a_repository_below_the_root_is_asked_about_alone()
    {
        using var temp = new TempFolder();
        temp.Folder("inner/.git");
        string file = temp.File("inner/a.md");
        Settled(temp.Path);

        _service.SetDocument(file);
        _time.Advance(TimeSpan.Zero);

        _reader.Asked.ShouldBe([file]);
    }

    [Fact]
    public void The_start_screen_clears_the_document()
    {
        _reader.Next[@"C:\elsewhere\b.md"] = GitFileState.New;
        Settled(null, @"C:\elsewhere\b.md");
        _service.DocumentState.ShouldBe(GitFileState.New);

        _service.SetDocument(null);

        _service.DocumentState.ShouldBe(GitFileState.None);
    }

    [Fact]
    public void A_switched_off_panel_leaves_only_the_document_to_ask_about()
    {
        Settled(@"C:\repo", @"C:\repo\a.md");

        _service.SetPanelShown(false);
        _time.Advance(TimeSpan.Zero);
        _service.FileWritten();
        _time.Advance(TimeSpan.Zero);

        _reader.Asked.ShouldBe([@"C:\repo\a.md", @"C:\repo\a.md"]);
        _service.RootMarks.ShouldBeNull();
    }

    [Fact]
    public void In_the_background_new_files_wait_for_the_return()
    {
        Settled(@"C:\repo");
        _time.Advance(TimeSpan.FromMinutes(1));
        _service.SetWindowActive(false);

        _service.FolderChanged();
        _time.Advance(TimeSpan.FromMinutes(1));
        _reader.Asked.ShouldBeEmpty();

        _service.SetWindowActive(true);
        _time.Advance(TimeSpan.Zero);
        _reader.Asked.ShouldBe([@"C:\repo"]);
    }

    [Fact]
    public void Two_timeouts_running_earn_a_rest_that_ends_by_itself_or_by_asking()
    {
        Settled(@"C:\repo");
        _reader.Unread = GitUnread.TimedOut;
        SaveAndSettle();
        SaveAndSettle();
        _reader.Asked.Count.ShouldBe(2);

        SaveAndSettle();
        _reader.Asked.Count.ShouldBe(2);

        _service.Refresh();
        _time.Advance(TimeSpan.Zero);
        _reader.Asked.Count.ShouldBe(3);

        SaveAndSettle();
        SaveAndSettle();
        _reader.Asked.Count.ShouldBe(4);
        _time.Advance(GitStatusService.Rest);
        SaveAndSettle();
        _reader.Asked.Count.ShouldBe(5);
    }

    [Fact]
    public void A_rename_keeps_the_letter_until_Git_has_been_asked()
    {
        _reader.Next[@"C:\repo\a.md"] = GitFileState.Modified;
        Settled(@"C:\repo");

        _service.Renamed(@"C:\repo\a.md", @"C:\repo\b.md");

        _service.RootMarks!.StateOf(@"C:\repo\b.md").ShouldBe(GitFileState.Modified);
    }

    /// <summary>With the real reader, watcher and clock: a commit made elsewhere clears the mark by itself.</summary>
    [Fact]
    public async Task A_commit_in_a_terminal_is_noticed_even_in_the_background()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.Commit();
        repo.File("a.md", "changed\n");
        using var service = new GitStatusService(new GitStatusReader());
        service.SetEnabled(true);
        service.SetRoot(repo.Top, false);
        await UntilAsync(() => service.RootMarks?.StateOf(repo.Full("a.md")) == GitFileState.Modified);
        service.SetWindowActive(false);

        // A hook that takes its time after the index is written, which is what a plain watch misses.
        await File.WriteAllTextAsync(
            Path.Combine(repo.Top, ".git", "hooks", "commit-msg"), "#!/bin/sh\nsleep 2\n", TestContext.Current.CancellationToken);
        repo.Commit();

        await UntilAsync(() => service.RootMarks?.StateOf(repo.Full("a.md")) == GitFileState.None);
    }

    public void Dispose() => _service.Dispose();

    private void Settled(string? root, string? document = null)
    {
        _service.SetRoot(root, false);
        _service.SetDocument(document);
        _time.Advance(TimeSpan.Zero);
        _reader.Asked.Clear();
    }

    private void SaveAndSettle()
    {
        _service.FileWritten();
        _time.Advance(TimeSpan.Zero);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 150 && !done(); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        done().ShouldBeTrue();
    }

    private sealed class FakeReader : IGitStatusReader
    {
        public List<string> Asked { get; } = [];

        public Dictionary<string, GitFileState> Next { get; } = new(StringComparer.OrdinalIgnoreCase);

        public GitUnread Unread { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public Task<GitSnapshot> ReadFolderAsync(string folder, bool showAllFiles, CancellationToken cancellationToken) =>
            AnswerAsync(folder, folder);

        public Task<GitSnapshot> ReadFileAsync(string file, CancellationToken cancellationToken) =>
            AnswerAsync(file, Path.GetDirectoryName(file)!);

        private async Task<GitSnapshot> AnswerAsync(string asked, string root)
        {
            Asked.Add(asked);

            if (Hold is { } hold)
            {
                await hold.Task.ConfigureAwait(false);
            }

            return new GitSnapshot(
                root,
                Next.Where(p => FolderPaths.IsUnder(p.Key, root)).ToDictionary(p => Path.GetRelativePath(root, p.Key), p => p.Value),
                null,
                Unread);
        }
    }

    /// <summary>A clock that moves when told, and runs what has fallen due as it does.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);

            return timer;
        }

        public void Advance(TimeSpan by)
        {
            DateTimeOffset end = _now + by;

            while (_timers.Where(t => t.Due <= end).MinBy(t => t.Due) is { } next)
            {
                _now = next.Due!.Value > _now ? next.Due.Value : _now;
                next.Fire();
            }

            _now = end;
        }

        private sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;

                return true;
            }

            public void Fire()
            {
                Due = null;
                callback(state);
            }

            public void Dispose() => Due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();

                return ValueTask.CompletedTask;
            }
        }
    }
}
