// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Editing;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Bookmarks (docs/Bookmarks-Plan.md, WP-4): the commands, putting a document's bookmarks back as
/// its tab is made, and what the source pane reports.
///
/// The source pane knows where a bookmark is now, because it moves them with the text; the store
/// (<see cref="IBookmarks"/>) is the record that outlives the tab. This partial joins the two. It
/// never decides a line itself except where the page cannot: a file opened again, whose text may
/// have changed while it was closed (<see cref="BookmarkRelocator.Find"/>), and a whole-document
/// replacement, which the page hands over with the text from before and after
/// (<see cref="BookmarkRelocator.Map"/>).
/// </summary>
public sealed partial class MainViewModel : IBookmarksWindowHost
{
    /// <summary>
    /// The label of the link after the status message, or empty when there is none: Undo after a
    /// clear (D15). Cleared with the message, as <see cref="StatusDetail"/> is.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusAction))]
    public partial string StatusActionLabel { get; set; }

    /// <summary>What the status link runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusAction))]
    public partial IAsyncRelayCommand? StatusActionCommand { get; set; }

    public bool HasStatusAction => !string.IsNullOrEmpty(StatusActionLabel) && StatusActionCommand is not null;

    /// <summary>
    /// The bookmark last gone to, for the Bookmarks window's marker (D6), or null. It goes when
    /// that bookmark does.
    /// </summary>
    [ObservableProperty]
    public partial BookmarkPlace? CurrentBookmark { get; set; }

    /// <summary>One bookmark, by the key its file is filed under and its id.</summary>
    public readonly record struct BookmarkPlace(string Key, string Id);

    // ------------------------------------------------------------------ wiring

    private async Task LoadBookmarksAsync()
    {
        _bookmarks.Changed += OnBookmarkStoreChanged;

        try
        {
            // Told before the load: turned off, there is no file to read and nothing may be
            // written in the meantime.
            await _bookmarks.SetKeepingAsync(_settings.Current.KeepBookmarks).ConfigureAwait(true);
            await _bookmarks.LoadAsync().ConfigureAwait(true);

            // Not waited for: it runs away from the UI thread, and moving between files reads
            // only what it found. Until it answers every file counts as present, and one that
            // will not open is skipped anyway.
            _ = RefreshBookmarkPresenceAsync();
        }
        catch (Exception ex)
        {
            // An unreadable file is set aside by the store before this; anything else still must
            // not stop the session opening. The documents open without their bookmarks.
            _logger.LogError(ex, "Could not load the bookmarks.");
        }
    }

    /// <summary>
    /// The Keep bookmarks preference (D10). Off deletes the bookmarks file and stops writing it;
    /// the bookmarks in memory stay for the session. On writes them at once.
    /// </summary>
    public async Task SetKeepBookmarksAsync(bool keep)
    {
        if (_settings.Current.KeepBookmarks != keep)
        {
            _settings.Update(s => s with { KeepBookmarks = keep });
        }

        try
        {
            await _bookmarks.SetKeepingAsync(keep).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The preference is recorded either way; the store tries the file again at its
            // next write or at the next launch.
            _logger.LogWarning(ex, "The bookmarks file could not be {Action}.", keep ? "written" : "deleted");
        }
    }

    private async Task RefreshBookmarkPresenceAsync()
    {
        try
        {
            await _bookmarks.RefreshPresenceAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not look up which bookmarked files are missing.");
        }
    }

    private void AttachBookmarksHost(IPreviewHost host)
    {
        host.BookmarksChanged += OnBookmarksReported;
        host.BookmarksDisplaced += OnBookmarksDisplaced;
        host.BookmarkStatusReported += OnBookmarkStatusReported;
        host.BookmarkBoundaryReached += OnBookmarkBoundaryReached;
        host.BookmarkArrived += OnBookmarkArrived;
    }

    /// <summary>
    /// Each tab's key as last seen, so the report a tab sends as it closes can still be filed
    /// once its document has left the workspace. That last report takes the entry with it; a tab
    /// that closed with nothing waiting leaves a few bytes here until the session ends.
    /// </summary>
    private readonly Dictionary<Guid, string> _bookmarkKeysOfTabs = [];

    private string KeyOf(MarkdownDocument document) => _bookmarks.KeyFor(document.Path, document.Id);

    /// <summary>The open document whose bookmarks are filed under this key, if any.</summary>
    private MarkdownDocument? OpenDocumentFor(string key) =>
        _workspace.Documents.FirstOrDefault(document =>
            string.Equals(KeyOf(document), key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Puts a document's bookmarks on its new tab: opened, opened again, or every tab after the
    /// page was rebuilt (D4). Its text may have changed while it was closed, so each bookmark looks
    /// for its line by the text it last saw there.
    /// </summary>
    private async Task RestoreBookmarksAsync(Guid documentId, string text)
    {
        if (_host is null || _workspace.Find(documentId) is not { } document)
        {
            return;
        }

        string key = KeyOf(document);
        _bookmarkKeysOfTabs[documentId] = key;

        // A new tab counts its generations from zero; the old count would refuse all it says.
        _bookmarks.RestartGenerations(key);

        IReadOnlyList<Bookmark> stored = _bookmarks.MarksOf(key);

        if (stored.Count == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<Bookmark> found = BookmarkRelocator.Find(text, stored);

            if (!found.SequenceEqual(stored))
            {
                _bookmarks.Place(key, 0, found);
            }

            await _host.SetBookmarksAsync(documentId, found).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not put back the bookmarks of {Document}.", document.DisplayName);
        }
    }

    // ------------------------------------------------------------------ what the page says

    /// <summary>
    /// The page reports where a document's bookmarks are now.
    ///
    /// Closing a tab sends the report still waiting, which arrives after the document has left
    /// the workspace. For a file it is the last word on where its bookmarks are, so it is filed
    /// under the key the tab last reported for. For an untitled document it is dropped: taking
    /// it would bring back the entry that closing the tab has just forgotten.
    /// </summary>
    private void OnBookmarksReported(object? sender, BookmarksReportedEventArgs e) =>
        _ui.Post(() => _ = TakeBookmarkReportAsync(e));

    private async Task TakeBookmarkReportAsync(BookmarksReportedEventArgs e)
    {
        try
        {
            string key;

            if (_workspace.Find(e.DocumentId) is { } document)
            {
                key = KeyOf(document);
                _bookmarkKeysOfTabs[e.DocumentId] = key;
            }
            else if (_bookmarkKeysOfTabs.Remove(e.DocumentId, out string? closed)
                && !BookmarkKeys.IsUntitled(closed)
                && _bookmarks.MarksOf(closed).Count > 0)
            {
                // Only ever moves bookmarks the store still holds. A file deleted in Marqora has
                // its tab closed after its bookmarks went, and this must not bring them back; a
                // toggle is reported at once, so a closing report never adds one.
                key = closed;
            }
            else
            {
                return;
            }

            bool taken = await _bookmarks.ReportAsync(key, e.Generation, e.Marks).ConfigureAwait(true);

            if (taken && e.Toggled is { } toggled)
            {
                // A bookmark placed or taken off is the newest bookmark action, so an earlier
                // clear can no longer be undone (D15, as changed after the hand check).
                _bookmarks.EndUndoClear();
                RefreshBookmarkCommands();

                if (ReferenceEquals(StatusActionCommand, UndoClearBookmarksCommand))
                {
                    StatusActionLabel = string.Empty;
                    StatusActionCommand = null;
                }

                if (_workspace.Active?.Id == e.DocumentId)
                {
                    StatusText = toggled.Added ? $"Bookmark added, line {toggled.Line}" : "Bookmark removed";
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not keep a bookmark report.");
        }
    }

    /// <summary>
    /// A whole-document replacement hid a document's bookmarks (D4): Format, Replace All, a
    /// reload, heading numbers, carried pictures. The page sent the text from before and after, so
    /// every call site is covered without one of them having to remember anything.
    /// </summary>
    private void OnBookmarksDisplaced(object? sender, BookmarksDisplacedEventArgs e) =>
        _ui.Post(() => _ = RelocateBookmarksAsync(e));

    private async Task RelocateBookmarksAsync(BookmarksDisplacedEventArgs e)
    {
        try
        {
            if (_host is null || _workspace.Find(e.DocumentId) is not { } document)
            {
                return;
            }

            IReadOnlyList<Bookmark> placed = BookmarkRelocator.Map(e.TextBefore, e.TextAfter, e.Marks);

            // Recorded first, with the guessed ones marked: the page's report back carries no
            // moved flags, and the store keeps the ones it holds while their lines are unchanged.
            _bookmarks.Place(KeyOf(document), e.Generation, placed);

            await _host.SetBookmarksAsync(e.DocumentId, placed, e.Generation).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not put the bookmarks back after a replacement.");
        }
    }

    private void OnBookmarkStatusReported(object? sender, BookmarkStatusEventArgs e) => _ui.Post(() =>
    {
        if (_workspace.Active?.Id != e.DocumentId)
        {
            return;
        }

        StatusText = e.Status switch
        {
            BookmarkStatus.None => "No bookmarks in this document",
            BookmarkStatus.Wrapped => e.Forward ? "Wrapped to the first bookmark" : "Wrapped to the last bookmark",
            BookmarkStatus.ToggleInPreview => "Switch to Source or Split to place a bookmark",
            _ => StatusText,
        };
    });

    private void OnBookmarkArrived(object? sender, BookmarkArrivedEventArgs e) => _ui.Post(() =>
    {
        if (_workspace.Find(e.DocumentId) is not { } document)
        {
            return;
        }

        string key = KeyOf(document);

        // Gone to, so its line is settled: a guessed bookmark stops saying so.
        _bookmarks.Arrived(key, e.Id);
        CurrentBookmark = new BookmarkPlace(key, e.Id);
    });

    private void OnBookmarkBoundaryReached(object? sender, BookmarkBoundaryEventArgs e) =>
        _ui.Post(() => _ = StepAcrossFilesAsync(e.DocumentId, e.Forward));

    /// <summary>
    /// The store changed: what the commands offer may have, and the current bookmark may be gone.
    /// Raised from any thread.
    /// </summary>
    private void OnBookmarkStoreChanged(object? sender, EventArgs e) => _ui.Post(() =>
    {
        RefreshBookmarkCommands();

        if (CurrentBookmark is { } current
            && !_bookmarks.MarksOf(current.Key).Any(mark => mark.Id == current.Id))
        {
            CurrentBookmark = null;
        }
    });

    // ------------------------------------------------------------------ moving between files

    /// <summary>
    /// Next or Previous Bookmark in All Files ran out of bookmarks in the document in front (D6):
    /// on to the next file in window order that can be brought up, opening it if it is closed,
    /// at most once round. A file known to be missing is skipped without trying it, and so is one
    /// that fails to open. With nowhere else to go, round this document again.
    /// </summary>
    private async Task StepAcrossFilesAsync(Guid? fromDocument, bool forward)
    {
        if (_host is null)
        {
            return;
        }

        try
        {
            MarkdownDocument? from = fromDocument is { } id ? _workspace.Find(id) : null;
            string? fromKey = from is null ? null : KeyOf(from);

            foreach (string key in BookmarkOrder.Lap(_bookmarks.Sorted, fromKey, forward))
            {
                if (await BringForwardAsync(key).ConfigureAwait(true) is { } arrived)
                {
                    RevealBookmarkEndAfterChain(arrived, first: forward);
                    return;
                }
            }

            if (from is not null && fromKey is not null && _bookmarks.MarksOf(fromKey).Count > 0)
            {
                await _host.RevealBookmarkEndAsync(from.Id, first: forward).ConfigureAwait(true);
                StatusText = forward ? "Wrapped to the first bookmark" : "Wrapped to the last bookmark";
                return;
            }

            StatusText = "No bookmarks to go to";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not move to the bookmarks of another file.");
        }
    }

    /// <summary>
    /// Puts a file with bookmarks in front: its tab if it is open, or the file opened if it can be.
    /// Answers its document id, or null to skip it.
    /// </summary>
    private async Task<Guid?> BringForwardAsync(string key)
    {
        if (OpenDocumentFor(key) is { } open)
        {
            if (_workspace.Active?.Id != open.Id)
            {
                _workspace.Activate(open.Id);
            }

            return open.Id;
        }

        // An untitled entry belongs to a tab; with the tab gone there is nothing to open. A file
        // known to be missing is not tried: on an unreachable share the try alone can hang.
        if (BookmarkKeys.IsUntitled(key) || _bookmarks.PresenceOf(key) != FilePresence.Present)
        {
            return null;
        }

        try
        {
            MarkdownDocument opened = await _workspace.OpenAsync(key).ConfigureAwait(true);
            await _recent.AddAsync(key).ConfigureAwait(true);
            return opened.Id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            _logger.LogInformation(ex, "Skipped a file with bookmarks that would not open.");
            return null;
        }
    }

    /// <summary>
    /// Queued behind whatever bringing the file forward queued, as Find All's jump is: the page
    /// drops a request aimed at a tab it has not been given or switched to yet.
    /// </summary>
    private void RevealBookmarkEndAfterChain(Guid documentId, bool first) =>
        _ui.Post(() => _workspaceChain = RevealBookmarkEndAfterAsync(_workspaceChain, documentId, first));

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task RevealBookmarkEndAfterAsync(Task previous, Guid documentId, bool first)
    {
        await previous.ConfigureAwait(true);

        if (_host is null || _workspace.Find(documentId) is null)
        {
            return;
        }

        try
        {
            await _host.RevealBookmarkEndAsync(documentId, first).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to a bookmark in another file.");
        }
    }

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Toggle Bookmark, on the caret's line. Grayed in Preview view (D16): the editor is hidden
    /// there, and the caret nobody can see may be on line 1. Not gated on read-only, because a
    /// bookmark is not a change to the text.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanToggleBookmark))]
    private Task ToggleBookmarkAsync() => _host?.ToggleBookmarkAsync() ?? Task.CompletedTask;

    private bool CanToggleBookmark() => HasContent && ViewMode != ViewMode.Preview;

    /// <summary>
    /// Ctrl+F2 from the window's accelerator. In Preview view it says where a bookmark can be
    /// placed, as the webshell does for the same key, rather than doing nothing (D16).
    /// </summary>
    public void ToggleBookmarkFromKey()
    {
        if (ViewMode == ViewMode.Preview && HasContent)
        {
            StatusText = "Switch to Source or Split to place a bookmark";
        }
        else if (ToggleBookmarkCommand.CanExecute(null))
        {
            ToggleBookmarkCommand.Execute(null);
        }
    }

    [RelayCommand(CanExecute = nameof(HasContent))]
    private Task NextBookmarkAsync() => _host?.GotoBookmarkAsync(forward: true, crossFiles: false) ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasContent))]
    private Task PreviousBookmarkAsync() => _host?.GotoBookmarkAsync(forward: false, crossFiles: false) ?? Task.CompletedTask;

    /// <summary>
    /// Offered whenever any file has a bookmark, from any tab or none: from a tab without
    /// bookmarks, Next goes to the first file's first and Previous to the last file's last (D6).
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasAnyBookmarks))]
    private Task NextBookmarkInAllFilesAsync() => GotoAcrossFilesAsync(forward: true);

    [RelayCommand(CanExecute = nameof(HasAnyBookmarks))]
    private Task PreviousBookmarkInAllFilesAsync() => GotoAcrossFilesAsync(forward: false);

    private Task GotoAcrossFilesAsync(bool forward)
    {
        if (_host is null)
        {
            return Task.CompletedTask;
        }

        // With a document in front, the page goes on within it first and says when it runs out.
        return _workspace.Active is null
            ? StepAcrossFilesAsync(null, forward)
            : _host.GotoBookmarkAsync(forward, crossFiles: true);
    }

    private bool HasAnyBookmarks() => _bookmarks.Sorted.Count > 0;

    private bool ActiveDocumentHasBookmarks() =>
        _workspace.Active is { } document && _bookmarks.MarksOf(KeyOf(document)).Count > 0;

    /// <summary>Clear Bookmarks in Document (Ctrl+Shift+F2), guarded by Undo rather than a question (D15).</summary>
    [RelayCommand(CanExecute = nameof(ActiveDocumentHasBookmarks))]
    private async Task ClearDocumentBookmarksAsync()
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        int count = await _bookmarks.ClearFileAsync(KeyOf(document)).ConfigureAwait(true);

        if (_host is not null && _shellTabs.Contains(document.Id))
        {
            await _host.ClearBookmarksAsync(document.Id).ConfigureAwait(true);
        }

        AnnounceBookmarksCleared(count);
    }

    /// <summary>Clear All Bookmarks: every file's, open or not.</summary>
    [RelayCommand(CanExecute = nameof(HasAnyBookmarks))]
    private async Task ClearAllBookmarksAsync()
    {
        int count = await _bookmarks.ClearAllAsync().ConfigureAwait(true);

        if (_host is not null)
        {
            foreach (MarkdownDocument document in _workspace.Documents.Where(document => _shellTabs.Contains(document.Id)))
            {
                await _host.ClearBookmarksAsync(document.Id).ConfigureAwait(true);
            }
        }

        AnnounceBookmarksCleared(count);
    }

    /// <summary>
    /// Undo Clear Bookmarks, from the status link or the menu. What comes back is merged with
    /// anything bookmarked since; in an open document each bookmark looks for its line by its text,
    /// in case the line moved while it was cleared.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUndoClearBookmarks))]
    private async Task UndoClearBookmarksAsync()
    {
        IReadOnlyList<BookmarkFile> restored = await _bookmarks.UndoClearAsync().ConfigureAwait(true);

        if (restored.Count == 0)
        {
            return;
        }

        foreach (BookmarkFile file in restored)
        {
            if (_host is null || OpenDocumentFor(file.Key) is not { } open || !_shellTabs.Contains(open.Id))
            {
                continue;
            }

            IReadOnlyList<Bookmark> found = BookmarkRelocator.Find(open.Text, file.Marks);

            if (!found.SequenceEqual(file.Marks))
            {
                _bookmarks.Place(file.Key, 0, found);
            }

            await _host.SetBookmarksAsync(open.Id, found).ConfigureAwait(true);
        }

        StatusText = "Bookmarks restored";
    }

    private bool CanUndoClearBookmarks() => _bookmarks.CanUndoClear;

    private void AnnounceBookmarksCleared(int count)
    {
        if (count == 0)
        {
            StatusText = "No bookmarks to clear";
            return;
        }

        // The text first: setting it clears any link the last message carried.
        StatusText = count == 1 ? "1 bookmark cleared" : $"{count} bookmarks cleared";
        StatusActionLabel = "Undo";
        StatusActionCommand = UndoClearBookmarksCommand;
        RefreshBookmarkCommands();
    }

    /// <summary>
    /// The commands whose answer comes from the store or the document in front. The ones that
    /// read only <see cref="HasContent"/> or <see cref="ViewMode"/> are raised from those.
    /// </summary>
    private void RefreshBookmarkCommands()
    {
        NextBookmarkInAllFilesCommand.NotifyCanExecuteChanged();
        PreviousBookmarkInAllFilesCommand.NotifyCanExecuteChanged();
        ClearDocumentBookmarksCommand.NotifyCanExecuteChanged();
        ClearAllBookmarksCommand.NotifyCanExecuteChanged();
        UndoClearBookmarksCommand.NotifyCanExecuteChanged();

        // The same moments change what the Bookmarks window shows: the document in front, which
        // files are open, and what the store holds.
        _bookmarksWindowStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ the Bookmarks window (WP-6)

    /// <summary>Show Bookmarks… (Alt+7): the one Bookmarks window, raised if it is already open.</summary>
    [RelayCommand]
    private void ShowBookmarks() => _bookmarksWindow.Show(this);

    /// <summary>Closes the window for real as the application exits; hidden is still open.</summary>
    public void CloseBookmarksWindow() => _bookmarksWindow.Shutdown();

    partial void OnCurrentBookmarkChanged(BookmarkPlace? value) =>
        _bookmarksWindowStateChanged?.Invoke(this, EventArgs.Empty);

    private EventHandler? _bookmarksWindowStateChanged;

    event EventHandler? IBookmarksWindowHost.BookmarksWindowStateChanged
    {
        add => _bookmarksWindowStateChanged += value;
        remove => _bookmarksWindowStateChanged -= value;
    }


    (string Key, string Id)? IBookmarksWindowHost.CurrentBookmark =>
        CurrentBookmark is { } current ? (current.Key, current.Id) : null;

    bool IBookmarksWindowHost.IsBookmarkFileOpen(string key) => OpenDocumentFor(key) is not null;

    string IBookmarksWindowHost.BookmarkFileName(string key) => BookmarkFileName(key);

    /// <summary>An open document's own title, so an untitled tab reads as it does on its tab.</summary>
    private string BookmarkFileName(string key) =>
        OpenDocumentFor(key)?.DisplayName
            ?? (BookmarkKeys.IsUntitled(key) ? "Untitled" : Path.GetFileName(key));

    void IBookmarksWindowHost.GoToBookmark(string key, string id, bool focusEditor) =>
        _ = GoToBookmarkAsync(key, id, focusEditor);

    void IBookmarksWindowHost.RemoveBookmark(string key, string id) => _ = RemoveBookmarkAsync(key, id);

    void IBookmarksWindowHost.RemoveBookmarksOf(string key) => _ = RemoveBookmarksOfAsync(key);

    void IBookmarksWindowHost.RemoveMissingBookmarks() => _ = RemoveMissingBookmarksAsync();


    void IBookmarksWindowHost.ClearAllBookmarks()
    {
        if (ClearAllBookmarksCommand.CanExecute(null))
        {
            ClearAllBookmarksCommand.Execute(null);
        }
    }

    void IBookmarksWindowHost.StepBookmark(bool forward)
    {
        IAsyncRelayCommand command = forward ? NextBookmarkCommand : PreviousBookmarkCommand;

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    /// <summary>
    /// A row of the Bookmarks window: its file brought forward, opened if it is closed, then the
    /// bookmark gone to by id, where the source pane has it now (D2). Queued behind the workspace
    /// chain, because the page drops a request aimed at a tab it has not been given yet.
    /// </summary>
    private async Task GoToBookmarkAsync(string key, string id, bool focusEditor)
    {
        if (_host is null)
        {
            return;
        }

        try
        {
            if (await BringForwardAsync(key).ConfigureAwait(true) is not { } documentId)
            {
                StatusText = CannotBringForward(key);
                return;
            }

            _ui.Post(() => _workspaceChain = RevealBookmarkAfterAsync(_workspaceChain, documentId, id, focusEditor));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to a bookmark from the Bookmarks window.");
        }
    }

    /// <summary>Why a row's file could not be brought forward, for the status bar.</summary>
    private string CannotBringForward(string key)
    {
        string name = BookmarkFileName(key);

        return BookmarkKeys.IsUntitled(key)
            ? $"{name} was closed without being saved"
            : _bookmarks.PresenceOf(key) switch
            {
                FilePresence.NotFound => $"{name} can't be found",
                FilePresence.NotReachable => $"{name} can't be reached right now",
                _ => $"{name} could not be opened",
            };
    }

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task RevealBookmarkAfterAsync(Task previous, Guid documentId, string id, bool focusEditor)
    {
        await previous.ConfigureAwait(true);

        if (_host is null || _workspace.Find(documentId) is null)
        {
            return;
        }

        try
        {
            await _host.RevealBookmarkAsync(documentId, id).ConfigureAwait(true);

            // Enter and a double-click hand the keyboard over: to the pane being read.
            if (focusEditor)
            {
                await _host
                    .FocusPaneAsync(ViewMode == ViewMode.Preview ? EditorPane.Preview : EditorPane.Source)
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to a bookmark from the Bookmarks window.");
        }
    }

    /// <summary>
    /// The row's Delete. The store forgets it at once, so the window agrees straight away; an open
    /// document's source pane is told as well, by id, and its report back agrees with the store.
    /// Nothing to undo, as with taking one off in the gutter.
    /// </summary>
    private async Task RemoveBookmarkAsync(string key, string id)
    {
        try
        {
            if (!await _bookmarks.RemoveAsync(key, id).ConfigureAwait(true))
            {
                return;
            }

            if (_host is not null && OpenDocumentFor(key) is { } open && _shellTabs.Contains(open.Id))
            {
                await _host.RemoveBookmarkAsync(open.Id, id).ConfigureAwait(true);
            }

            StatusText = "Bookmark removed";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove a bookmark.");
        }
    }

    /// <summary>A file heading's Remove: that file's bookmarks, open or not, with Undo (D15).</summary>
    private async Task RemoveBookmarksOfAsync(string key)
    {
        try
        {
            int count = await _bookmarks.ClearFileAsync(key).ConfigureAwait(true);
            await ClearOpenPagesAsync([key]).ConfigureAwait(true);
            AnnounceBookmarksCleared(count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove a file's bookmarks.");
        }
    }

    /// <summary>
    /// Remove Missing: every file known to be gone, never one only out of reach (D11), with Undo.
    /// A file gone from under an open tab has its marks taken off the tab too.
    /// </summary>
    private async Task RemoveMissingBookmarksAsync()
    {
        try
        {
            List<string> gone =
            [
                .. _bookmarks.Sorted
                    .Select(file => file.Key)
                    .Where(key => !BookmarkKeys.IsUntitled(key) && _bookmarks.PresenceOf(key) == FilePresence.NotFound),
            ];

            int count = await _bookmarks.RemoveMissingAsync().ConfigureAwait(true);
            await ClearOpenPagesAsync(gone).ConfigureAwait(true);
            AnnounceBookmarksCleared(count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove the bookmarks of missing files.");
        }
    }

    private async Task ClearOpenPagesAsync(IEnumerable<string> keys)
    {
        if (_host is null)
        {
            return;
        }

        foreach (string key in keys)
        {
            if (OpenDocumentFor(key) is { } open && _shellTabs.Contains(open.Id))
            {
                await _host.ClearBookmarksAsync(open.Id).ConfigureAwait(true);
            }
        }
    }
}
