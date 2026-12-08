// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>The order of the Bookmarks window and of moving between files (docs/Bookmarks-Plan.md, D6 and D8).</summary>
public class BookmarkOrderTests
{
    private static BookmarkFile File(string key, long sequence, params int[] lines) =>
        new(key, sequence, [.. lines.Select(line => new Bookmark($"{key}{line}", line, $"line {line}"))]);

    private static string[] Keys(IEnumerable<BookmarkFile> files) => [.. files.Select(file => file.Key)];

    [Fact]
    public void Sorted_FilesByFirstBookmarked_LinesTopDown_EmptyFilesLeftOut()
    {
        IReadOnlyList<BookmarkFile> sorted = BookmarkOrder.Sorted(
        [
            File("c", 3, 9, 2),
            File("a", 1, 40, 5, 12),
            File("empty", 2),
        ]);

        Keys(sorted).ShouldBe(["a", "c"]);
        sorted[0].Marks.Select(mark => mark.Line).ShouldBe([5, 12, 40]);
        sorted[1].Marks.Select(mark => mark.Line).ShouldBe([2, 9]);
    }

    [Fact]
    public void Sorted_FileBookmarkedAgainAfterItsLastWent_GoesToTheEnd()
    {
        // "a" lost its last bookmark and was bookmarked again, so the store gave it a new number.
        Keys(BookmarkOrder.Sorted([File("a", 4, 1), File("b", 2, 1), File("c", 3, 1)]))
            .ShouldBe(["b", "c", "a"]);
    }

    [Fact]
    public void Sorted_UndoneClearRestoringTheSequence_PutsTheFileBack()
    {
        // "b" was cleared, "d" was bookmarked after, and the clear was undone with "b"'s number.
        Keys(BookmarkOrder.Sorted([File("a", 1, 1), File("c", 3, 1), File("d", 4, 1), File("b", 2, 7)]))
            .ShouldBe(["a", "b", "c", "d"]);
    }

    [Fact]
    public void Lap_Next_GoesOnAndRoundWithoutTheCurrentFile()
    {
        IReadOnlyList<BookmarkFile> sorted = BookmarkOrder.Sorted([File("a", 1, 1), File("b", 2, 1), File("c", 3, 1), File("d", 4, 1)]);

        BookmarkOrder.Lap(sorted, "c", forward: true).ShouldBe(["d", "a", "b"]);
        BookmarkOrder.Lap(sorted, "c", forward: false).ShouldBe(["b", "a", "d"]);
    }

    [Fact]
    public void Lap_FromAFileWithNoBookmarks_NextStartsAtTheFirstAndPreviousAtTheLast()
    {
        IReadOnlyList<BookmarkFile> sorted = BookmarkOrder.Sorted([File("a", 1, 1), File("b", 2, 1)]);

        BookmarkOrder.Lap(sorted, "other", forward: true).ShouldBe(["a", "b"]);
        BookmarkOrder.Lap(sorted, null, forward: false).ShouldBe(["b", "a"]);
    }

    [Fact]
    public void Lap_OnlyFileIsTheCurrentOne_HasNowhereToGo()
    {
        BookmarkOrder.Lap(BookmarkOrder.Sorted([File("a", 1, 1)]), "a", forward: true).ShouldBeEmpty();
    }
}
