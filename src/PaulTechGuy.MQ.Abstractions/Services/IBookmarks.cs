// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Services;

/// <summary>
/// Every bookmark Marqora knows about, open document or not (docs/Bookmarks-Plan.md, D2).
///
/// The source pane knows where a bookmark is <em>now</em>, because it moves with the text; this is
/// the record it reports into, and what survives the tab and the session. A file's bookmarks are
/// filed under its key (<see cref="KeyFor"/>): the normalized path, or for an untitled document its
/// id, which is never written to disk and goes with the tab.
///
/// Like the pins, the lock is never held across an await, so everything that reads can be asked
/// from the UI thread.
/// </summary>
public interface IBookmarks
{
    /// <summary>
    /// Reads the stored bookmarks. Nothing is pruned: a file that cannot be found keeps its
    /// bookmarks until somebody removes them (D11).
    /// </summary>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Raised after any change, including a refresh of <see cref="PresenceOf"/>. May come from any thread.</summary>
    event EventHandler? Changed;

    /// <summary>Every file with bookmarks, in window order (<see cref="BookmarkOrder"/>).</summary>
    IReadOnlyList<BookmarkFile> Sorted { get; }

    /// <summary>The key a document's bookmarks are filed under: its normalized path, or <see cref="BookmarkKeys.Untitled"/>.</summary>
    string KeyFor(string? path, Guid documentId);

    /// <summary>The bookmarks of one file, earliest made first; empty when it has none.</summary>
    IReadOnlyList<Bookmark> MarksOf(string key);

    /// <summary>
    /// What the source pane reports after the text moved its bookmarks, or after a toggle.
    /// Ignored, answering false, when <paramref name="generation"/> is older than the last one seen
    /// for the key: that report was scheduled before a whole-document replacement and describes
    /// text that is gone (D2). A bookmark keeps its moved flag only while its line's text is unchanged.
    ///
    /// Written at once when a bookmark was added or removed, and otherwise on a short delay.
    /// </summary>
    Task<bool> ReportAsync(string key, int generation, IReadOnlyList<Bookmark> marks, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bookmarks the host placed itself: relocated after a replacement (D4), or found again on
    /// opening. Taken as given, moved flags included, and the generation recorded.
    /// </summary>
    void Place(string key, int generation, IReadOnlyList<Bookmark> marks);

    /// <summary>
    /// A source pane tab was made for the file, which counts generations from zero again: a file
    /// closed and opened again, or every open file after the page was rebuilt. Without this the
    /// new tab's reports would all be older than the last one seen and refused.
    /// </summary>
    void RestartGenerations(string key);

    /// <summary>A bookmark was arrived at, so its line is where it should be: clears its moved flag.</summary>
    void Arrived(string key, string id);

    /// <summary>
    /// Removes one bookmark, from the Bookmarks window's Delete: as the gutter's toggle would, with
    /// nothing to undo. Answers false when it was already gone. For an open document the source
    /// pane is told as well, and its report back agrees.
    /// </summary>
    Task<bool> RemoveAsync(string key, string id, CancellationToken cancellationToken = default);

    /// <summary>Clears one file's bookmarks; answers how many went. Undo Clear can bring them back (D15).</summary>
    Task<int> ClearFileAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Clears every bookmark; answers how many went. Undo Clear can bring them back.</summary>
    Task<int> ClearAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears the bookmarks of every file known to be <see cref="FilePresence.NotFound"/>, never one
    /// that is only <see cref="FilePresence.NotReachable"/> (D11). Answers how many went.
    /// </summary>
    Task<int> RemoveMissingAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether a clear is held that <see cref="UndoClearAsync"/> can put back.</summary>
    bool CanUndoClear { get; }

    /// <summary>
    /// Puts back what the last clear took, merged with what each file holds now, each file at its
    /// old place in the order (D15). Answers the files that changed, as they now are, so open
    /// documents can be shown them.
    /// </summary>
    Task<IReadOnlyList<BookmarkFile>> UndoClearAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of the last clear, so <see cref="UndoClearAsync"/> has nothing to put back. Undo
    /// Clear undoes the last bookmark action only: a bookmark placed or taken off since the clear
    /// ends it, so an undo much later cannot bring back bookmarks long forgotten.
    /// <see cref="RemoveAsync"/> ends it itself; a toggle in the source pane reaches the store as a
    /// report, which cannot tell a toggle from an edit, so the caller says so here.
    /// </summary>
    void EndUndoClear();

    /// <summary>Drops an untitled document's bookmarks when its tab closes. Nothing to undo.</summary>
    void Forget(string key);

    /// <summary>
    /// Save As (D12): the document's bookmarks move from <paramref name="fromKey"/> to the new path,
    /// replacing whatever that path had; their lines belong to text that no longer exists.
    /// </summary>
    Task SaveAsAsync(string fromKey, string toPath, CancellationToken cancellationToken = default);

    /// <summary>The first half of carrying bookmarks through a rename made in Marqora; call while the old path exists.</summary>
    PreparedMove PrepareMove(string from);

    /// <summary>The second half, once the file or folder is at <paramref name="destination"/>.</summary>
    Task CompleteMoveAsync(PreparedMove prepared, string destination, CancellationToken cancellationToken = default);

    /// <summary>Removes the bookmarks of everything at this path or below it, after a delete made in Marqora.</summary>
    Task RemoveUnderAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a file can be found, as last looked up. Never touches the disk, so it is safe on the
    /// UI thread and from navigation; <see cref="FilePresence.Present"/> until looked up.
    /// </summary>
    FilePresence PresenceOf(string key);

    /// <summary>
    /// Looks up every file's presence away from the UI thread, asking each drive or share at most
    /// once every thirty seconds, then raises <see cref="Changed"/> if anything differs.
    /// </summary>
    Task RefreshPresenceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The preference (D10). Turned off, the file is deleted and nothing more is written, while
    /// this session's bookmarks stay; turned on, the set is written at once.
    /// </summary>
    Task SetKeepingAsync(bool keep, CancellationToken cancellationToken = default);

    /// <summary>Writes any change still waiting on the delay. Called at shutdown.</summary>
    Task FlushAsync(CancellationToken cancellationToken = default);
}
