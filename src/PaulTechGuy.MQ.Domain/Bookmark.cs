// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// One bookmarked line (docs/Bookmarks-Plan.md, D2).
///
/// <paramref name="Id"/> is what the host and the source pane name a bookmark by. A line number
/// is only where the bookmark was last reported, and typing moves it; navigation and the
/// Bookmarks window ask the source pane where an id is now.
///
/// <paramref name="Text"/> is the line as last seen, which is how a bookmark finds its line again
/// in a file that changed while it was closed. <paramref name="Moved"/> says the line could not be
/// found exactly and the bookmark sits on its best guess; the window shows it, and arriving at the
/// bookmark or editing its line clears it.
/// </summary>
/// <param name="Id">Stable for the bookmark's life, across sessions.</param>
/// <param name="Line">One-based, as the source pane counts.</param>
/// <param name="Text">The line's text as last seen, without its ending.</param>
/// <param name="Moved">True when the bookmark is on a best guess rather than its own line.</param>
public sealed record Bookmark(string Id, int Line, string Text, bool Moved = false)
{
    /// <summary>
    /// The most of a line's text that is written to disk. Enough to find a line again; a longer
    /// line is matched by how it starts (<see cref="Matches"/>).
    /// </summary>
    public const int TextLimit = 200;

    /// <summary>
    /// A line's text as a bookmark keeps it: cut at <see cref="TextLimit"/>. Everything that stores
    /// a bookmark's text cuts it the same way, the source pane included, so that one stored long
    /// line still <see cref="Matches"/> the report that comes back for it.
    /// </summary>
    public static string Cut(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text.Length > TextLimit ? text[..TextLimit] : text;
    }

    /// <summary>
    /// Whether a line is the one <paramref name="stored"/> remembers: the same text, or for text cut
    /// at <see cref="TextLimit"/>, a line that starts with it.
    /// </summary>
    public static bool Matches(string line, string stored)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(stored);

        return stored.Length >= TextLimit
            ? line.StartsWith(stored, StringComparison.Ordinal)
            : string.Equals(line, stored, StringComparison.Ordinal);
    }
}

/// <summary>
/// The bookmarks of one file, or of one untitled document (D2, D8).
///
/// <paramref name="Key"/> is the normalized path, or the document id of an untitled document.
/// <paramref name="Sequence"/> is when the file got its first bookmark, which is the order of the
/// Bookmarks window and of moving between files; see <see cref="BookmarkOrder"/>.
/// </summary>
public sealed record BookmarkFile(string Key, long Sequence, IReadOnlyList<Bookmark> Marks);
