// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Repositories;

/// <summary>
/// On-disk envelope for the bookmarks (docs/Bookmarks-Plan.md, D1). The schema version lets a
/// future release migrate an older file instead of silently discarding it.
///
/// Ordinary setters rather than <c>init</c>, for the reason <see cref="DocumentPinsDocument"/>
/// gives: a key absent from the file must keep its initializer.
/// </summary>
internal sealed record BookmarksDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The sequence number the next newly bookmarked file gets.</summary>
    public long NextSequence { get; set; } = 1;

    public List<BookmarkedFileEntry> Files { get; set; } = [];
}

/// <summary>One file's bookmarks, as written.</summary>
internal sealed record BookmarkedFileEntry
{
    public string Path { get; set; } = string.Empty;

    public long Sequence { get; set; }

    public List<BookmarkEntry> Marks { get; set; } = [];
}

/// <summary>One bookmark, as written.</summary>
internal sealed record BookmarkEntry
{
    public string Id { get; set; } = string.Empty;

    public int Line { get; set; }

    public string Text { get; set; } = string.Empty;

    public bool Moved { get; set; }
}
