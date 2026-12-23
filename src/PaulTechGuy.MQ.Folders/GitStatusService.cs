// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Folders;

/// <summary>
/// Keeps the Git marks of the folder panel's root and of the active document up to date.
///
/// Told what happened, it decides whether that is worth asking Git about, and never asks twice at
/// once for the same thing: a request during a run means one more run after it. The last answer
/// stands until the next one arrives, so nothing on screen blinks.
///
/// Its methods may be called from any thread. <see cref="Changed"/> is raised on a pool thread,
/// or on the caller's for an answer that needed no asking.
/// </summary>
public sealed class GitStatusService : IDisposable
{
    /// <summary>Between the end of one run and the start of the next, unless a save asks.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    /// <summary>How long a repository is left alone after Git took too long twice running.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the Git folder has to be quiet. From the last change and not the first, because a
    /// commit with a slow hook touches it at the start and only settles at the end.
    /// </summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private readonly IGitStatusReader _reader;
    private readonly Lane _rootLane;
    private readonly Lane _documentLane;
    private string? _root;
    private bool _showAllFiles;
    private string? _document;
    private GitSnapshot? _rootMarks;
    private GitSnapshot? _documentMarks;
    private bool _rootAnswers;
    private bool _isEnabled;
    private bool _isPanelShown = true;
    private bool _isWindowActive = true;
    private bool _disposed;

    public GitStatusService(IGitStatusReader reader, TimeProvider? time = null)
    {
        _reader = reader;
        _rootLane = new Lane(this, time ?? TimeProvider.System, ReadRootAsync, marks => _rootMarks = marks);
        _documentLane = new Lane(this, time ?? TimeProvider.System, ReadDocumentAsync, marks => _documentMarks = marks);
    }

    /// <summary>The marks changed, for the root or for the active document.</summary>
    public event EventHandler? Changed;

    /// <summary>The root's marks, or null when there are none to show or no answer yet.</summary>
    public GitSnapshot? RootMarks
    {
        get
        {
            lock (_gate)
            {
                return _rootMarks;
            }
        }
    }

    /// <summary>What is known of the active document, from the root's marks when they cover it.</summary>
    public GitFileState DocumentState
    {
        get
        {
            lock (_gate)
            {
                return _document is null ? GitFileState.None
                    : _documentMarks is { } own ? own.StateOf(_document)
                    : _rootAnswers && _rootMarks is not null ? _rootMarks.StateOf(_document)
                    : GitFileState.None;
            }
        }
    }

    /// <summary>What is already known of any file. Never asks, so it may know nothing.</summary>
    public GitFileState KnownStateOf(string? file)
    {
        lock (_gate)
        {
            return file is null ? GitFileState.None
                : _document is not null && FolderPaths.Equal(file, _document) ? DocumentState
                : _rootMarks?.StateOf(file) ?? GitFileState.None;
        }
    }

    /// <summary>The preference. Off, everything is forgotten and Git is not run.</summary>
    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_isEnabled == enabled)
            {
                return;
            }

            _isEnabled = enabled;
        }

        if (enabled)
        {
            _rootLane.Ask(now: true);
            _documentLane.Ask(now: true);
            return;
        }

        Forget(root: true, document: true);
        Raise();
    }

    /// <summary>The folder panel shows another folder, or none.</summary>
    public void SetRoot(string? root, bool showAllFiles)
    {
        lock (_gate)
        {
            if (_showAllFiles == showAllFiles
                && (root is null ? _root is null : _root is not null && FolderPaths.Equal(root, _root)))
            {
                return;
            }

            _root = root;
            _showAllFiles = showAllFiles;
        }

        Forget(root: true, document: false);
        Raise();

        _rootLane.Ask(now: true);

        // It may have been answered for by the old root.
        _documentLane.Ask(now: true);
    }

    /// <summary>Whether the panel can be seen at all. Its folder is not worth asking about otherwise.</summary>
    public void SetPanelShown(bool shown)
    {
        lock (_gate)
        {
            if (_isPanelShown == shown)
            {
                return;
            }

            _isPanelShown = shown;
        }

        if (!shown)
        {
            Forget(root: true, document: false);
            Raise();
        }

        _rootLane.Ask(now: true);
        _documentLane.Ask(now: true);
    }

    /// <summary>Another document is in front, or none. A document without a file is none.</summary>
    public void SetDocument(string? file)
    {
        lock (_gate)
        {
            if (file is null ? _document is null : _document is not null && FolderPaths.Equal(file, _document))
            {
                return;
            }

            _document = file;
        }

        Forget(root: false, document: true);
        Raise();

        _documentLane.Ask(now: true);
    }

    /// <summary>Marqora came to the front, or left it. What changed meanwhile is asked about once.</summary>
    public void SetWindowActive(bool active)
    {
        lock (_gate)
        {
            if (_isWindowActive == active)
            {
                return;
            }

            _isWindowActive = active;
        }

        if (active)
        {
            _rootLane.Ask();
            _documentLane.Ask();
        }
    }

    /// <summary>Marqora wrote, reloaded, renamed or deleted a file.</summary>
    public void FileWritten()
    {
        _rootLane.Ask(now: true);
        _documentLane.Ask(now: true);
    }

    /// <summary>The panel's watcher saw files come or go. In the background it waits for the window's return.</summary>
    public void FolderChanged()
    {
        lock (_gate)
        {
            if (!_isWindowActive)
            {
                return;
            }
        }

        _rootLane.Ask();
    }

    /// <summary>Somebody asked, which also ends a rest.</summary>
    public void Refresh()
    {
        _rootLane.Ask(now: true, evenResting: true);
        _documentLane.Ask(now: true, evenResting: true);
    }

    /// <summary>A file or folder was renamed: its marks go with it until Git has been asked.</summary>
    public void Renamed(string from, string to)
    {
        lock (_gate)
        {
            _rootMarks = _rootMarks?.Renamed(from, to);
        }

        Raise();
        FileWritten();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _rootLane.Dispose();
        _documentLane.Dispose();
    }

    private async Task<GitSnapshot?> ReadRootAsync(CancellationToken cancellationToken)
    {
        string? root;
        bool showAllFiles;

        lock (_gate)
        {
            root = _isEnabled && _isPanelShown ? _root : null;
            showAllFiles = _showAllFiles;
        }

        return root is null ? null : await _reader.ReadFolderAsync(root, showAllFiles, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GitSnapshot?> ReadDocumentAsync(CancellationToken cancellationToken)
    {
        string? file;
        string? root;
        bool showAllFiles;

        lock (_gate)
        {
            file = _isEnabled ? _document : null;
            root = _isPanelShown ? _root : null;
            showAllFiles = _showAllFiles;
        }

        // Asked about on its own only when the root does not already answer for it. Worked out
        // here, off the UI thread and outside the lock, because it looks at the disk.
        bool rootAnswers = file is not null && root is not null && Covers(root, showAllFiles, file);

        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _rootAnswers = rootAnswers;
        }

        return file is null || rootAnswers ? null : await _reader.ReadFileAsync(file, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the root's marks say anything about this file: it is below the root, of a kind the
    /// panel lists, and not in a repository of its own further down.
    /// </summary>
    private static bool Covers(string root, bool showAllFiles, string file)
    {
        if (!FolderPaths.IsUnder(file, root)
            || !GitStatusReader.IsShown(Path.GetRelativePath(root, file), showAllFiles))
        {
            return false;
        }

        for (string? folder = Path.GetDirectoryName(file);
             folder is not null && FolderPaths.IsUnder(folder, root);
             folder = Path.GetDirectoryName(folder))
        {
            string git = Path.Combine(folder, ".git");

            if (Directory.Exists(git) || File.Exists(git))
            {
                return false;
            }
        }

        return true;
    }

    private void Forget(bool root, bool document)
    {
        if (root)
        {
            _rootLane.Stop();
        }

        if (document)
        {
            _documentLane.Stop();
        }

        lock (_gate)
        {
            _rootMarks = root ? null : _rootMarks;
            _documentMarks = document ? null : _documentMarks;
            _rootAnswers = !document && _rootAnswers;
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>One thing being asked about: at most one run at a time, spaced, and watched for commits.</summary>
    private sealed class Lane : IDisposable
    {
        private readonly GitStatusService _owner;
        private readonly TimeProvider _time;
        private readonly Func<CancellationToken, Task<GitSnapshot?>> _read;
        private readonly Action<GitSnapshot?> _keep;
        private readonly ITimer _due;
        private readonly ITimer _quiet;
        private CancellationTokenSource _life = new();
        private FileSystemWatcher? _watcher;
        private DateTimeOffset _lastEnd = DateTimeOffset.MinValue;
        private DateTimeOffset _restUntil = DateTimeOffset.MinValue;
        private DateTimeOffset? _dueAt;
        private bool _running;
        private bool _again;
        private bool _againNow;
        private int _timeouts;

        public Lane(
            GitStatusService owner,
            TimeProvider time,
            Func<CancellationToken, Task<GitSnapshot?>> read,
            Action<GitSnapshot?> keep)
        {
            _owner = owner;
            _time = time;
            _read = read;
            _keep = keep;
            _due = time.CreateTimer(_ => _ = RunAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _quiet = time.CreateTimer(_ => Ask(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void Ask(bool now = false, bool evenResting = false)
        {
            lock (_owner._gate)
            {
                if (_owner._disposed || !_owner._isEnabled)
                {
                    return;
                }

                DateTimeOffset at = _time.GetUtcNow();

                if (evenResting)
                {
                    _restUntil = DateTimeOffset.MinValue;
                    _timeouts = 0;
                }
                else if (at < _restUntil)
                {
                    return;
                }

                if (_running)
                {
                    _again = true;
                    _againNow |= now;
                    return;
                }

                DateTimeOffset due = now || _lastEnd == DateTimeOffset.MinValue || _lastEnd + Spacing < at ? at : _lastEnd + Spacing;

                if (_dueAt is null || due < _dueAt)
                {
                    _dueAt = due;
                    _due.Change(due - at, Timeout.InfiniteTimeSpan);
                }
            }
        }

        /// <summary>Drops whatever is running or waiting: it was about something else.</summary>
        public void Stop()
        {
            lock (_owner._gate)
            {
                _life.Cancel();
                _life.Dispose();
                _life = new CancellationTokenSource();
                _running = false;
                _again = false;
                _againNow = false;
                _dueAt = null;
                _timeouts = 0;
                _restUntil = DateTimeOffset.MinValue;
                _due.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _quiet.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                Watch(null);
            }
        }

        public void Dispose()
        {
            lock (_owner._gate)
            {
                _life.Cancel();
                Watch(null);
            }

            _due.Dispose();
            _quiet.Dispose();
        }

        private async Task RunAsync()
        {
            CancellationTokenSource life;
            CancellationToken token;

            lock (_owner._gate)
            {
                if (_owner._disposed || _running || _dueAt is null)
                {
                    return;
                }

                _running = true;
                _dueAt = null;
                life = _life;
                token = life.Token;
            }

            GitSnapshot? marks = null;
            bool answered = false;

            try
            {
                marks = await _read(token).ConfigureAwait(false);
                answered = true;
            }
            catch (OperationCanceledException)
            {
                // It was about something else by then.
            }
            catch (Exception ex) when (FolderListing.IsReadFailure(ex) || ex is InvalidOperationException or ArgumentException)
            {
                // Marks are an extra. Whatever went wrong, the last ones stand.
            }

            bool again;
            bool againNow;

            lock (_owner._gate)
            {
                if (_owner._disposed || !ReferenceEquals(life, _life))
                {
                    return;
                }

                _running = false;
                _lastEnd = _time.GetUtcNow();
                (again, againNow) = (_again, _againNow);
                (_again, _againNow) = (false, false);

                if (answered)
                {
                    _keep(marks);
                    Watch(marks is { Unread: not GitUnread.ReachesElsewhere } ? marks.Repository?.GitFolder : null);

                    _timeouts = marks?.Unread == GitUnread.TimedOut ? _timeouts + 1 : 0;

                    if (_timeouts >= 2)
                    {
                        _restUntil = _lastEnd + Rest;
                    }
                }
            }

            if (answered)
            {
                _owner.Raise();
            }

            if (again)
            {
                Ask(againNow);
            }
        }

        /// <summary>
        /// Watches the top of the Git folder, which every commit, add and switch touches. Names as
        /// well as writes: the last sign of a commit is <c>HEAD.lock</c> going away.
        /// </summary>
        private void Watch(string? gitFolder)
        {
            if (string.Equals(_watcher?.Path, gitFolder, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _watcher?.Dispose();
            _watcher = null;

            if (gitFolder is null)
            {
                return;
            }

            try
            {
                var watcher = new FileSystemWatcher(gitFolder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                watcher.Created += OnGitFolder;
                watcher.Changed += OnGitFolder;
                watcher.Deleted += OnGitFolder;
                watcher.Renamed += OnGitFolder;
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
            catch (Exception ex) when (FolderListing.IsReadFailure(ex) || ex is ArgumentException or PlatformNotSupportedException)
            {
                // The other triggers still work.
            }
        }

        private void OnGitFolder(object sender, FileSystemEventArgs e)
        {
            lock (_owner._gate)
            {
                if (!_owner._disposed && ReferenceEquals(sender, _watcher))
                {
                    _quiet.Change(Quiet, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }
}
