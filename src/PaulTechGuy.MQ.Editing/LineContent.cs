// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Editing;

/// <summary>A stretch of a line, start inclusive, end exclusive.</summary>
internal readonly record struct Stretch(int Start, int End)
{
    public bool IsEmpty => End <= Start;
}

/// <summary>
/// The parts of a line a span may cover: the text after its prefix, or each cell of a table
/// row. Empty for a line with nothing to color - a blank line, a rule, a setext underline, a
/// table's delimiter row, a link reference definition, or a callout's <c>[!NOTE]</c> line.
/// </summary>
internal sealed record LineContent(IReadOnlyList<Stretch> Parts, bool IsTableRow)
{
    public static LineContent Nothing { get; } = new([], false);

    /// <summary>The single stretch of text on a line that is not a table row.</summary>
    public Stretch? Whole => !IsTableRow && Parts.Count == 1 ? Parts[0] : null;
}

/// <summary>
/// Reads where the text of a line is, for the color command (docs/TextColor-Plan.md, D6).
///
/// A span must never take in a line's prefix. <c>&lt;span&gt;- item&lt;/span&gt;</c> is not a list
/// item any more, and <c>&lt;span&gt;# Title&lt;/span&gt;</c> is not a heading. So every prefix a line
/// can carry is stepped over - indentation, quote markers, list and task markers, a heading's
/// hashes, a definition's colon, a footnote's label - and the end is trimmed of what a span must
/// not swallow either: trailing space, a heading's closing hashes, and a backslash hard break,
/// which a closing tag after it would turn into an escaped angle bracket.
/// </summary>
internal static partial class LineContents
{
    public static LineContent Of(IReadOnlyList<string> lines, int index)
    {
        string text = lines[index];

        if (text.Trim().Length == 0 || ThematicBreak().IsMatch(text) || SetextEquals().IsMatch(text))
        {
            return LineContent.Nothing;
        }

        if (SetextDashes().IsMatch(text) && index > 0 && lines[index - 1].Trim().Length > 0)
        {
            return LineContent.Nothing;
        }

        if (TableRole(lines, index) is { } role)
        {
            return role ? new LineContent(Cells(text), true) : LineContent.Nothing;
        }

        int start = PrefixEnd(text, out bool heading, out bool skip);

        if (skip)
        {
            return LineContent.Nothing;
        }

        int end = ContentEnd(text, start, heading);

        return end > start ? new LineContent([new Stretch(start, end)], false) : LineContent.Nothing;
    }

    /// <summary>
    /// Where the prefix ends. Quote and list markers can nest in any order, so they are read in
    /// a loop; a heading, a definition or a footnote label can follow them.
    /// </summary>
    private static int PrefixEnd(string text, out bool heading, out bool skip)
    {
        heading = false;
        skip = false;
        int at = 0;

        while (true)
        {
            at = SkipSpaces(text, at);

            if (at < text.Length && text[at] == '>')
            {
                at++;

                continue;
            }

            if (ListMarker().Match(text, at) is not { Success: true } marker)
            {
                break;
            }

            at += marker.Length;

            if (TaskBox().Match(text, at) is { Success: true } box)
            {
                at += box.Length;
            }
        }

        string rest = text[at..];

        if (Callout().IsMatch(rest) || ReferenceDefinition().IsMatch(rest))
        {
            skip = true;

            return at;
        }

        if (HeadingMarker().Match(text, at) is { Success: true } hashes)
        {
            heading = true;

            return at + hashes.Length;
        }

        if (FootnoteLabel().Match(text, at) is { Success: true } label)
        {
            return at + label.Length;
        }

        if (Definition().Match(text, at) is { Success: true } colon)
        {
            return at + colon.Length;
        }

        return at;
    }

    private static int ContentEnd(string text, int start, bool heading)
    {
        int end = text.Length;

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        if (heading && ClosingHashes().Match(text[start..end]) is { Success: true } closing)
        {
            end = start + closing.Index;

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
        }

        // A backslash at the end is a hard break, not text.
        if (end > start && text[end - 1] == '\\' && (end - 1 == start || text[end - 2] != '\\'))
        {
            end--;
        }

        return end;
    }

    /// <summary>
    /// True for a table's header or body row, false for its delimiter row, null for a line that
    /// is no part of a table. A table is a row of pipes with a delimiter row beneath it, and its
    /// body runs on to the first blank line.
    /// </summary>
    private static bool? TableRole(IReadOnlyList<string> lines, int index)
    {
        if (!HasPipe(lines[index]))
        {
            return null;
        }

        if (IsDelimiterRow(lines[index]))
        {
            return index > 0 && HasPipe(lines[index - 1]) && !IsDelimiterRow(lines[index - 1]) ? false : null;
        }

        if (index + 1 < lines.Count && IsDelimiterRow(lines[index + 1]))
        {
            return true;
        }

        for (int i = index - 1; i > 0 && lines[i].Trim().Length > 0; i--)
        {
            if (IsDelimiterRow(lines[i]) && HasPipe(lines[i - 1]))
            {
                return true;
            }
        }

        return null;
    }

    private static bool IsDelimiterRow(string text) => text.Contains('|', StringComparison.Ordinal) && DelimiterRow().IsMatch(text);

    private static bool HasPipe(string text) => PipePositions(text).Count > 0;

    /// <summary>The cells of a table row, each trimmed, split at every pipe a backslash does not escape.</summary>
    private static List<Stretch> Cells(string text)
    {
        List<int> pipes = PipePositions(text);
        List<Stretch> cells = [];
        int from = 0;

        foreach (int pipe in pipes.Append(text.Length))
        {
            int start = from;
            int end = pipe;

            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            if (end > start)
            {
                cells.Add(new Stretch(start, end));
            }

            from = pipe + 1;
        }

        return cells;
    }

    private static List<int> PipePositions(string text)
    {
        List<int> pipes = [];

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '|')
            {
                pipes.Add(i);
            }
        }

        return pipes;
    }

    private static int SkipSpaces(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }

        return at;
    }

    [GeneratedRegex(@"^ {0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$")]
    private static partial Regex ThematicBreak();

    [GeneratedRegex(@"^ {0,3}=+[ \t]*$")]
    private static partial Regex SetextEquals();

    [GeneratedRegex(@"^ {0,3}-+[ \t]*$")]
    private static partial Regex SetextDashes();

    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(?:\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex DelimiterRow();

    [GeneratedRegex(@"\G(?:[-*+]|\d{1,9}[.)])(?:[ \t]+|$)")]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"\G\[[ xX]\](?:[ \t]+|$)")]
    private static partial Regex TaskBox();

    [GeneratedRegex(@"\G#{1,6}(?:[ \t]+|$)")]
    private static partial Regex HeadingMarker();

    [GeneratedRegex(@"\G\[\^[^\]]+\]:[ \t]*")]
    private static partial Regex FootnoteLabel();

    [GeneratedRegex(@"\G:[ \t]+")]
    private static partial Regex Definition();

    [GeneratedRegex(@"^\[![A-Za-z]+\]")]
    private static partial Regex Callout();

    [GeneratedRegex(@"^\[(?!\^)(?:[^\]\\]|\\.)+\]:")]
    private static partial Regex ReferenceDefinition();

    [GeneratedRegex(@"[ \t]#+$")]
    private static partial Regex ClosingHashes();
}
