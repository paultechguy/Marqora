// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// Puts bookmarks back on their lines after the text under them changed in a way the source pane
/// could not follow (docs/Bookmarks-Plan.md, D4).
///
/// <see cref="Map"/> is for a replacement of the whole document - Format, Replace All, a reload,
/// heading numbers - where both texts are known. <see cref="Find"/> is for a file opened again,
/// where only the bookmarks' last-seen text is known.
///
/// Both keep two promises. No two bookmarks end up on one line, and none is dropped while the
/// document has a free line to put it on. A bookmark that had to settle for a guess is marked
/// <see cref="Bookmark.Moved"/>, so the window can say so.
///
/// Lines are counted as the source pane counts them: a break is CRLF, LF or a lone CR, a text
/// ending in a break has an empty last line, and an empty text is one empty line.
/// </summary>
public static class BookmarkRelocator
{
    /// <summary>How a bookmark found its line; a better match claims a contested line first.</summary>
    private enum Match
    {
        Exact,
        SameText,
        SameWords,
        Guess,
    }

    private readonly record struct Placement(int Order, Bookmark Mark, int Target, Match Match, int Low, int High);

    /// <summary>
    /// Bookmarks after the whole document was replaced.
    ///
    /// A line diff (<see cref="LineDiff"/>) carries every unchanged line exactly to its new place,
    /// which is right even among identical lines - <c>---</c>, <c>|---|</c>, fences - where a search
    /// by text would pick the wrong one. A bookmark on a line that changed looks inside the part
    /// that replaced it: the nearest line with the same text, then the same text once runs of
    /// whitespace are collapsed (a table row Format realigned), and otherwise the first line there,
    /// marked moved. A bookmark whose lines were removed with nothing in their place goes to the line
    /// that followed them, marked moved.
    /// </summary>
    /// <param name="oldText">The document before.</param>
    /// <param name="newText">The document after.</param>
    /// <param name="marks">Bookmarks on <paramref name="oldText"/>, earliest made first; an earlier one keeps a contested line.</param>
    /// <returns>The bookmarks on <paramref name="newText"/>, in the order given, each with its new line's text.</returns>
    public static IReadOnlyList<Bookmark> Map(string oldText, string newText, IReadOnlyList<Bookmark> marks)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        ArgumentNullException.ThrowIfNull(marks);

        string[] before = Lines(oldText);
        string[] after = Lines(newText);
        IReadOnlyList<LineEdit> edits = LineDiff.Of(before, after);

        // For each old line: where it went if unchanged, or the stretch of new lines that replaced it.
        var sameAt = new int[before.Length];
        var hunkOf = new (int OldStart, int NewStart, int NewCount)[before.Length];
        Array.Fill(sameAt, -1);

        for (int e = 0; e < edits.Count;)
        {
            if (edits[e].Kind == LineChange.Same)
            {
                sameAt[edits[e].Old] = edits[e].New;
                e++;
                continue;
            }

            int end = e;

            while (end < edits.Count && edits[end].Kind != LineChange.Same)
            {
                end++;
            }

            int oldStart = int.MaxValue;
            int newStart = int.MaxValue;
            int newCount = 0;

            for (int k = e; k < end; k++)
            {
                LineEdit edit = edits[k];

                if (edit.Kind == LineChange.Removed)
                {
                    oldStart = Math.Min(oldStart, edit.Old);
                    newStart = Math.Min(newStart, edit.New);
                }
                else
                {
                    newStart = Math.Min(newStart, edit.New);
                    newCount++;
                }
            }

            for (int k = e; k < end; k++)
            {
                if (edits[k].Kind == LineChange.Removed)
                {
                    hunkOf[edits[k].Old] = (oldStart, newStart, newCount);
                }
            }

            e = end;
        }

        var placements = new List<Placement>(marks.Count);

        for (int order = 0; order < marks.Count; order++)
        {
            Bookmark mark = marks[order];
            int line = Math.Clamp(mark.Line - 1, 0, before.Length - 1);

            if (sameAt[line] >= 0)
            {
                placements.Add(new Placement(order, mark, sameAt[line], Match.Exact, sameAt[line], sameAt[line]));
                continue;
            }

            (int oldStart, int newStart, int newCount) = hunkOf[line];

            if (newCount == 0)
            {
                int next = Math.Min(newStart, after.Length - 1);
                placements.Add(new Placement(order, mark, next, Match.Guess, next, next));
                continue;
            }

            int low = newStart;
            int high = newStart + newCount - 1;
            int expected = Math.Min(newStart + (line - oldStart), high);
            string text = before[line];

            (int target, Match match) =
                Nearest(after, low, high, expected, candidate => candidate == text) is int same ? (same, Match.SameText)
                : Nearest(after, low, high, expected, candidate => Collapse(candidate) == Collapse(text)) is int words ? (words, Match.SameWords)
                : (low, Match.Guess);

            placements.Add(new Placement(order, mark, target, match, low, high));
        }

        return Settle(placements, after);
    }

    /// <summary>
    /// Bookmarks on a file opened again, by their last-seen text alone: the same line if its text
    /// still matches, then the nearest line with the same text, then the nearest with the same text
    /// once runs of whitespace are collapsed, and otherwise the old line number, kept inside the
    /// document and marked moved. A blank line's bookmark is only ever matched in place, because
    /// every blank line would match it.
    /// </summary>
    /// <param name="text">The document as it is now.</param>
    /// <param name="marks">Bookmarks as last saved, earliest made first; an earlier one keeps a contested line.</param>
    /// <returns>The bookmarks on <paramref name="text"/>, in the order given, each with its line's text.</returns>
    public static IReadOnlyList<Bookmark> Find(string text, IReadOnlyList<Bookmark> marks)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(marks);

        string[] lines = Lines(text);
        int last = lines.Length - 1;
        var placements = new List<Placement>(marks.Count);

        for (int order = 0; order < marks.Count; order++)
        {
            Bookmark mark = marks[order];
            int line = mark.Line - 1;
            bool blank = string.IsNullOrWhiteSpace(mark.Text);

            (int target, Match match) =
                line >= 0 && line <= last && Bookmark.Matches(lines[line], mark.Text) ? (line, Match.Exact)
                : blank ? (Math.Clamp(line, 0, last), Match.Guess)
                : Nearest(lines, 0, last, line, candidate => Bookmark.Matches(candidate, mark.Text)) is int same ? (same, Match.SameText)
                : Nearest(lines, 0, last, line, candidate => SameWords(candidate, mark.Text)) is int words ? (words, Match.SameWords)
                : (Math.Clamp(line, 0, last), Match.Guess);

            placements.Add(new Placement(order, mark, target, match, 0, last));
        }

        return Settle(placements, lines);
    }

    /// <summary>The lines of a text without their endings, as the source pane counts them.</summary>
    public static string[] Lines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = new List<string>();
        int start = 0;

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                lines.Add(text[start..i]);

                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
            }
        }

        lines.Add(text[start..]);
        return [.. lines];
    }

    /// <summary>
    /// Gives each bookmark its line, best matches first and then earliest made, so an exact match is
    /// never pushed off its line by a guess. A bookmark whose line is taken goes to the nearest free
    /// line inside the stretch it was looking in, then anywhere in the document, and is marked moved.
    /// Only a document with fewer lines than bookmarks can leave one without a line.
    /// </summary>
    private static List<Bookmark> Settle(List<Placement> placements, string[] lines)
    {
        var taken = new HashSet<int>();
        var settled = new Bookmark?[placements.Count];

        foreach (Placement placement in placements.OrderBy(p => p.Match).ThenBy(p => p.Order))
        {
            int target = placement.Target;
            bool moved = placement.Mark.Moved || placement.Match == Match.Guess;

            if (taken.Contains(target))
            {
                int? free = NearestFree(taken, target, placement.Low, placement.High)
                    ?? NearestFree(taken, target, 0, lines.Length - 1);

                if (free is null)
                {
                    continue;
                }

                target = free.Value;
                moved = true;
            }

            taken.Add(target);
            settled[placement.Order] = placement.Mark with { Line = target + 1, Text = lines[target], Moved = moved };
        }

        return [.. settled.OfType<Bookmark>()];
    }

    /// <summary>The line in [low, high] nearest <paramref name="from"/> that passes; a tie goes to the later line.</summary>
    private static int? Nearest(string[] lines, int low, int high, int from, Func<string, bool> passes)
    {
        from = Math.Clamp(from, low, high);

        for (int distance = 0; from + distance <= high || from - distance >= low; distance++)
        {
            if (from + distance <= high && passes(lines[from + distance]))
            {
                return from + distance;
            }

            if (distance > 0 && from - distance >= low && passes(lines[from - distance]))
            {
                return from - distance;
            }
        }

        return null;
    }

    private static int? NearestFree(HashSet<int> taken, int from, int low, int high)
    {
        from = Math.Clamp(from, low, high);

        for (int distance = 0; from + distance <= high || from - distance >= low; distance++)
        {
            if (from + distance <= high && !taken.Contains(from + distance))
            {
                return from + distance;
            }

            if (from - distance >= low && !taken.Contains(from - distance))
            {
                return from - distance;
            }
        }

        return null;
    }

    /// <summary>The text with every run of whitespace made one space, and none at either end.</summary>
    private static string Collapse(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The same words once whitespace is collapsed. Text stored cut at <see cref="Bookmark.TextLimit"/>
    /// may have lost the end of a word, so it only has to begin the line.
    /// </summary>
    private static bool SameWords(string line, string stored) =>
        stored.Length >= Bookmark.TextLimit
            ? Collapse(line).StartsWith(Collapse(stored), StringComparison.Ordinal)
            : Collapse(line) == Collapse(stored);
}
