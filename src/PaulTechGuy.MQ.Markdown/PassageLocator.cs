// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Markdown;

/// <summary>
/// Finds text selected in the preview in the markdown it came from, so the source pane can select
/// the same words.
///
/// The preview knows which source line a block starts on and nothing finer, and what it shows is
/// not what was written: markers, link targets and tags are gone. So the words are searched for,
/// with the markup dropped from both sides, inside the one block they were selected in. The text
/// in front of the selection comes along, because it says which "the" of five was meant.
///
/// Only the words are returned, never the markers around them, so typing over a bold word leaves
/// it bold. Markers in the middle of a passage are in the range, because a selection is one range.
/// </summary>
public static partial class PassageLocator
{
    /// <summary>One end of a selection, or the whole of one that stays in a single block.</summary>
    /// <param name="Line">Zero-based source line the block starts on.</param>
    /// <param name="NextLine">The line the next block starts on, or -1 when there is none.</param>
    /// <param name="Cell">Which cell of the row, counting from zero, or -1 outside a table.</param>
    /// <param name="IsCode">A code block, whose text is searched as it stands.</param>
    /// <param name="Before">The block's text in front of the selected part.</param>
    /// <param name="Quote">The selected part. Empty when it holds something with no matching text.</param>
    /// <param name="After">The rest of the block's text.</param>
    public readonly record struct Spot(int Line, int NextLine, int Cell, bool IsCode, string Before, string Quote, string After);

    /// <summary>
    /// A range of the source, end exclusive. <paramref name="Exact"/> is false when an end was not
    /// found and the edge of its block stands in for it.
    /// </summary>
    public readonly record struct Passage(int Start, int End, bool Exact);

    /// <summary>
    /// The range from the first block's passage to the last one's. Pass the same spot twice for a
    /// selection inside one block.
    /// </summary>
    public static Passage Find(string source, Spot first, Spot last)
    {
        ArgumentNullException.ThrowIfNull(source);

        var text = new SourceText(source);

        (int Start, int End) firstBlock = BlockOf(text, first);
        (int Start, int End)? from = Locate(text, first, firstBlock);

        if (first == last)
        {
            return from is { } only ? new(only.Start, only.End, true) : new(firstBlock.Start, firstBlock.End, false);
        }

        (int Start, int End) lastBlock = BlockOf(text, last);
        (int Start, int End)? to = Locate(text, last, lastBlock);

        int start = from?.Start ?? firstBlock.Start;
        int end = to?.End ?? lastBlock.End;

        // A footnote is shown at the end of the page and may be written anywhere, so the last
        // block on screen is not always the last in the source.
        return end > start
            ? new(start, end, from is not null && to is not null)
            : new(firstBlock.Start, firstBlock.End, false);
    }

    private static (int Start, int End)? Locate(SourceText text, Spot spot, (int Start, int End) block)
    {
        string quote = spot.Quote.Trim();

        if (quote.Length == 0)
        {
            return null;
        }

        // Space at the front of the selection belongs to what comes before the words.
        string before = spot.Before + spot.Quote[..^spot.Quote.TrimStart().Length];

        (int start, int end) = SearchRegion(text, spot, block);
        string region = text.Source[start..end];

        (int Start, int End)? found = spot.IsCode
            ? Search(region, before, quote, spot.After, (t, _) => CodeText(t, dropIndent: false))
                ?? Search(region, before, quote, spot.After, (t, _) => CodeText(t, dropIndent: true))
            : Search(region, before, quote, spot.After, PassageText.Normalize);

        return found is { } range ? (start + range.Start, start + range.End) : null;
    }

    /// <summary>
    /// The passage in one region, with both sides put through the same reduction, or null.
    ///
    /// Repeats are told apart by counting: the words selected are the third "the" the block shows,
    /// so they are the third in the source. That holds only while both sides have the same number.
    /// The source can have more - a footnote's label, an emoji's shortcode - and then there is no
    /// telling which is which, and a wrong selection is worse than the whole block.
    /// </summary>
    private static (int Start, int End)? Search(
        string region,
        string before,
        string quote,
        string after,
        Func<string, PassageSide, (string Text, int[] Map)> reduce)
    {
        (string wanted, int[] wantedMap) = reduce(quote, PassageSide.Preview);
        wanted = wanted.TrimEnd();

        // Nothing but characters that are usually markup: an asterisk, a pair of brackets. Only
        // worth selecting when there is no question which.
        if (wanted.Length == 0)
        {
            List<int> literal = PassageText.AllIndexes(region, quote);

            return literal.Count == 1 ? (literal[0], literal[0] + quote.Length) : null;
        }

        (string text, int[] map) = reduce(region, PassageSide.Source);
        List<int> candidates = PassageText.AllIndexes(text, wanted);
        int shown = PassageText.AllIndexes(reduce(before + quote + after, PassageSide.Preview).Text, wanted).Count;
        int ordinal = PassageText.AllIndexes(reduce(before + quote, PassageSide.Preview).Text, wanted).Count - 1;

        if (candidates.Count != shown || ordinal < 0 || ordinal >= candidates.Count)
        {
            return null;
        }

        int start = map[candidates[ordinal]];
        int end = map[candidates[ordinal] + wanted.Length - 1] + 1;

        // What the reduction took off the ends of the selection was on screen, so it was text: the
        // pluses of "C++". Taken back where the source has the same characters.
        string head = quote[..wantedMap[0]];
        string tail = quote[(wantedMap[wanted.Length - 1] + 1)..];

        if (region.AsSpan(0, start).EndsWith(head, StringComparison.Ordinal))
        {
            start -= head.Length;
        }

        return (start, PastTail(region, end, tail));
    }

    /// <summary>Past the tail's characters, each of which may be escaped; the end as it was when they are not there.</summary>
    private static int PastTail(string region, int end, string tail)
    {
        int at = end;

        foreach (char c in tail)
        {
            if (at + 1 < region.Length && region[at] == '\\' && region[at + 1] == c)
            {
                at++;
            }

            if (at >= region.Length || region[at] != c)
            {
                return end;
            }

            at++;
        }

        return at;
    }

    /// <summary>The block's own source lines, whole, without the blank ones after it.</summary>
    private static (int Start, int End) BlockOf(SourceText text, Spot spot)
    {
        int first = Math.Clamp(spot.Line, 0, text.Lines.Length - 1);
        int last = first;

        if (spot.Cell < 0)
        {
            int limit = spot.NextLine > first ? Math.Min(spot.NextLine, text.Lines.Length) - 1 : text.Lines.Length - 1;

            last = spot.IsCode ? CodeEnd(text.Lines, first, limit) : Math.Min(limit, PassageText.BlockEnd(text.Lines, text.Protected, first));
        }

        while (last > first && string.IsNullOrWhiteSpace(text.Lines[last]))
        {
            last--;
        }

        return (text.Starts[first], text.Starts[last] + text.Lines[last].Length);
    }

    /// <summary>A fence's closing line, or the limit for an indented block or a fence never closed.</summary>
    private static int CodeEnd(string[] lines, int first, int limit)
    {
        if (FenceOpening().Match(lines[first]) is not { Success: true } opening)
        {
            return limit;
        }

        string fence = opening.Groups[1].Value;

        for (int i = first + 1; i <= limit; i++)
        {
            string line = lines[i].TrimStart(' ', '\t', '>').TrimEnd();

            if (line.Length >= fence.Length && line.All(c => c == fence[0]))
            {
                return i;
            }
        }

        return limit;
    }

    /// <summary>
    /// The part of the block that is on screen: one cell of a row, a fence's contents without its
    /// opening line, and anything else without the marker in front of it - or the "1" of "1. 1 egg"
    /// would be counted as the first.
    /// </summary>
    private static (int Start, int End) SearchRegion(SourceText text, Spot spot, (int Start, int End) block)
    {
        int first = Math.Clamp(spot.Line, 0, text.Lines.Length - 1);
        string line = text.Lines[first];

        if (spot.Cell >= 0)
        {
            return MarkdownTable.ReadRow(line) is { } row && spot.Cell < row.Cells.Count
                ? (block.Start + row.Cells[spot.Cell].TextStart, block.Start + row.Cells[spot.Cell].TextEnd)
                : block;
        }

        int skip = spot.IsCode
            ? FenceOpening().IsMatch(line) ? line.Length : 0
            : BlockMarker().Match(line).Length;

        return (block.Start + skip, block.End);
    }

    /// <summary>
    /// Code as it stands, without carriage returns, which the preview never has. With
    /// <paramref name="dropIndent"/>, without what starts each line either: code inside a list or
    /// a quote is shown without the indent or the quote marks it is written with.
    /// </summary>
    private static (string Text, int[] Map) CodeText(string text, bool dropIndent)
    {
        var kept = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        bool atLineStart = true;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c == '\r' || (dropIndent && atLineStart && c is ' ' or '\t' or '>'))
            {
                continue;
            }

            atLineStart = c == '\n';
            kept.Append(c);
            map.Add(i);
        }

        return (kept.ToString(), [.. map]);
    }

    [GeneratedRegex(@"^[\s>]*(?:(?:[-*+]|\d{1,9}[.)])\s+)*(`{3,}|~{3,})")]
    private static partial Regex FenceOpening();

    // Nothing after a checkbox is a marker: the "6." of "- [ ] 6. Drag" is text, and on screen.
    [GeneratedRegex(@"^[\s>]*(?:(?:(?:[-*+]|\d{1,9}[.)])\s+)+\[[ xX]\]\s+|(?:(?:[-*+]|\d{1,9}[.)])\s+)*(?:#{1,6}\s+)?)")]
    private static partial Regex BlockMarker();

    /// <summary>The source with its lines worked out once for both ends.</summary>
    private sealed class SourceText
    {
        public SourceText(string source)
        {
            Source = source;
            Starts = PassageText.LineStarts(source);
            Lines = [.. Enumerable.Range(0, Starts.Count).Select(i => PassageText.LineText(source, Starts, i))];
            Protected = MarkdownRegionScanner.FindProtectedLines(Lines, includeIndentedCode: true);
        }

        public string Source { get; }

        public List<int> Starts { get; }

        public string[] Lines { get; }

        public bool[] Protected { get; }
    }
}
