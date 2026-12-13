// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// What Convert to Table replaces: the lines the selection touches, or with no selection the block
/// at the caret, or the inside of a fence tagged csv, tsv or psv.
///
/// The block is judged by structure, not by blank lines alone. It is the run of lines around the
/// caret in the same container, and it stops at anything that is not plain lines: a heading, a
/// rule, a table, a fence, math, HTML, front matter, or a change of quote depth. A run that is a
/// list of one kind is the whole list, with its markers taken off.
///
/// The table goes back into the container the lines were in. Quote markers and a list item's
/// content indent are the only prefixes; indentation outside a container is never one, because
/// four spaces of it would make the table a code block.
/// </summary>
internal static partial class TableBlock
{
    private static readonly string[] FenceTags = ["csv", "tsv", "psv"];

    public static TableSource Find(EditContext context)
    {
        IReadOnlyList<string> lines = context.Lines;

        if (lines.Count == 0)
        {
            return TableSource.Refused("Put the caret in the lines to convert");
        }

        TextRange selection = Selections.Normalize(context);
        bool selected = !selection.IsEmpty;
        int caret = Math.Clamp((selected ? selection.Start.Line : selection.End.Line) - context.FirstLine, 0, lines.Count - 1);

        if (FencedBlock.At(lines, caret) is { } fence)
        {
            return FromFence(context, fence);
        }

        bool[] guarded = MarkdownRegionScanner.FindProtectedLines(lines, includeIndentedCode: true, includeMathAndHtml: true);
        int first;
        int last;

        if (selected)
        {
            first = caret;
            last = Math.Clamp(selection.End.Line - context.FirstLine, first, lines.Count - 1);

            while (first <= last && IsBlank(lines[first]))
            {
                first++;
            }

            while (last >= first && IsBlank(lines[last]))
            {
                last--;
            }

            if (first > last)
            {
                return TableSource.Refused("Select the lines to convert");
            }

            for (int i = first; i <= last; i++)
            {
                if (guarded[i] || FencedBlock.At(lines, i) is not null)
                {
                    return TableSource.Refused("The selection reaches into code, math or HTML; select plain lines to convert");
                }

                if (MarkdownTable.At(lines, i) is not null)
                {
                    return TableSource.Refused("The selection is already a table");
                }
            }
        }
        else
        {
            if (IsBlank(lines[caret]) || Stops(lines[caret]))
            {
                return TableSource.Refused("Put the caret in the lines to convert");
            }

            if (guarded[caret])
            {
                return TableSource.Refused("Convert to Table works on plain lines, not code, math or HTML");
            }

            if (MarkdownTable.At(lines, caret) is not null)
            {
                return TableSource.Refused("The caret is already in a table");
            }

            int depth = Depth(lines[caret]);

            bool Joins(int i) =>
                !IsBlank(lines[i])
                && !guarded[i]
                && Depth(lines[i]) == depth
                && !Stops(lines[i])
                && FencedBlock.At(lines, i) is null
                && MarkdownTable.At(lines, i) is null;

            first = caret;
            last = caret;

            while (first > 0 && Joins(first - 1))
            {
                first--;
            }

            while (last + 1 < lines.Count && Joins(last + 1))
            {
                last++;
            }

            // A loose list - items with blank lines between them - is still one list.
            (first, last) = WidenLooseList(lines, guarded, first, last);
        }

        return FromLines(context, guarded, first, last);
    }

    /// <summary>
    /// Finds the lines a source was read from in a document that may have moved since: where they
    /// were, or the one place they now are. -1 when they changed, or are now in more than one place.
    /// </summary>
    public static int Relocate(IReadOnlyList<string> lines, TableSource source)
    {
        int count = source.Lines.Count;

        bool At(int start) =>
            start >= 0 && start + count <= lines.Count
            && Enumerable.Range(0, count).All(k => lines[start + k] == source.Lines[k]);

        if (At(source.FirstLine))
        {
            return source.FirstLine;
        }

        int[] found = [.. Enumerable.Range(0, Math.Max(0, lines.Count - count + 1)).Where(At).Take(2)];

        return found.Length == 1 ? found[0] : -1;
    }

    // ------------------------------------------------------------------ fences

    private static TableSource FromFence(EditContext context, FencedBlock fence)
    {
        IReadOnlyList<string> lines = context.Lines;

        if (!FenceTags.Contains(fence.Tag))
        {
            return TableSource.Refused("Tag the code block csv to convert it, or move the lines out of it");
        }

        int bodyEnd = fence.Closed ? fence.Close - 1 : fence.Close;
        string[] body = [.. Enumerable.Range(fence.Open + 1, Math.Max(0, bodyEnd - fence.Open)).Select(i => StripQuote(lines[i]))];

        if (body.All(IsBlank))
        {
            return TableSource.Refused("The code block is empty");
        }

        char hint = fence.Tag switch
        {
            "tsv" => '\t',
            "psv" => '|',
            _ => ',',
        };

        string prefix = NormalizedQuote(Depth(lines[fence.Open]));

        return new TableSource(
            string.Join("\n", body),
            context.FirstLine + fence.Open,
            context.FirstLine + fence.Close,
            [.. Enumerable.Range(fence.Open, fence.Close - fence.Open + 1).Select(i => lines[i])],
            prefix,
            prefix,
            BlankAfter(lines, fence.Close, prefix),
            hint,
            ["The code block becomes the table"]);
    }

    // ------------------------------------------------------------------ plain lines and lists

    private static TableSource FromLines(EditContext context, bool[] guarded, int first, int last)
    {
        IReadOnlyList<string> lines = context.Lines;
        string quote = NormalizedQuote(Depth(lines[first]));
        string[] inner = [.. Enumerable.Range(first, last - first + 1).Select(i => StripQuote(lines[i]))];
        var notes = new List<string>();
        string firstPrefix;
        string prefix;
        string[] text;

        if (OneList(inner) is { } indent)
        {
            // The whole list becomes the table, markers off: each item is a row.
            text = [.. inner.Select(l => ListStructure.TryRead(l, out ListStructure.ListItem item) ? item.TaskBox + item.Content : l.Trim())];
            prefix = quote + new string(' ', indent);
            firstPrefix = prefix;
            notes.Add("List markers removed");
        }
        else if (ListStructure.TryRead(inner[0], out ListStructure.ListItem head))
        {
            // The table goes inside the item the first line starts: the marker stays on its first
            // line, and the rest line up under the item's content.
            int contentStart = inner[0].Length - (head.TaskBox.Length + head.Content.Length);

            firstPrefix = quote + inner[0][..contentStart];
            prefix = quote + new string(' ', contentStart);
            text = [head.TaskBox + head.Content, .. inner.Skip(1).Select(l => StripSpaces(l, contentStart))];
        }
        else
        {
            int content = ContainerIndent(lines, guarded, first, inner[0]);
            int common = inner.Where(l => !IsBlank(l)).Min(LeadingSpaces);

            prefix = quote + new string(' ', content);
            firstPrefix = prefix;
            text = [.. inner.Select(l => StripSpaces(l, common))];
        }

        return new TableSource(
            string.Join("\n", text),
            context.FirstLine + first,
            context.FirstLine + last,
            [.. Enumerable.Range(first, last - first + 1).Select(i => lines[i])],
            firstPrefix,
            prefix,
            BlankAfter(lines, last, prefix),
            null,
            notes);
    }

    /// <summary>
    /// The indent the run's items share, when every non-blank line is a list item of one kind at
    /// one indent; null otherwise.
    /// </summary>
    private static int? OneList(string[] inner)
    {
        ListStructure.ListItem? kind = null;

        foreach (string line in inner.Where(l => !IsBlank(l)))
        {
            if (!ListStructure.TryRead(line, out ListStructure.ListItem item))
            {
                return null;
            }

            if (kind is { } k && (k.IndentWidth != item.IndentWidth || KindOf(k) != KindOf(item)))
            {
                return null;
            }

            kind ??= item;
        }

        return kind?.IndentWidth;
    }

    private static string KindOf(ListStructure.ListItem item) =>
        item.Ordered ? item.Delimiter.ToString() : item.Marker;

    private static (int First, int Last) WidenLooseList(IReadOnlyList<string> lines, bool[] guarded, int first, int last)
    {
        string[] inner = [.. Enumerable.Range(first, last - first + 1).Select(i => StripQuote(lines[i]))];

        if (OneList(inner) is null || !ListStructure.TryRead(inner[0], out ListStructure.ListItem kind))
        {
            return (first, last);
        }

        int depth = Depth(lines[first]);

        bool Same(int i) =>
            i >= 0 && i < lines.Count && !guarded[i] && Depth(lines[i]) == depth
            && ListStructure.TryRead(StripQuote(lines[i]), out ListStructure.ListItem item)
            && item.IndentWidth == kind.IndentWidth && KindOf(item) == KindOf(kind);

        while (true)
        {
            int up = first - 1;

            while (up >= 0 && IsBlank(lines[up]))
            {
                up--;
            }

            if (up == first - 1 || !Same(up))
            {
                break;
            }

            first = up;
        }

        while (true)
        {
            int down = last + 1;

            while (down < lines.Count && IsBlank(lines[down]))
            {
                down++;
            }

            if (down == last + 1 || !Same(down))
            {
                break;
            }

            last = down;
        }

        return (first, last);
    }

    /// <summary>
    /// The content indent of the list item the run sits inside, as its continuation, or 0 when it
    /// is in none.
    /// </summary>
    private static int ContainerIndent(IReadOnlyList<string> lines, bool[] guarded, int first, string firstInner)
    {
        int indent = LeadingSpaces(firstInner);

        if (indent < 2)
        {
            return 0;
        }

        for (int j = first - 1; j >= 0; j--)
        {
            string inner = StripQuote(lines[j]);

            if (IsBlank(inner) || guarded[j])
            {
                continue;
            }

            if (ListStructure.TryRead(inner, out ListStructure.ListItem item) && item.IndentWidth < indent)
            {
                return item.ContentColumn <= indent ? item.ContentColumn : 0;
            }

            if (LeadingSpaces(inner) < indent)
            {
                return 0;
            }
        }

        return 0;
    }

    // ------------------------------------------------------------------ after the table

    /// <summary>
    /// The line to put after the table, or null when none is needed. Only where Markdig needs one:
    /// a line straight after a table that does not start a block of its own continues the table
    /// and turns the whole thing into a paragraph. Inside a quote it is the bare marker, so the
    /// quote is not split.
    /// </summary>
    private static string? BlankAfter(IReadOnlyList<string> lines, int last, string prefix)
    {
        int next = last + 1;

        if (next >= lines.Count || IsBlank(lines[next]))
        {
            return null;
        }

        string quote = NormalizedQuote(prefix.Count(c => c == '>'));
        string inner = StripQuote(lines[next]);

        if (Depth(lines[next]) == quote.Count(c => c == '>')
            && !IsBlank(inner)
            && StartsBlock(inner)
            && MarkdownTable.At(lines, next) is null)
        {
            return null;
        }

        return quote.TrimEnd();
    }

    private static bool StartsBlock(string inner)
    {
        string trimmed = inner.TrimStart();

        return Stops(inner)
            || ListStructure.IsItem(inner)
            || trimmed.StartsWith("```", StringComparison.Ordinal)
            || trimmed.StartsWith("~~~", StringComparison.Ordinal)
            || trimmed.StartsWith('<')
            || trimmed.StartsWith("$$", StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ line helpers

    /// <summary>A heading, a rule or a setext underline: lines a block never runs through.</summary>
    private static bool Stops(string line)
    {
        string inner = StripQuote(line);

        return AtxHeading().IsMatch(inner) || ListStructure.IsThematicBreak(inner) || SetextUnderline().IsMatch(inner);
    }

    private static bool IsBlank(string line) => StripQuote(line).Trim().Length == 0;

    private static int Depth(string line) => MarkdownTable.QuotePrefix(line).Count(c => c == '>');

    private static string StripQuote(string line) => line[MarkdownTable.QuotePrefix(line).Length..];

    private static string NormalizedQuote(int depth) => string.Concat(Enumerable.Repeat("> ", depth));

    private static int LeadingSpaces(string line)
    {
        int n = 0;

        while (n < line.Length && line[n] == ' ')
        {
            n++;
        }

        return n;
    }

    private static string StripSpaces(string line, int most) => line[Math.Min(most, LeadingSpaces(line))..];

    [GeneratedRegex(@"^ {0,3}#{1,6}(?:[ \t]|$)")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^ {0,3}=+[ \t]*$")]
    private static partial Regex SetextUnderline();
}
