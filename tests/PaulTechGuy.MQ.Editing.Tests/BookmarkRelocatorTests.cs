// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Editing.Tests;

/// <summary>Putting bookmarks back on their lines (docs/Bookmarks-Plan.md, D4 and WP-1).</summary>
public class BookmarkRelocatorTests
{
    private static Bookmark Mark(string id, int line, string text, bool moved = false) => new(id, line, text, moved);

    private static string Doc(params string[] lines) => string.Join('\n', lines);

    // ---- Map: the whole document replaced ----

    [Fact]
    public void Map_LinesInsertedAbove_FollowsItsLine()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("a", "b", "c"),
            Doc("x", "y", "a", "b", "c"),
            [Mark("1", 3, "c")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 5, "c"));
    }

    [Fact]
    public void Map_DuplicateRulesWithLinesInsertedBetween_KeepsItsOwnRule()
    {
        // A search by text from line 4 would land on the first rule, two lines up; the diff knows
        // the bookmarked rule is the second one, now three lines down.
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("# T", "---", "A", "---", "B", "---", "C"),
            Doc("# T", "---", "A", "A2", "A3", "A4", "---", "B", "---", "C"),
            [Mark("1", 4, "---")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 7, "---"));
    }

    [Fact]
    public void Map_RealignedTableRow_FindsTheSameRow()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("| a | b |", "|---|---|", "| long cell | x |"),
            Doc("| a         | b   |", "| --------- | --- |", "| long cell | x   |"),
            [Mark("1", 3, "| long cell | x |"), Mark("2", 1, "| a | b |")]);

        result.ShouldBe([Mark("1", 3, "| long cell | x   |"), Mark("2", 1, "| a         | b   |")]);
    }

    [Fact]
    public void Map_LineInsideChangedStretch_FindsItsTextThere()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("top", "one", "two", "three", "end"),
            Doc("top", "ONE", "new", "two", "THREE", "end"),
            [Mark("1", 3, "two")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 4, "two"));
    }

    [Fact]
    public void Map_LineRewrittenBeyondRecognition_TakesTheStretchStartAndIsMoved()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("top", "one", "two", "end"),
            Doc("top", "uno", "dos", "end"),
            [Mark("1", 3, "two")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "uno", moved: true));
    }

    [Fact]
    public void Map_DeletedLines_GoToTheLineThatFollowedAndAreMoved()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("a", "b", "c", "d"),
            Doc("a", "d"),
            [Mark("1", 2, "b")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "d", moved: true));
    }

    [Fact]
    public void Map_DeletedAtTheEnd_GoesToTheLastLine()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("a", "b", "c"),
            Doc("a"),
            [Mark("1", 3, "c")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 1, "a", moved: true));
    }

    [Fact]
    public void Map_TwoMarksColliding_NeitherIsDroppedAndTheEarlierKeepsTheLine()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("a", "b", "c", "d"),
            Doc("a", "X", "d"),
            [Mark("1", 2, "b"), Mark("2", 3, "c")]);

        result.ShouldBe([Mark("1", 2, "X", moved: true), Mark("2", 3, "d", moved: true)]);
    }

    [Fact]
    public void Map_Collision_NeverPushesAnUnchangedLineOff()
    {
        // The guess is listed first, but the bookmark on the unchanged "d" keeps its line.
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            Doc("a", "b", "c", "d"),
            Doc("a", "X", "d"),
            [Mark("1", 2, "b"), Mark("2", 3, "c"), Mark("3", 4, "d")]);

        result.ShouldBe(
        [
            Mark("1", 2, "X", moved: true),
            Mark("2", 1, "a", moved: true),
            Mark("3", 3, "d"),
        ]);
    }

    [Fact]
    public void Map_CrlfToLf_IsNotAChange()
    {
        IReadOnlyList<Bookmark> result = BookmarkRelocator.Map(
            "a\r\nb\r\nc",
            "a\nb\nc",
            [Mark("1", 2, "b")]);

        result.ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "b"));
    }

    [Fact]
    public void Map_EmptyDocument_KeepsTheBookmarkOnItsOneLine()
    {
        BookmarkRelocator.Map(string.Empty, string.Empty, [Mark("1", 1, string.Empty)])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 1, string.Empty));

        BookmarkRelocator.Map(Doc("a", "b"), string.Empty, [Mark("1", 2, "b")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 1, string.Empty, moved: true));
    }

    [Fact]
    public void Map_AlreadyMoved_StaysMovedOnAnUnchangedLine()
    {
        BookmarkRelocator.Map(Doc("a", "b"), Doc("x", "a", "b"), [Mark("1", 2, "b", moved: true)])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 3, "b", moved: true));
    }

    // ---- Find: a file opened again ----

    [Fact]
    public void Find_SameLine_StaysAndIsNotMoved()
    {
        BookmarkRelocator.Find(Doc("a", "b", "c"), [Mark("1", 2, "b")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "b"));
    }

    [Fact]
    public void Find_LineShifted_TakesTheNearestEqualLine()
    {
        BookmarkRelocator.Find(Doc("b", "x", "y", "a", "b", "c"), [Mark("1", 4, "b")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 5, "b"));
    }

    [Fact]
    public void Find_WhitespaceChanged_MatchesOnceCollapsed()
    {
        BookmarkRelocator.Find(Doc("a", "|  b  |  c |"), [Mark("1", 5, "| b | c |")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "|  b  |  c |"));
    }

    [Fact]
    public void Find_NotFound_KeepsTheLineAndIsMoved()
    {
        BookmarkRelocator.Find(Doc("a", "b", "c"), [Mark("1", 2, "gone")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "b", moved: true));
    }

    [Fact]
    public void Find_BlankLine_MatchesOnlyInPlace()
    {
        string text = Doc("a", string.Empty, "b", string.Empty, "c");

        BookmarkRelocator.Find(text, [Mark("1", 2, string.Empty)])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, string.Empty));

        BookmarkRelocator.Find(text, [Mark("1", 3, string.Empty)])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 3, "b", moved: true));
    }

    [Fact]
    public void Find_DocumentShrunkBelowTheMark_GoesToTheLastLine()
    {
        BookmarkRelocator.Find(Doc("a", "b"), [Mark("1", 10, "q")])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, "b", moved: true));
    }

    [Fact]
    public void Find_TwoMarksOnOneLine_SecondGoesToTheNearestFreeLine()
    {
        BookmarkRelocator.Find(Doc("a", "b", "c"), [Mark("1", 2, "b"), Mark("2", 7, "b")])
            .ShouldBe([Mark("1", 2, "b"), Mark("2", 3, "c", moved: true)]);
    }

    [Fact]
    public void Find_LongLineStoredCut_StillMatchesItsLine()
    {
        string longLine = new string('x', 150) + " " + new string('y', 150);
        string stored = longLine[..Bookmark.TextLimit];

        BookmarkRelocator.Find(Doc("a", longLine, "b", "c"), [Mark("1", 4, stored)])
            .ShouldHaveSingleItem().ShouldBe(Mark("1", 2, longLine));
    }

    // ---- Lines are counted as the source pane counts them ----

    [Theory]
    [InlineData("", new[] { "" })]
    [InlineData("a", new[] { "a" })]
    [InlineData("a\n", new[] { "a", "" })]
    [InlineData("a\r\nb\rc\nd", new[] { "a", "b", "c", "d" })]
    [InlineData("\r\n\r\n", new[] { "", "", "" })]
    public void Lines_CountLikeTheSourcePane(string text, string[] expected) =>
        BookmarkRelocator.Lines(text).ShouldBe(expected);
}
