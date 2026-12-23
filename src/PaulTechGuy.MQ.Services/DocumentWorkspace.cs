// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Folders;

namespace PaulTechGuy.MQ.Services;

/// <summary>
/// Holds every open document, tracks which is active, and performs all file I/O.
///
/// Each entry is an immutable record, so a change replaces the entry in the list rather than
/// mutating it. Each document on disk gets its own watcher; untitled documents get none,
/// because there is nothing to watch.
/// </summary>
public sealed class DocumentWorkspace : IWorkspaceService, IDisposable
{
    /// <summary>
    /// Above this size a watcher event is judged on the file's stamp alone.
    ///
    /// The content comparison is what stops a touch or an identical rewrite from asking the
    /// user anything, and for markdown it costs a read of a few kilobytes. A file this large
    /// is not one anybody is editing here, and reading it on every watcher event would tie up
    /// the watcher thread for no benefit.
    /// </summary>
    private const long MaxCompareBytes = 4L * 1024 * 1024;

    private readonly IFileWatcherFactory _watcherFactory;
    private readonly ISettingsService _settings;
    private readonly IDocumentLocks _locks;
    private readonly IDocumentPins _pins;
    private readonly IBookmarks _bookmarks;
    private readonly IRecycleBin _recycleBin;
    private readonly ILogger<DocumentWorkspace> _logger;

    private readonly List<MarkdownDocument> _documents = [];
    private readonly Dictionary<Guid, IFileWatcher> _watchers = [];

    /// <summary>
    /// Taken by every watcher callback for the whole of its decision, and by anything that
    /// replaces a watcher or re-points a document's path (C4).
    ///
    /// A watcher reports on a pool thread. Without this, a callback that read the old path just
    /// before a rename could test it just after, find nothing, and mark the renamed document
    /// missing; or record a stamp computed before the rename over the document re-pointed after
    /// it. Holding the lock across the callback and checking that the watcher is still the
    /// current one means a stop either waits for a callback in flight or makes the next one a
    /// no-op. Events are raised after it is released, never under it.
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// One per document, taken by saves, renames and deletes so they never overlap (P28). An
    /// autosave landing between a recycle and the tab closing would write the deleted file back.
    /// </summary>
    private readonly Dictionary<Guid, SemaphoreSlim> _operationGates = [];

    /// <summary>Documents a rename or delete is working on. A save that arrives meanwhile returns false.</summary>
    private readonly HashSet<Guid> _moving = [];

    /// <summary>
    /// Per-document encoding, preserved from the file that was read so a document written
    /// without a byte-order mark is not silently given one on save.
    /// </summary>
    private readonly Dictionary<Guid, Encoding> _encodings = [];

    /// <summary>Set while this service is itself writing, so a watcher ignores its own save.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _suppressWatchUntil = [];

    private readonly string? _shippedDocuments;
    private Guid _activeId;
    private int _untitledCounter;

    public DocumentWorkspace(
        IFileWatcherFactory watcherFactory,
        ISettingsService settings,
        IDocumentLocks locks,
        IDocumentPins pins,
        IBookmarks bookmarks,
        IRecycleBin recycleBin,
        ILogger<DocumentWorkspace> logger,
        IAppPaths? paths = null)
    {
        _watcherFactory = watcherFactory;
        _settings = settings;
        _locks = locks;
        _pins = pins;
        _bookmarks = bookmarks;
        _recycleBin = recycleBin;
        _logger = logger;
        _shippedDocuments = paths?.ShippedDocumentsDirectory;
    }

    public IReadOnlyList<MarkdownDocument> Documents => _documents;

    public MarkdownDocument? Active => Find(_activeId);

    public bool HasDocuments => _documents.Count > 0;

    public event EventHandler<WorkspaceChangedEventArgs>? Changed;

    public MarkdownDocument? Find(Guid id) => _documents.FirstOrDefault(d => d.Id == id);

    // ------------------------------------------------------------------ opening

    public async Task<MarkdownDocument> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);

        // Opening a file that is already open should surface it, not duplicate it.
        MarkdownDocument? existing = _documents.FirstOrDefault(
            d => d.Path is not null && string.Equals(d.Path, fullPath, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            Activate(existing.Id);
            return existing;
        }

        (string text, Encoding encoding, FileStamp? stamp) = await Task
            .Run(() => ReadAllText(fullPath), cancellationToken).ConfigureAwait(false);

        // The next install replaces a document that ships with the app, so an edit saved there
        // would be lost without a word. Marked here because every route opens through here: the
        // Help menu, a link from another document, File Explorer, a restored session. It is the
        // ordinary mark, so it can still be taken off, and stays off while the tab is open.
        if (_shippedDocuments is not null
            && FolderPaths.IsUnder(fullPath, _shippedDocuments)
            && !_locks.IsLocked(fullPath))
        {
            await _locks.SetAsync(fullPath, locked: true, cancellationToken).ConfigureAwait(false);
        }

        var document = new MarkdownDocument
        {
            Id = Guid.NewGuid(),
            Path = fullPath,
            Text = text,
            SavedText = text,
            LoadedUtc = DateTimeOffset.UtcNow,
            Stamp = stamp,
            IsLocked = _locks.IsLocked(fullPath),
            IsPinned = _pins.IsPinned(fullPath),
        };

        _documents.Add(document);
        _encodings[document.Id] = encoding;
        StartWatching(document);

        _logger.LogInformation("Opened {Path} ({Length} characters).", fullPath, text.Length);
        Raise(WorkspaceChange.Opened, document);

        Activate(document.Id);
        return document;
    }

    public MarkdownDocument CreateUntitled(string? text = null, string? saveFolder = null)
    {
        MarkdownDocument document = MarkdownDocument.CreateUntitled($"Untitled {++_untitledCounter}");

        // Set before the document is announced, so the tab is opened holding this text. It
        // counts as unsaved from the outset, which is right: there is nothing on disk yet.
        if (!string.IsNullOrEmpty(text))
        {
            document = document.WithText(text);
        }

        if (!string.IsNullOrWhiteSpace(saveFolder))
        {
            document = document with { SaveFolder = Path.GetFullPath(saveFolder) };
        }

        _documents.Add(document);

        _logger.LogInformation("Created {Name}.", document.UntitledName);
        Raise(WorkspaceChange.Opened, document);

        Activate(document.Id);
        return document;
    }

    public MarkdownDocument CreateSnapshot(string text, string name)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // Named without touching the untitled counter, so the next File > New is still the
        // number it would have been.
        MarkdownDocument document = MarkdownDocument.CreateUntitled(name).WithText(text).AsSaved();

        _documents.Add(document);

        _logger.LogInformation("Created {Name}, a snapshot of {Length} characters.", name, text.Length);
        Raise(WorkspaceChange.Opened, document);

        Activate(document.Id);
        return document;
    }

    public async Task RestoreAsync(
        IReadOnlyList<string> paths,
        int activeIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var restored = new List<MarkdownDocument>();

        foreach (string path in paths)
        {
            if (!File.Exists(path))
            {
                _logger.LogInformation("Skipping {Path} from the previous session: it no longer exists.", path);
                continue;
            }

            try
            {
                restored.Add(await OpenAsync(path, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not restore {Path} from the previous session.", path);
            }
        }

        if (restored.Count == 0)
        {
            return;
        }

        int index = Math.Clamp(activeIndex, 0, restored.Count - 1);
        Activate(restored[index].Id);

        _logger.LogInformation("Restored {Count} documents from the previous session.", restored.Count);
    }

    // ---------------------------------------------------------------- activation

    public void Activate(Guid id)
    {
        if (_activeId == id || Find(id) is not { } document)
        {
            return;
        }

        _activeId = id;
        Raise(WorkspaceChange.Activated, document);
    }

    public void Deactivate()
    {
        if (Active is not { } document)
        {
            return;
        }

        _activeId = Guid.Empty;
        Changed?.Invoke(this, new WorkspaceChangedEventArgs(WorkspaceChange.Deactivated, null, document.Id));
    }

    public void Move(Guid id, int newIndex)
    {
        int current = _documents.FindIndex(d => d.Id == id);

        if (current < 0 || newIndex < 0 || newIndex >= _documents.Count || current == newIndex)
        {
            return;
        }

        MarkdownDocument document = _documents[current];
        _documents.RemoveAt(current);
        _documents.Insert(newIndex, document);

        Raise(WorkspaceChange.Reordered, document);
    }

    // ------------------------------------------------------------------ editing

    public bool ApplyEdit(Guid id, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || string.Equals(_documents[index].Text, text, StringComparison.Ordinal))
        {
            return false;
        }

        // The backstop, not the guard. Every command that changes text asks first and says so;
        // this is what makes the promise true for anything that does not, because a buffer that
        // never changes is a buffer with nothing to write. It answers rather than throwing: the
        // caller has to know, since one that pushed the same text into the editor and had this
        // refuse it would leave the two holding different documents.
        if (_documents[index].IsReadOnly)
        {
            _logger.LogDebug(
                "Refused an edit to {Path}: it is marked read-only.",
                _documents[index].DisplayPath);

            return false;
        }

        _documents[index] = _documents[index].WithText(text);
        Raise(WorkspaceChange.Edited, _documents[index]);

        return true;
    }

    // ------------------------------------------------------------------- saving

    public async Task<bool> SaveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (await EnterSaveAsync(id, cancellationToken).ConfigureAwait(false) is not { } gate)
        {
            return false;
        }

        try
        {
            return await SaveCoreAsync(id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> SaveAsAsync(Guid id, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (await EnterSaveAsync(id, cancellationToken).ConfigureAwait(false) is not { } gate)
        {
            return false;
        }

        try
        {
            return await SaveAsCoreAsync(id, path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The document's operation gate for a save, or null when a rename or delete has it (P28).
    /// Answering false there is what autosave already reads as "not written", and the file the
    /// save would write is moving or going.
    /// </summary>
    private async Task<SemaphoreSlim?> EnterSaveAsync(Guid id, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;

        lock (_gate)
        {
            if (_moving.Contains(id))
            {
                _logger.LogInformation("Did not save a document while its file is being renamed or deleted.");
                return null;
            }

            gate = GateFor(id);
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        bool moving;

        lock (_gate)
        {
            moving = _moving.Contains(id);
        }

        if (moving)
        {
            gate.Release();
            return null;
        }

        return gate;
    }

    private SemaphoreSlim GateFor(Guid id)
    {
        lock (_gate)
        {
            if (!_operationGates.TryGetValue(id, out SemaphoreSlim? gate))
            {
                gate = new SemaphoreSlim(1, 1);
                _operationGates[id] = gate;
            }

            return gate;
        }
    }

    private async Task<bool> SaveCoreAsync(Guid id, CancellationToken cancellationToken)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].Path is not { } path)
        {
            // Never saved: the caller has to choose a location first.
            return false;
        }

        // Answered rather than thrown, and answered here rather than left to the caller.
        //
        // Every caller announces a save the moment this returns - "Saved notes.md", a count of
        // documents written - so a refusal that looked like a return would put those words on
        // screen for a file nothing touched. It also has to stop short of WriteAsync for two
        // quieter reasons: that method arms the watcher suppression window, and the Saved event
        // below would tell the tab strip its document is clean.
        if (_documents[index].IsReadOnly)
        {
            _logger.LogInformation("Refused to save {Path}: it is marked read-only.", path);
            return false;
        }

        ExternalState before = _documents[index].External;

        FileStamp? stamp = await WriteAsync(id, path, _documents[index].Text, cancellationToken)
            .ConfigureAwait(false);

        // AsSaved clears any external state with the write. That is what turns Ctrl+S on a
        // document whose file was deleted back into an ordinary saved document.
        _documents[index] = _documents[index].AsSaved(stamp);

        // A watch that was abandoned when the folder went away has to be set up again; the
        // file the save just created is a different file as far as the watcher is concerned.
        if (before == ExternalState.Missing)
        {
            StartWatching(_documents[index]);
        }

        _logger.LogInformation("Saved {Path}.", path);
        Raise(WorkspaceChange.Saved, _documents[index]);

        return true;
    }

    private async Task<bool> SaveAsCoreAsync(Guid id, string path, CancellationToken cancellationToken)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0)
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path);

        // Save As is the way out of a marked document, so the mark does not travel with the
        // text - but the *destination* gets the same protection any other file has. Writing
        // over a file the user marked read-only is still writing over it, whichever command
        // asked.
        if (_locks.IsLocked(fullPath))
        {
            _logger.LogInformation("Refused to save over {Path}: it is marked read-only.", fullPath);
            return false;
        }

        // Read before the write, while the document still holds the path it is leaving.
        bool wasPinned = _documents[index].IsPinned;
        string? leaving = _documents[index].Path;

        FileStamp? stamp = await WriteAsync(id, fullPath, _documents[index].Text, cancellationToken)
            .ConfigureAwait(false);

        // The pin travels and the mark does not, which is the one place these two part company.
        // A mark guards a file, so Save As is the way out of one; a pin holds a tab's place, and
        // the tab has not moved - it is the same tab, showing the same text, under a new name.
        // Leaving the pin behind would also throw the tab out of the pinned block mid-save,
        // which is the visible half of getting this wrong.
        if (wasPinned)
        {
            if (leaving is not null)
            {
                await _pins.SetAsync(leaving, false, cancellationToken).ConfigureAwait(false);
            }

            await _pins.SetAsync(fullPath, true, cancellationToken).ConfigureAwait(false);
        }

        // Bookmarks travel as the pin does, and for the same reason: the tab has not moved. An
        // untitled document's are filed under the path for the first time; a titled one's leave
        // the old file, so saving v2, v3 and v4 does not leave a trail of old versions behind.
        await _bookmarks.SaveAsAsync(_bookmarks.KeyFor(leaving, id), fullPath, cancellationToken).ConfigureAwait(false);

        _documents[index] = _documents[index] with
        {
            Path = fullPath,
            SavedText = _documents[index].Text,
            External = ExternalState.InSync,
            Stamp = stamp,
            AutoReloadedUtc = null,
            SaveFolder = null,

            // Read from the store rather than set to false, so the one place that decides
            // whether a path is marked stays the one place. The guard above has already
            // established what this answers.
            IsLocked = _locks.IsLocked(fullPath),

            // Read back for the same reason, which is what makes the transfer above the only
            // thing that decides a pin rather than one of two things that could disagree.
            IsPinned = _pins.IsPinned(fullPath),
        };

        // The document may have had no path at all, so start watching now.
        StartWatching(_documents[index]);

        _logger.LogInformation("Saved a copy as {Path}.", fullPath);
        Raise(WorkspaceChange.Saved, _documents[index]);

        return true;
    }

    /// <summary>
    /// Marks or unmarks a document, and writes the change out.
    ///
    /// Addressed by <c>Id</c> like everything else here, even though what is stored is a path:
    /// the caller has a tab, and the path a tab points at can change underneath it through Save
    /// As. Reading the path from the document at the moment of the call is what keeps the mark
    /// on the file the user is actually looking at.
    ///
    /// An untitled document has no path to mark and is refused. There is nothing on disk yet
    /// for a mark to protect.
    /// </summary>
    public async Task<bool> SetLockedAsync(Guid id, bool locked, CancellationToken cancellationToken = default)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].Path is not { } path)
        {
            return false;
        }

        if (_documents[index].IsLocked == locked)
        {
            return true;
        }

        await _locks.SetAsync(path, locked, cancellationToken).ConfigureAwait(false);

        _documents[index] = _documents[index] with { IsLocked = locked };

        _logger.LogInformation(
            "{Path} is {State}.",
            path,
            locked ? "marked read-only" : "no longer marked read-only");

        Raise(WorkspaceChange.LockChanged, _documents[index]);

        return true;
    }

    /// <summary>
    /// Pins a document to the left of the tab strip, or takes the pin off, and writes the change
    /// out.
    ///
    /// The same shape as <see cref="SetLockedAsync"/> above, and refuses on the same condition:
    /// an untitled document has no path, and a pin is remembered by one.
    ///
    /// Nothing here moves anything. Where a pinned tab sits is the strip's business, and it
    /// reorders when <see cref="WorkspaceChange.PinChanged"/> reaches it - which is also why
    /// this raises a change of its own rather than folding into LockChanged, whose listeners
    /// would then have to work out which of the two had actually moved.
    /// </summary>
    public async Task<bool> SetPinnedAsync(Guid id, bool pinned, CancellationToken cancellationToken = default)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].Path is not { } path)
        {
            return false;
        }

        if (_documents[index].IsPinned == pinned)
        {
            return true;
        }

        await _pins.SetAsync(path, pinned, cancellationToken).ConfigureAwait(false);

        _documents[index] = _documents[index] with { IsPinned = pinned };

        _logger.LogInformation("{Path} is {State}.", path, pinned ? "pinned" : "no longer pinned");

        Raise(WorkspaceChange.PinChanged, _documents[index]);

        return true;
    }

    public Task<bool> ReloadAsync(Guid id, CancellationToken cancellationToken = default) =>
        ReloadCoreAsync(id, automatic: false, cancellationToken);

    public bool SetUnderReview(Guid id, bool underReview)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0)
        {
            return false;
        }

        if (_documents[index].IsUnderReview == underReview)
        {
            return true;
        }

        _documents[index] = _documents[index] with { IsUnderReview = underReview };

        _logger.LogInformation(
            "{Path} is {State}.",
            _documents[index].DisplayPath,
            underReview ? "under review" : "no longer under review");

        Raise(WorkspaceChange.LockChanged, _documents[index]);

        // A change that arrived during the review was recorded rather than taken. Settle it now
        // the way the watcher would have, had there been no review: a clean document reloads if
        // the preference says so, and anything else keeps the notice that is already up.
        if (!underReview
            && _documents[index] is { External: ExternalState.Changed, IsDirty: false, Path: { } path }
            && _settings.Current.ReloadOnExternalChange)
        {
            _ = ReloadSafelyAsync(id, path);
        }

        return true;
    }

    /// <summary>
    /// Takes what is on disk, either because the user asked or because the watcher found a
    /// change this document had no reason to refuse.
    ///
    /// <paramref name="automatic"/> is the whole difference between the two, and it is here for
    /// one reason: a reload nobody asked for is the only kind worth mentioning afterwards. It
    /// is recorded on the document as <see cref="MarkdownDocument.AutoReloadedUtc"/> rather
    /// than announced from here, because the workspace has no business knowing how - or
    /// whether - the UI chooses to say so.
    ///
    /// A reload the user asked for clears that stamp rather than leaving it alone. They have
    /// just watched this document be replaced by their own hand; telling them about it later
    /// would be reporting their own action back to them.
    /// </summary>
    private async Task<bool> ReloadCoreAsync(Guid id, bool automatic, CancellationToken cancellationToken)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].Path is not { } path)
        {
            return false;
        }

        // A reload assigns the text directly rather than going through ApplyEdit, so the
        // read-only backstop there never sees it. That is right for a marked document - reading
        // is not writing - but not for one under review, whose comments are anchored in the text
        // as it stood when the review began.
        if (_documents[index].IsUnderReview)
        {
            _logger.LogInformation("Did not reload {Path}: it is under review.", path);
            return false;
        }

        (string text, Encoding encoding, FileStamp? stamp) = await Task
            .Run(() => ReadAllText(path), cancellationToken).ConfigureAwait(false);

        // Found again after the read rather than trusted from before it. The list can change
        // while the file is read - a tab closed, one moved, one opened - and the index taken
        // above would then name some other document, which would have this file's text written
        // over it and be marked clean. Ending a review and closing its tab in the same breath
        // does exactly that: the review's end starts a deferred reload, and the close follows.
        index = _documents.FindIndex(d => d.Id == id);

        if (index < 0
            || !string.Equals(_documents[index].Path, path, StringComparison.OrdinalIgnoreCase)
            || _documents[index].IsUnderReview)
        {
            _logger.LogInformation("Dropped a reload of {Path}: the document moved on while it was read.", path);
            return false;
        }

        // Nobody asked for this one, so it must not take edits typed while the file was read.
        if (automatic && _documents[index].IsDirty)
        {
            MarkExternal(id, ExternalState.Changed);
            return false;
        }

        _encodings[id] = encoding;

        _documents[index] = _documents[index] with
        {
            Text = text,
            SavedText = text,
            LoadedUtc = DateTimeOffset.UtcNow,
            External = ExternalState.InSync,
            Stamp = stamp,
            AutoReloadedUtc = automatic ? DateTimeOffset.UtcNow : null,
        };

        _logger.LogInformation("Reloaded {Path} from disk.", path);
        Raise(WorkspaceChange.ReloadedFromDisk, _documents[index]);

        return true;
    }

    /// <summary>
    /// "Keep Mine": the user has looked at a pending change and decided the buffer wins.
    ///
    /// Only clears the marker. The text is not touched, and the document stays dirty against
    /// what is on disk, so the next external write asks again - which is right, because it
    /// will be a different change from the one just dismissed.
    ///
    /// A missing file is left alone. Its marker is not a question.
    /// </summary>
    public void ResolveExternalChange(Guid id)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].External != ExternalState.Changed)
        {
            return;
        }

        _documents[index] = _documents[index] with { External = ExternalState.InSync };

        _logger.LogInformation("Kept the buffer for {Path} over the version on disk.", _documents[index].DisplayPath);
        Raise(WorkspaceChange.ExternalStateChanged, _documents[index]);
    }

    public async Task RecheckFilesAsync(CancellationToken cancellationToken = default)
    {
        List<(Guid Id, string Path, bool Missing)> open;

        lock (_gate)
        {
            open = [.. _documents
                .Where(d => d.Path is not null)
                .Select(d => (d.Id, d.Path!, d.External == ExternalState.Missing))];
        }

        if (open.Count == 0)
        {
            return;
        }

        // One question per volume rather than per document: a dozen tabs on a share that has
        // gone away would otherwise wait out the same timeout a dozen times.
        List<(Guid Id, string Path, bool Missing, FilePresence Presence)> answers = await Task.Run(
            () =>
            {
                Dictionary<string, bool> volumes = new(StringComparer.OrdinalIgnoreCase);

                bool VolumeAnswers(string root)
                {
                    if (!volumes.TryGetValue(root, out bool answers))
                    {
                        answers = Directory.Exists(root);
                        volumes[root] = answers;
                    }

                    return answers;
                }

                return open
                    .Select(d => (d.Id, d.Path, d.Missing, DocumentPathKeys.Classify(d.Path, VolumeAnswers)))
                    .ToList();
            },
            cancellationToken).ConfigureAwait(false);

        foreach ((Guid id, string path, bool missing, FilePresence presence) in answers)
        {
            if (!missing && presence == FilePresence.NotFound)
            {
                MarkMovedAway(id, path);
            }
            else if (missing && presence == FilePresence.Present)
            {
                TakeBack(id, path);
            }
        }
    }

    /// <summary>
    /// A file the watcher never reported gone. Marked missing as a delete would be, and the
    /// watch is pointed back at the path the tab holds: the old one followed the folder, and
    /// an edit made in the folder's new place would otherwise arrive here as a change to a file
    /// this document no longer has.
    /// </summary>
    private void MarkMovedAway(Guid id, string path)
    {
        MarkdownDocument? announce;
        MarkdownDocument? rewatch;

        lock (_gate)
        {
            // Asked again now the lock is held, for the reason OnFileRemoved gives: a save or a
            // rename may have landed since the disk was asked.
            if (Find(id) is not { } document
                || !string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase)
                || document.External == ExternalState.Missing
                || File.Exists(path))
            {
                return;
            }

            _logger.LogWarning("{Path} is no longer there; its folder was most likely moved or renamed.", path);
            announce = SetExternalCore(id, ExternalState.Missing);
            rewatch = announce;
        }

        if (rewatch is not null)
        {
            StartWatching(rewatch);
        }

        if (announce is not null)
        {
            Raise(WorkspaceChange.ExternalStateChanged, announce);
        }
    }

    /// <summary>
    /// A missing file that is back - a folder moved back, or restored from the Recycle Bin -
    /// with no watcher left to say so. Re-armed, then put through the same comparison a watcher
    /// event gets, so a file that came back unchanged takes its marker down and one that came
    /// back different asks.
    /// </summary>
    private void TakeBack(Guid id, string path)
    {
        if (Find(id) is not { } document
            || !string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase)
            || document.External != ExternalState.Missing)
        {
            return;
        }

        StartWatching(document);

        IFileWatcher? watcher;

        lock (_gate)
        {
            _watchers.TryGetValue(id, out watcher);
        }

        if (watcher is not null)
        {
            OnFileChanged(id, watcher, path);
        }
    }

    // ------------------------------------------------------------------ closing

    public void Close(Guid id)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0)
        {
            return;
        }

        MarkdownDocument document = _documents[index];

        StopWatching(id);
        _encodings.Remove(id);
        _suppressWatchUntil.Remove(id);
        _documents.RemoveAt(index);

        // An untitled document's bookmarks have nowhere to be kept, so they go with the tab.
        if (document.Path is null)
        {
            _bookmarks.Forget(BookmarkKeys.Untitled(id));
        }

        lock (_gate)
        {
            // A rename or delete holding the gate drops it itself when it lets go.
            if (!_moving.Contains(id))
            {
                _operationGates.Remove(id);
            }
        }

        _logger.LogInformation("Closed {Name}.", document.DisplayName);
        Changed?.Invoke(this, new WorkspaceChangedEventArgs(WorkspaceChange.Closed, null, id));

        if (_activeId != id)
        {
            return;
        }

        _activeId = Guid.Empty;

        // Activate the neighbour that took its place, or the new last document.
        if (_documents.Count > 0)
        {
            Activate(_documents[Math.Min(index, _documents.Count - 1)].Id);
        }
    }

    // ------------------------------------------------------- renaming and deleting

    public async Task<FileOperationResult> RenameAsync(
        string from,
        string destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        string source = FolderPaths.TrimEnd(Path.GetFullPath(from));
        string target = FolderPaths.TrimEnd(Path.GetFullPath(destination));

        if (string.Equals(source, target, StringComparison.Ordinal))
        {
            return FileOperationResult.Done;
        }

        bool caseOnly = FolderPaths.Equal(source, target);
        bool isFolder = Directory.Exists(source);

        // A document whose file is missing has nothing on disk to rename.
        if (!isFolder && !File.Exists(source))
        {
            return FileOperationResult.Refused($"\"{Path.GetFileName(source)}\" is no longer there.");
        }

        if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
        {
            return FileOperationResult.Refused($"\"{Path.GetFileName(target)}\" already exists.");
        }

        List<Guid> affected = OpenAtOrUnder(source);
        using OperationHold hold = await HoldAsync(affected, cancellationToken).ConfigureAwait(false);

        // Stopped before anything is recorded or moved. A callback already in flight holds the
        // lock and finishes first; any that comes after finds its watcher retired and does
        // nothing. So the state recorded here is the last word, and it is restored as recorded
        // rather than re-derived from a disk that is changing under us.
        var recorded = new Dictionary<Guid, ExternalState>();

        lock (_gate)
        {
            foreach (Guid id in affected)
            {
                StopWatchingCore(id);
                recorded[id] = Find(id)?.External ?? ExternalState.InSync;
            }
        }

        // Collected while the old path still exists: a link there can only be resolved now.
        PreparedMove marks = _locks.PrepareMove(source);
        PreparedMove pins = _pins.PrepareMove(source);
        PreparedMove bookmarks = _bookmarks.PrepareMove(source);

        try
        {
            await Task.Run(
                () =>
                {
                    if (isFolder)
                    {
                        Directory.Move(source, target);
                    }
                    else
                    {
                        File.Move(source, target);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not rename {Source} to {Target}.", source, target);
            RestartWatching(affected);
            return FileOperationResult.Refused(ReasonFor(ex, source));
        }

        // Unlike Save As, the mark moves: Save As leaves the file where it was and writes a new
        // one, while a rename moves the file the mark guards. The stores are changed first and
        // read back after (C5's order), so the store stays the one thing that decides.
        await _locks.CompleteMoveAsync(marks, target, CancellationToken.None).ConfigureAwait(false);
        await _pins.CompleteMoveAsync(pins, target, CancellationToken.None).ConfigureAwait(false);
        await _bookmarks.CompleteMoveAsync(bookmarks, target, CancellationToken.None).ConfigureAwait(false);

        var renamed = new List<MarkdownDocument>();

        lock (_gate)
        {
            for (int i = 0; i < _documents.Count; i++)
            {
                MarkdownDocument document = _documents[i];

                if (document.Path is { } path && recorded.TryGetValue(document.Id, out ExternalState external))
                {
                    string moved = FolderPaths.Rebase(path, source, target);

                    _documents[i] = document with
                    {
                        Path = moved,
                        IsLocked = _locks.IsLocked(moved),
                        IsPinned = _pins.IsPinned(moved),
                        External = external,
                    };

                    renamed.Add(_documents[i]);
                }
                else if (document is { Path: null, SaveFolder: { } folder } && FolderPaths.IsSameOrUnder(folder, source))
                {
                    _documents[i] = document with { SaveFolder = FolderPaths.Rebase(folder, source, target) };
                }
            }
        }

        foreach (MarkdownDocument document in renamed)
        {
            StartWatching(document);
        }

        _logger.LogInformation("Renamed {Source} to {Target}, carrying {Count} open document(s).", source, target, renamed.Count);

        foreach (MarkdownDocument document in renamed)
        {
            Raise(WorkspaceChange.Renamed, document);
        }

        return FileOperationResult.Done;
    }

    public async Task<FileOperationResult> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string full = FolderPaths.TrimEnd(Path.GetFullPath(path));
        string name = Path.GetFileName(full);

        if (!File.Exists(full) && !Directory.Exists(full))
        {
            return FileOperationResult.Refused($"\"{name}\" is no longer there.");
        }

        List<Guid> affected = OpenAtOrUnder(full);

        // The safety net under the grayed menu item (P8, P25): the mark protects against a stray
        // keystroke, and Delete is one; a review's comments would go without being asked about.
        if (_locks.AnyUnder(full) || affected.Any(id => Find(id)?.IsLocked == true))
        {
            return FileOperationResult.Refused($"\"{name}\" is marked read-only, or holds a document that is.");
        }

        if (affected.Any(id => Find(id)?.IsUnderReview == true))
        {
            return FileOperationResult.Refused($"\"{name}\" is under review, or holds a document that is.");
        }

        using OperationHold hold = await HoldAsync(affected, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            foreach (Guid id in affected)
            {
                StopWatchingCore(id);
            }
        }

        RecycleResult result = await _recycleBin.RecycleAsync(full, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            _logger.LogWarning("Could not delete {Path}: {Error}", full, result.Error);

            // Every tab stays. A permanent delete that got part of the way leaves some files
            // gone, and those are treated as anything else that deleted them would be.
            foreach (Guid id in affected)
            {
                if (Find(id) is { Path: { } documentPath } document)
                {
                    if (File.Exists(documentPath))
                    {
                        StartWatching(document);
                    }
                    else
                    {
                        MarkExternal(id, ExternalState.Missing);
                    }
                }
            }

            return FileOperationResult.Refused(result.Error ?? $"\"{name}\" could not be deleted.");
        }

        // No question asked here about unsaved changes: the panel's confirmation already did.
        foreach (Guid id in affected)
        {
            Close(id);
        }

        await _pins.RemoveUnderAsync(full, CancellationToken.None).ConfigureAwait(false);
        await _bookmarks.RemoveUnderAsync(full, CancellationToken.None).ConfigureAwait(false);

        _logger.LogInformation(
            "{How} {Path}, closing {Count} open document(s).",
            result.Permanent ? "Deleted" : "Recycled",
            full,
            affected.Count);

        return new FileOperationResult(true, null, result.Permanent);
    }

    /// <summary>Open documents whose file is the path or sits below it.</summary>
    private List<Guid> OpenAtOrUnder(string path) =>
    [
        .. _documents
            .Where(d => d.Path is { } p && FolderPaths.IsSameOrUnder(p, path))
            .Select(d => d.Id),
    ];

    /// <summary>
    /// Marks the documents as moving, so a save arriving now is turned away, and then waits for
    /// any save already writing them to finish.
    /// </summary>
    private async Task<OperationHold> HoldAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        var gates = new List<SemaphoreSlim>(ids.Count);

        lock (_gate)
        {
            foreach (Guid id in ids)
            {
                _moving.Add(id);
                gates.Add(GateFor(id));
            }
        }

        var taken = new List<SemaphoreSlim>(gates.Count);

        try
        {
            foreach (SemaphoreSlim gate in gates)
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                taken.Add(gate);
            }
        }
        catch
        {
            new OperationHold(this, ids, taken).Dispose();
            throw;
        }

        return new OperationHold(this, ids, taken);
    }

    private void RestartWatching(IEnumerable<Guid> ids)
    {
        foreach (Guid id in ids)
        {
            if (Find(id) is { } document)
            {
                StartWatching(document);
            }
        }
    }

    private static string ReasonFor(Exception ex, string path)
    {
        string name = Path.GetFileName(path);

        // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION: another program has it open.
        if (ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33)
        {
            return $"\"{name}\" is open in another program.";
        }

        if (ex is UnauthorizedAccessException)
        {
            return $"Windows did not allow \"{name}\" to be renamed.";
        }

        return ex.Message;
    }

    /// <summary>The gates a rename or delete took, given back in one place whatever happens.</summary>
    private sealed class OperationHold(DocumentWorkspace owner, IReadOnlyList<Guid> ids, List<SemaphoreSlim> taken)
        : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;

            lock (owner._gate)
            {
                foreach (Guid id in ids)
                {
                    owner._moving.Remove(id);

                    // A document the operation closed has no further use for its gate.
                    if (owner.Find(id) is null)
                    {
                        owner._operationGates.Remove(id);
                    }
                }
            }

            foreach (SemaphoreSlim gate in taken)
            {
                gate.Release();
            }
        }
    }

    // ------------------------------------------------------------------- file io

    /// <summary>
    /// Reads the file while allowing other processes to keep writing, so a document being
    /// generated by another tool can still be opened. Returns the detected encoding so a
    /// later save can reproduce it, and the stamp the file carried while it was open.
    ///
    /// The stamp is taken from the open handle rather than looked up afterwards, so it
    /// describes the bytes that were actually read even if the file is rewritten a moment
    /// later.
    /// </summary>
    private static (string Text, Encoding Encoding, FileStamp? Stamp) ReadAllText(string path)
    {
        using FileStream stream = File.Open(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.SequentialScan,
            });

        var stamp = new FileStamp(File.GetLastWriteTimeUtc(path), stream.Length);

        // Not Encoding.UTF8: that is what the reader reports for a file with no byte order mark,
        // and writing with it puts one there, so every save changed the file's first bytes. A
        // file that does have a mark is still detected, and keeps it.
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            detectEncodingFromByteOrderMarks: true);
        string text = reader.ReadToEnd();

        return (text, reader.CurrentEncoding, stamp);
    }

    /// <summary>The file as it stands right now, or null when it is not there.</summary>
    private static FileStamp? StampOf(string path)
    {
        var info = new FileInfo(path);

        return info.Exists ? new FileStamp(info.LastWriteTimeUtc, info.Length) : null;
    }

    private async Task<FileStamp?> WriteAsync(Guid id, string path, string text, CancellationToken cancellationToken)
    {
        // The watcher would otherwise report this write as an external change. The window is
        // a first line of defence only - a slow share can outrun it, which is what the stamp
        // recorded below is for.
        _suppressWatchUntil[id] = DateTimeOffset.UtcNow.AddSeconds(2);

        // A file that was read keeps the encoding it was read with, whatever the preference
        // says. The preference describes a document being written for the first time; it is
        // not a licence to re-encode somebody's existing file behind their back.
        bool isNew = !_encodings.TryGetValue(id, out Encoding? known);

        Encoding encoding = known
            ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: _settings.Current.WriteUtf8Bom);

        _encodings[id] = encoding;

        await File
            .WriteAllTextAsync(path, isNew ? ApplyNewFileLineEnding(text) : text, encoding, cancellationToken)
            .ConfigureAwait(false);

        return StampOf(path);
    }

    /// <summary>
    /// Normalises line endings in a document being saved for the first time, if the user has
    /// asked for a particular kind.
    ///
    /// Only ever applied to a new file. An existing one is written back exactly as it was
    /// edited, so saving a file cannot rewrite every line of it and turn a one-word change
    /// into a diff covering the whole document - the same reasoning the formatter's reflow
    /// rule is off by default for.
    ///
    /// Detect, the default, leaves the text alone: an untitled document was typed in an
    /// editor that already uses the platform's ending.
    /// </summary>
    private string ApplyNewFileLineEnding(string text)
    {
        string? ending = _settings.Current.NewFileLineEnding switch
        {
            LineEndingStyle.Crlf => "\r\n",
            LineEndingStyle.Lf => "\n",
            _ => null,
        };

        if (ending is null)
        {
            return text;
        }

        // Via LF so a mixed document lands on one ending rather than gaining \r\r\n.
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);

        return ending == "\n" ? normalized : normalized.Replace("\n", ending, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ watching

    private void StartWatching(MarkdownDocument document)
    {
        if (document.Path is not { } path)
        {
            return;
        }

        StopWatching(document.Id);

        IFileWatcher watcher = _watcherFactory.Create();
        Guid id = document.Id;

        watcher.FileChanged += (_, changedPath) => OnFileChanged(id, watcher, changedPath);
        watcher.FileRemoved += (_, removedPath) => OnFileRemoved(id, watcher, removedPath);
        watcher.Watch(path);

        lock (_gate)
        {
            _watchers[id] = watcher;
        }
    }

    private void StopWatching(Guid id)
    {
        lock (_gate)
        {
            StopWatchingCore(id);
        }
    }

    /// <summary>Retires a document's watcher. The caller holds <see cref="_gate"/>.</summary>
    private void StopWatchingCore(Guid id)
    {
        if (_watchers.Remove(id, out IFileWatcher? watcher))
        {
            watcher.Dispose();
        }
    }

    /// <summary>
    /// Whether a callback comes from the watcher the document has now, rather than one retired
    /// by a rename, a delete or a Save As. The caller holds <see cref="_gate"/>.
    /// </summary>
    private bool IsCurrent(Guid id, IFileWatcher source) =>
        _watchers.TryGetValue(id, out IFileWatcher? current) && ReferenceEquals(current, source);

    private void OnFileChanged(Guid id, IFileWatcher source, string path)
    {
        MarkdownDocument? announce = null;
        bool reload = false;

        lock (_gate)
        {
            if (!IsCurrent(id, source))
            {
                return;
            }

            if (_suppressWatchUntil.TryGetValue(id, out DateTimeOffset until) && DateTimeOffset.UtcNow < until)
            {
                return;
            }

            if (Find(id) is not { } document)
            {
                return;
            }

            // A watcher fires on last-write time, name and size, so a touch, an antivirus scan or
            // a tool restamping the file all arrive here looking like edits. Asking about those is
            // what makes this whole feature something people switch off.
            if (!HasRealChange(document, path))
            {
                RecordStampCore(id, StampOf(path));

                // A file that was missing and has come back holding exactly what we last read
                // from it needs its marker taken down. Nothing to ask about, but the tab is
                // still wearing a warning that has stopped being true.
                if (document.External == ExternalState.Missing)
                {
                    announce = SetExternalCore(id, ExternalState.InSync);
                }
            }

            // Silently reloading over unsaved edits would destroy the user's work, so a dirty
            // buffer turns an external change into a prompt instead.
            // A document under review is held to the text its comments are anchored in; the change
            // is recorded and settled when the review ends.
            else if (document.IsDirty || document.IsUnderReview || !_settings.Current.ReloadOnExternalChange)
            {
                _logger.LogInformation("External change to {Path} needs the user to decide.", path);
                announce = SetExternalCore(id, ExternalState.Changed);
            }
            else
            {
                reload = true;
            }
        }

        if (announce is not null)
        {
            Raise(WorkspaceChange.ExternalStateChanged, announce);
        }

        if (reload)
        {
            _ = ReloadSafelyAsync(id, path);
        }
    }

    /// <summary>
    /// Whether the file on disk actually holds something this document does not.
    ///
    /// The stamp is only a cheap first pass: it can say "definitely nothing new" but never
    /// "definitely something new", because an editor that rewrites a file byte for byte still
    /// moves its timestamp. The content decides, and only a file too big to be worth reading
    /// on a watcher thread is judged on the stamp alone.
    ///
    /// An unreadable file counts as changed. It is usually mid-write by another process, and
    /// the caller's own error handling is a better place to deal with that than a guess here.
    /// </summary>
    private bool HasRealChange(MarkdownDocument document, string path)
    {
        try
        {
            FileStamp? current = StampOf(path);

            if (current is null)
            {
                return true;
            }

            if (document.Stamp == current)
            {
                return false;
            }

            if (current.Value.Length > MaxCompareBytes)
            {
                return true;
            }

            (string text, _, _) = ReadAllText(path);

            return !string.Equals(text, document.SavedText, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not compare {Path} against the buffer; treating it as changed.", path);
            return true;
        }
    }

    private async Task ReloadSafelyAsync(Guid id, string path)
    {
        try
        {
            await ReloadCoreAsync(id, automatic: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Common when the writing process still holds the file; the next event retries.
            _logger.LogWarning(ex, "Automatic reload of {Path} failed.", path);
        }
    }

    private void OnFileRemoved(Guid id, IFileWatcher source, string path)
    {
        MarkdownDocument? announce;

        lock (_gate)
        {
            if (!IsCurrent(id, source))
            {
                return;
            }

            // Asked again under the lock. A report that the file is gone, arriving while it is
            // there, is stale: the watcher's own check ran before something put it back, or
            // before a rename made here re-pointed this document at the same name.
            if (File.Exists(path))
            {
                return;
            }

            // The buffer is kept so the user can save it back. Marking it missing is what makes
            // the document count as unsaved, which is what puts Ctrl+S back within reach.
            _logger.LogWarning("{Path} was deleted or moved while open.", path);
            announce = SetExternalCore(id, ExternalState.Missing);
        }

        if (announce is not null)
        {
            Raise(WorkspaceChange.ExternalStateChanged, announce);
        }
    }

    /// <summary>Moves a document to a new external state, announcing it only if it moved.</summary>
    private void MarkExternal(Guid id, ExternalState state)
    {
        MarkdownDocument? announce;

        lock (_gate)
        {
            announce = SetExternalCore(id, state);
        }

        if (announce is not null)
        {
            Raise(WorkspaceChange.ExternalStateChanged, announce);
        }
    }

    /// <summary>
    /// Sets the state and answers the document to announce, or null when nothing moved. The
    /// caller holds <see cref="_gate"/> and raises the change after letting go of it.
    /// </summary>
    private MarkdownDocument? SetExternalCore(Guid id, ExternalState state)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index < 0 || _documents[index].External == state)
        {
            return null;
        }

        _documents[index] = _documents[index] with { External = state };
        return _documents[index];
    }

    /// <summary>
    /// Notes what the file looks like now without disturbing anything else, so a run of events
    /// that change nothing is only paid for once. The caller holds <see cref="_gate"/>.
    /// </summary>
    private void RecordStampCore(Guid id, FileStamp? stamp)
    {
        int index = _documents.FindIndex(d => d.Id == id);

        if (index >= 0)
        {
            _documents[index] = _documents[index] with { Stamp = stamp };
        }
    }

    private void Raise(WorkspaceChange change, MarkdownDocument document) =>
        Changed?.Invoke(this, new WorkspaceChangedEventArgs(change, document, document.Id));

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (IFileWatcher watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();

            foreach (SemaphoreSlim gate in _operationGates.Values)
            {
                gate.Dispose();
            }

            _operationGates.Clear();
        }
    }
}
