// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// The one order bookmarks are listed and visited in (docs/Bookmarks-Plan.md, D8): files by when
/// they got their first bookmark, and each file's bookmarks from the top down. The Bookmarks
/// window lists in this order and Next and Previous Bookmark in All Files move in it, so the keys
/// always go where the window says they will.
///
/// A file's sequence number is handed out by the store from a counter that only rises. That is
/// what puts a file bookmarked again, after its last bookmark went, at the end of the list; and
/// what lets an undone clear put a file back exactly where it was, since no other file can have
/// been given its number in the meantime.
/// </summary>
public static class BookmarkOrder
{
    /// <summary>The files that have bookmarks, in window order, each with its bookmarks top down.</summary>
    public static IReadOnlyList<BookmarkFile> Sorted(IEnumerable<BookmarkFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return
        [
            .. files
                .Where(file => file.Marks.Count > 0)
                .OrderBy(file => file.Sequence)
                .ThenBy(file => file.Key, StringComparer.Ordinal)
                .Select(file => file with
                {
                    Marks = [.. file.Marks.OrderBy(mark => mark.Line).ThenBy(mark => mark.Id, StringComparer.Ordinal)],
                }),
        ];
    }

    /// <summary>
    /// The files to try, in turn, when moving past the last bookmark of <paramref name="currentKey"/>
    /// (D6): the ones after it in window order, going round to the start, and never the current file
    /// itself. From a file with no bookmarks, Next starts at the first file and Previous at the last.
    /// The caller skips a file it cannot open and stops at the end of the list, so one lap at most is
    /// tried.
    /// </summary>
    /// <param name="sorted">Files in window order, as <see cref="Sorted"/> gives them.</param>
    /// <param name="currentKey">The active document's key, or null.</param>
    /// <param name="forward">True for Next, false for Previous.</param>
    public static IReadOnlyList<string> Lap(IReadOnlyList<BookmarkFile> sorted, string? currentKey, bool forward)
    {
        ArgumentNullException.ThrowIfNull(sorted);

        int count = sorted.Count;
        int at = -1;

        for (int i = 0; i < count && currentKey is not null; i++)
        {
            if (string.Equals(sorted[i].Key, currentKey, StringComparison.Ordinal))
            {
                at = i;
                break;
            }
        }

        if (at < 0)
        {
            return forward
                ? [.. sorted.Select(file => file.Key)]
                : [.. sorted.Reverse().Select(file => file.Key)];
        }

        var lap = new List<string>(count - 1);

        for (int step = 1; step < count; step++)
        {
            int index = forward ? (at + step) % count : (at - step + count) % count;
            lap.Add(sorted[index].Key);
        }

        return lap;
    }
}
