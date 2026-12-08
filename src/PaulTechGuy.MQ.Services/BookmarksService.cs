// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Repositories;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Services;

/// <summary>
/// The bookmarks, held by file and written out as they change (docs/Bookmarks-Plan.md, D1-D3,
/// D8, D10-D12, D15).
///
/// Shaped like <see cref="DocumentPinsService"/> - path keys from <see cref="DocumentPathKeys"/>,
/// renames and deletes through <see cref="PathKeyMoves"/>, the lock never held across an await -
/// with two differences. Bookmarks move as lines are typed above them, so a report that only moves
/// them is written on a one-second delay, as <see cref="SettingsService"/> writes; adding, removing
/// or clearing one is written at once. And nothing is pruned on load: a file that cannot be found
/// may only be away for now, so it keeps its bookmarks until somebody removes them.
///
/// Writes go one at a time, and each takes its snapshot of the set only once it holds the turn, so
/// a slower write can never land an older set over a newer one.
/// </summary>
public sealed class BookmarksService(IBookmarksRepository repository, ILogger<BookmarksService> logger)
    : IBookmarks, IAsyncDisposable
{
    private static readonly TimeSpan WriteDelay = TimeSpan.FromSeconds(1);

    /// <summary>How long a drive's or share's answer is trusted before it is asked again (D11).</summary>
    private const long VolumeAnswerLifeMs = 30_000;

    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>One file's bookmarks, earliest made first, and its place in the order.</summary>
    private sealed record Entry(long Sequence, IReadOnlyList<Bookmark> Marks);

    private readonly Dictionary<string, Entry> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The last generation seen per key (D2). Kept apart from the entries because a file whose last
    /// bookmark went can still be sent a stale report, which must still be refused.
    /// </summary>
    private readonly Dictionary<string, int> _generations = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, FilePresence> _presence = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _volumesSync = new();
    private readonly Dictionary<string, (bool Answers, long AskedAt)> _volumes = new(StringComparer.OrdinalIgnoreCase);

    private long _nextSequence = 1;
    private bool _dirty;
    private bool _keeping = true;
    private CancellationTokenSource? _pendingWrite;

    /// <summary>What the last clear took, for Undo Clear (D15). One level, held until the next clear.</summary>
    private List<BookmarkFile>? _cleared;

    public event EventHandler? Changed;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            // Turned off, there is nothing to read: the file was deleted when it was turned off.
            if (!_keeping)
            {
                return;
            }
        }

        StoredBookmarks stored = await repository.LoadAsync(cancellationToken).ConfigureAwait(false);

        lock (_sync)
        {
            _files.Clear();

            foreach (BookmarkFile file in stored.Files)
            {
                _files[file.Key] = new Entry(file.Sequence, file.Marks);
            }

            _nextSequence = stored.NextSequence;
            _dirty = false;
        }

        logger.LogInformation("Loaded bookmarks for {Count} file(s).", stored.Files.Count);
        RaiseChanged();
    }

    public IReadOnlyList<BookmarkFile> Sorted
    {
        get
        {
            lock (_sync)
            {
                return BookmarkOrder.Sorted(Files());
            }
        }
    }

    public string KeyFor(string? path, Guid documentId) =>
        string.IsNullOrWhiteSpace(path) ? BookmarkKeys.Untitled(documentId) : DocumentPathKeys.Normalize(path);

    public IReadOnlyList<Bookmark> MarksOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_sync)
        {
            return _files.TryGetValue(key, out Entry? entry) ? entry.Marks : [];
        }
    }

    public async Task<bool> ReportAsync(
        string key,
        int generation,
        IReadOnlyList<Bookmark> marks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(marks);

        bool addedOrRemoved;

        lock (_sync)
        {
            if (_generations.TryGetValue(key, out int seen) && generation < seen)
            {
                logger.LogDebug("Ignored a bookmark report for generation {Generation}; {Seen} is current.", generation, seen);
                return false;
            }

            _generations[key] = generation;

            IReadOnlyList<Bookmark> before = _files.TryGetValue(key, out Entry? entry) ? entry.Marks : [];
            Dictionary<string, Bookmark> byId = before.ToDictionary(mark => mark.Id, StringComparer.Ordinal);

            // The source pane does not know which bookmarks are on a guess. One stays marked as
            // long as its line's text is what it was; editing the line is the user settling it.
            List<Bookmark> after =
            [
                .. marks.Select(Cut).Select(mark => mark with
                {
                    Moved = byId.TryGetValue(mark.Id, out Bookmark? old) && old.Moved && Bookmark.Matches(mark.Text, old.Text),
                }),
            ];

            if (before.SequenceEqual(after))
            {
                return true;
            }

            addedOrRemoved = before.Count != after.Count || after.Any(mark => !byId.ContainsKey(mark.Id));
            SetMarks(key, after);
        }

        RaiseChanged();

        if (addedOrRemoved)
        {
            await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            ScheduleWrite();
        }

        return true;
    }

    public void Place(string key, int generation, IReadOnlyList<Bookmark> marks)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(marks);

        lock (_sync)
        {
            _generations[key] = _generations.TryGetValue(key, out int seen) ? Math.Max(seen, generation) : generation;
            SetMarks(key, [.. marks.Select(Cut)]);
        }

        RaiseChanged();
        ScheduleWrite();
    }

    public void RestartGenerations(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_sync)
        {
            _generations.Remove(key);
        }
    }

    public void Arrived(string key, string id)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(id);

        lock (_sync)
        {
            if (!_files.TryGetValue(key, out Entry? entry)
                || !entry.Marks.Any(mark => mark.Id == id && mark.Moved))
            {
                return;
            }

            SetMarks(key, [.. entry.Marks.Select(mark => mark.Id == id ? mark with { Moved = false } : mark)]);
        }

        RaiseChanged();
        ScheduleWrite();
    }

    public async Task<bool> RemoveAsync(string key, string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(id);

        lock (_sync)
        {
            if (!_files.TryGetValue(key, out Entry? entry) || !entry.Marks.Any(mark => mark.Id == id))
            {
                return false;
            }

            SetMarks(key, [.. entry.Marks.Where(mark => mark.Id != id)]);
            _cleared = null;
        }

        RaiseChanged();
        await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<int> ClearFileAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return ClearWhereAsync(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase), cancellationToken);
    }

    public Task<int> ClearAllAsync(CancellationToken cancellationToken = default) =>
        ClearWhereAsync(_ => true, cancellationToken);

    public Task<int> RemoveMissingAsync(CancellationToken cancellationToken = default) =>
        ClearWhereAsync(key => PresenceOfCore(key) == FilePresence.NotFound, cancellationToken);

    public bool CanUndoClear
    {
        get
        {
            lock (_sync)
            {
                return _cleared is not null;
            }
        }
    }

    public async Task<IReadOnlyList<BookmarkFile>> UndoClearAsync(CancellationToken cancellationToken = default)
    {
        var restored = new List<BookmarkFile>();

        lock (_sync)
        {
            if (_cleared is null)
            {
                return [];
            }

            foreach (BookmarkFile file in _cleared)
            {
                if (!_files.TryGetValue(file.Key, out Entry? now))
                {
                    _files[file.Key] = new Entry(file.Sequence, file.Marks);
                }
                else
                {
                    // Merged, never overwritten: what was bookmarked since the clear stays. A
                    // restored bookmark on a line bookmarked since is the one left out - that line
                    // is bookmarked either way, and the newer one is the one the source pane holds.
                    HashSet<int> lines = [.. now.Marks.Select(mark => mark.Line)];
                    HashSet<string> ids = [.. now.Marks.Select(mark => mark.Id)];

                    List<Bookmark> merged =
                    [
                        .. file.Marks.Where(mark => !lines.Contains(mark.Line) && !ids.Contains(mark.Id)),
                        .. now.Marks,
                    ];

                    _files[file.Key] = new Entry(Math.Min(now.Sequence, file.Sequence), merged);
                }

                restored.Add(new BookmarkFile(file.Key, _files[file.Key].Sequence, _files[file.Key].Marks));
                MarkDirty(file.Key);
            }

            _cleared = null;
        }

        RaiseChanged();
        await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        return restored;
    }

    public void EndUndoClear()
    {
        lock (_sync)
        {
            _cleared = null;
        }
    }

    public void Forget(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        bool changed;

        lock (_sync)
        {
            changed = _files.Remove(key);
            _generations.Remove(key);
            _presence.Remove(key);
            _cleared?.RemoveAll(file => string.Equals(file.Key, key, StringComparison.OrdinalIgnoreCase));
            MarkDirty(key);
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    public async Task SaveAsAsync(string fromKey, string toPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fromKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(toPath);

        string toKey = DocumentPathKeys.Normalize(toPath);

        if (string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            // The path being saved over loses what it had: those lines belong to text that is
            // no longer there. Then the document's own bookmarks go with it, as its pin does.
            _files.Remove(toKey);
            _presence.Remove(toKey);
            MoveKey(fromKey, toKey);
            MarkDirty(toKey);
        }

        RaiseChanged();
        await WriteNowAsync(cancellationToken).ConfigureAwait(false);
    }

    public PreparedMove PrepareMove(string from)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);

        List<string> keys;

        lock (_sync)
        {
            keys = [.. _files.Keys.Where(key => !BookmarkKeys.IsUntitled(key))];
        }

        return PathKeyMoves.Prepare(from, keys);
    }

    public async Task CompleteMoveAsync(PreparedMove prepared, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        List<(string From, string To)> moves = [.. PathKeyMoves.Destinations(prepared, destination)];
        bool changed = false;

        lock (_sync)
        {
            foreach ((string from, string to) in moves)
            {
                if (_files.ContainsKey(from))
                {
                    MoveKey(from, to);
                    MarkDirty(to);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RaiseChanged();
            await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RemoveUnderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Predicate<string> under = PathKeyMoves.Under(path);
        bool changed = false;

        lock (_sync)
        {
            foreach (string key in _files.Keys.Where(key => !BookmarkKeys.IsUntitled(key) && under(key)).ToList())
            {
                _files.Remove(key);
                _presence.Remove(key);
                MarkDirty(key);
                changed = true;
            }
        }

        if (changed)
        {
            RaiseChanged();
            await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public FilePresence PresenceOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_sync)
        {
            return PresenceOfCore(key);
        }
    }

    public async Task RefreshPresenceAsync(CancellationToken cancellationToken = default)
    {
        List<string> keys;

        lock (_sync)
        {
            keys = [.. _files.Keys.Where(key => !BookmarkKeys.IsUntitled(key))];
        }

        Dictionary<string, FilePresence> found = await Task
            .Run(() => keys.ToDictionary(key => key, key => DocumentPathKeys.Classify(key, VolumeAnswers)), cancellationToken)
            .ConfigureAwait(false);

        bool changed = false;

        lock (_sync)
        {
            foreach ((string key, FilePresence presence) in found)
            {
                if (_files.ContainsKey(key) && PresenceOfCore(key) != presence)
                {
                    _presence[key] = presence;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    public async Task SetKeepingAsync(bool keep, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_keeping == keep)
            {
                return;
            }

            _keeping = keep;
            CancelPendingWrite();
            _dirty = keep;
        }

        if (keep)
        {
            await WriteNowAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // Taken in turn with the writes, so one already under way cannot land after the delete.
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await repository.DeleteAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Bookmarks are no longer kept between sessions; the file was deleted.");
        }
        finally
        {
            _writing.Release();
        }
    }

    public Task FlushAsync(CancellationToken cancellationToken = default) => WriteNowAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await FlushAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_sync)
        {
            CancelPendingWrite();
        }

        _writing.Dispose();
    }

    // ------------------------------------------------------------------ inside the lock

    private IEnumerable<BookmarkFile> Files() =>
        _files.Select(pair => new BookmarkFile(pair.Key, pair.Value.Sequence, pair.Value.Marks));

    /// <summary>
    /// The text kept as the source pane keeps it. The relocator hands back whole lines, and a long
    /// one kept whole would never match the cut text the next report carries.
    /// </summary>
    private static Bookmark Cut(Bookmark mark) => mark with { Text = Bookmark.Cut(mark.Text) };

    /// <summary>
    /// Replaces a file's bookmarks. A file's first bookmark gives it the next sequence number, and
    /// losing its last takes the entry and the number away (D8).
    /// </summary>
    private void SetMarks(string key, List<Bookmark> marks)
    {
        if (marks.Count == 0)
        {
            _files.Remove(key);
        }
        else if (_files.TryGetValue(key, out Entry? entry))
        {
            _files[key] = entry with { Marks = marks };
        }
        else
        {
            _files[key] = new Entry(_nextSequence++, marks);
        }

        MarkDirty(key);
    }

    private void MoveKey(string from, string to)
    {
        if (_files.Remove(from, out Entry? entry))
        {
            _files[to] = entry;
        }

        if (_generations.Remove(from, out int generation))
        {
            _generations[to] = generation;
        }

        _presence.Remove(from);

        if (_cleared is not null)
        {
            _cleared = [.. _cleared.Select(file => string.Equals(file.Key, from, StringComparison.OrdinalIgnoreCase) ? file with { Key = to } : file)];
        }
    }

    /// <summary>Untitled documents are never written, so changing only them leaves the file as it is.</summary>
    private void MarkDirty(string key)
    {
        if (!BookmarkKeys.IsUntitled(key))
        {
            _dirty = true;
        }
    }

    private FilePresence PresenceOfCore(string key) =>
        _presence.TryGetValue(key, out FilePresence presence) ? presence : FilePresence.Present;

    // ------------------------------------------------------------------ clearing and writing

    private async Task<int> ClearWhereAsync(Func<string, bool> clears, CancellationToken cancellationToken)
    {
        int count;

        lock (_sync)
        {
            List<BookmarkFile> taken = [.. Files().Where(file => clears(file.Key))];
            count = taken.Sum(file => file.Marks.Count);

            if (count == 0)
            {
                // A clear that finds nothing keeps the last one's undo.
                return 0;
            }

            foreach (BookmarkFile file in taken)
            {
                _files.Remove(file.Key);
                MarkDirty(file.Key);
            }

            _cleared = taken;
        }

        RaiseChanged();
        await WriteNowAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }

    private bool VolumeAnswers(string root)
    {
        long now = Environment.TickCount64;

        lock (_volumesSync)
        {
            if (_volumes.TryGetValue(root, out (bool Answers, long AskedAt) known) && now - known.AskedAt < VolumeAnswerLifeMs)
            {
                return known.Answers;
            }
        }

        bool answers = Directory.Exists(root);

        lock (_volumesSync)
        {
            _volumes[root] = (answers, now);
        }

        return answers;
    }

    private void ScheduleWrite()
    {
        CancellationToken token;

        lock (_sync)
        {
            if (!_dirty || !_keeping)
            {
                return;
            }

            CancelPendingWrite();
            _pendingWrite = new CancellationTokenSource();
            token = _pendingWrite.Token;
        }

        _ = WriteAfterDelayAsync(token);
    }

    private async Task WriteAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(WriteDelay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer change, or written at once by one that could not wait.
            return;
        }

        try
        {
            // Deliberately not the delay token: it is canceled and disposed by the write.
            await WriteNowAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Deferred bookmarks write failed.");
        }
    }

    private async Task WriteNowAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            CancelPendingWrite();
        }

        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            StoredBookmarks snapshot;

            lock (_sync)
            {
                if (!_dirty || !_keeping)
                {
                    return;
                }

                snapshot = new StoredBookmarks(_nextSequence, [.. Files().Where(file => !BookmarkKeys.IsUntitled(file.Key))]);
                _dirty = false;
            }

            await repository.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    private void CancelPendingWrite()
    {
        if (_pendingWrite is null)
        {
            return;
        }

        _pendingWrite.Cancel();
        _pendingWrite.Dispose();
        _pendingWrite = null;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
