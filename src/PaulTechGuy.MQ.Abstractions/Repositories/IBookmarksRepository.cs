// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Repositories;

/// <summary>
/// Everything the bookmarks file holds: each file's bookmarks, and the counter that hands out the
/// order files were first bookmarked in (docs/Bookmarks-Plan.md, D8).
/// </summary>
/// <param name="NextSequence">The sequence number the next newly bookmarked file gets. Only ever rises.</param>
/// <param name="Files">Files with at least one bookmark, keyed by normalized path.</param>
public sealed record StoredBookmarks(long NextSequence, IReadOnlyList<BookmarkFile> Files)
{
    public static StoredBookmarks Empty { get; } = new(1, []);
}

/// <summary>
/// Persists bookmarks in the per-user data folder, beside the pins and never beside a document
/// (docs/Bookmarks-Plan.md, D1). Never throws for missing or corrupt storage: an unreadable file is
/// moved aside rather than written over, and reads as empty.
/// </summary>
public interface IBookmarksRepository
{
    Task<StoredBookmarks> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes the set. A line's text is cut at <see cref="Bookmark.TextLimit"/>.</summary>
    Task SaveAsync(StoredBookmarks bookmarks, CancellationToken cancellationToken = default);

    /// <summary>Removes the file, when the preference to keep bookmarks is turned off (D10).</summary>
    Task DeleteAsync(CancellationToken cancellationToken = default);
}
