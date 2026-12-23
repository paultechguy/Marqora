// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using static PaulTechGuy.MQ.Markdown.PassageText;

namespace PaulTechGuy.MQ.Markdown;

/// <summary>
/// Writes review comments into a copy of the markdown they are about, as CriticMarkup:
/// <c>{==the passage==}{&gt;&gt;the comment&lt;&lt;}</c>.
///
/// The copy is what a review page carries for a reader who wants the source rather than the
/// page - most often an AI asked to act on the comments, which reads a comment sitting beside
/// its words far more reliably than a list of line numbers. It is never written over the
/// original; the caller puts it in the review page and on the clipboard, nowhere else.
///
/// A comment is anchored in the rendered preview, not in the source, so each one arrives as a
/// source line (the block Markdig stamped) and the text the reviewer selected. Finding that text
/// again in the source is the whole job, and rendered text is not source text: emphasis markers,
/// link targets and escapes are gone, and soft line breaks have become spaces. The search tries
/// the text as it stands first, then again with markup skipped on both sides.
///
/// Anything that still cannot be placed inline - a quote that emoji or an entity changed on its
/// way to the screen, or anything inside a code block, which must never be altered - becomes a
/// standalone comment on its own line after the block, quoting the passage it was about. The
/// comment survives; only its exact position is approximate.
/// </summary>
public static class CriticMarkupWriter
{
    /// <summary>
    /// One comment to write.
    /// </summary>
    /// <param name="Line">Zero-based source line of the block the passage is in.</param>
    /// <param name="Start">Where the passage starts in the block's rendered text; picks between repeats.</param>
    /// <param name="Quote">The passage as the preview showed it.</param>
    /// <param name="Text">The comment.</param>
    /// <param name="IsDiagram">
    /// A comment on the whole diagram whose fence opens on <paramref name="Line"/>, with its type
    /// as <paramref name="Quote"/>. Never placed inline: it goes after the closing fence, naming
    /// the diagram by its type and the line it starts on, and the fence is left as it was.
    /// </param>
    /// <param name="Label">
    /// The comment's type as a reader names it ("Critical"), written in square brackets before
    /// the comment, or null to write none. A string rather than the type itself because this
    /// library references nothing; the caller passes null for Info, so a review that never
    /// touched a type copies out exactly as one did before types existed.
    /// </param>
    public readonly record struct Note(int Line, int Start, string Quote, string Text, bool IsDiagram = false, string? Label = null);

    public static string Write(string source, IReadOnlyList<Note> notes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(notes);

        if (notes.Count == 0)
        {
            return source;
        }

        string newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        List<int> lineStarts = LineStarts(source);
        string[] lines = [.. Enumerable.Range(0, lineStarts.Count).Select(i => LineText(source, lineStarts, i))];
        bool[] protectedLines = MarkdownRegionScanner.FindProtectedLines(lines, includeIndentedCode: true);

        var inline = new List<(int Start, int End, int Order, string Note)>();
        var standalone = new List<(int Position, int Order, string Text)>();

        for (int order = 0; order < notes.Count; order++)
        {
            Note note = notes[order];
            int line = Math.Clamp(note.Line, 0, lines.Length - 1);

            // A line past the end - a preview that drifted - means the last thing written, not
            // the empty line after the final newline.
            while (line > 0 && note.Line >= lines.Length && lines[line].Trim().Length == 0)
            {
                line--;
            }

            int blockEnd = BlockEnd(lines, protectedLines, line);

            if (!note.IsDiagram
                && !protectedLines[line]
                && Locate(source, lineStarts, lines, line, blockEnd, note) is { } found
                && !inline.Any(r => found.Start < r.End && r.Start < found.End))
            {
                inline.Add((found.Start, found.End, order, Prefix(note) + InlineNote(note.Text, lines[line])));
                continue;
            }

            int position = lineStarts[blockEnd] + lines[blockEnd].Length;
            bool followedByText = blockEnd + 1 < lines.Length && lines[blockEnd + 1].Trim().Length > 0;

            // A diagram is named rather than quoted: its type and the line its fence opens on, one-
            // based as an editor counts, so an AI reading the copy can tell two flowcharts apart.
            string subject = note.IsDiagram
                ? "diagram (" + Flatten(note.Quote) + ", line " + (line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"
                : "\"" + Flatten(note.Quote) + "\"";

            string text = newline + newline
                + "{>>" + Prefix(note) + "On " + subject + ": " + Standalone(note.Text, newline) + "<<}"
                + (followedByText ? newline : string.Empty);

            standalone.Add((position, order, text));
        }

        // Every insertion, applied from the end of the text backwards so each one's offsets are
        // still true when it is reached. At one position the later note goes in first, which
        // leaves the notes reading in the order they were given.
        //
        // An inline note is keyed on its end: that is the later of its two insertions, and no
        // other inline note can fall between its start and end because overlaps were turned away.
        // A standalone note can share that key - it goes at the end of the block's last line, which
        // is where a wrap of the block's last words ends - and it is applied first: the wrap's own
        // opening, three characters earlier, would otherwise shift it into the middle of the
        // wrapped words, and applying it first also leaves it after the wrap, where it belongs.
        var edits = new List<(int Key, bool Inline, int Order, Action<StringBuilder> Apply)>();

        edits.AddRange(inline.Select(r => (r.End, true, r.Order, (Action<StringBuilder>)(b =>
        {
            b.Insert(r.End, "==}{>>" + r.Note + "<<}");
            b.Insert(r.Start, "{==");
        }))));

        edits.AddRange(standalone.Select(s => (s.Position, false, s.Order, (Action<StringBuilder>)(b => b.Insert(s.Position, s.Text)))));

        var builder = new StringBuilder(source);

        foreach (var edit in edits.OrderByDescending(e => e.Key).ThenBy(e => e.Inline).ThenByDescending(e => e.Order))
        {
            edit.Apply(builder);
        }

        return builder.ToString();
    }

    // ---------------------------------------------------------------- locating

    /// <summary>
    /// The passage's range in the source, or null. The exact text first; then, failing that, a
    /// match with markup skipped on both sides and whitespace runs treated as one space. Where
    /// the passage occurs more than once in the block, the occurrence nearest where the
    /// reviewer selected it wins.
    /// </summary>
    private static (int Start, int End)? Locate(
        string source,
        List<int> lineStarts,
        string[] lines,
        int firstLine,
        int lastLine,
        Note note)
    {
        if (string.IsNullOrWhiteSpace(note.Quote))
        {
            return null;
        }

        int regionStart = lineStarts[firstLine];
        int regionEnd = lineStarts[lastLine] + lines[lastLine].Length;
        string region = source[regionStart..regionEnd];

        // Searched with link targets, URLs and code spans blanked out, length for length, so a
        // passage that is a link's text cannot be found inside the link's own address and
        // wrapped there - which would break the link.
        char[] masked = region.ToCharArray();
        char[] code = region.ToCharArray();

        for (int i = firstLine; i <= lastLine; i++)
        {
            LineMasker.MaskNonProse(lines[i]).CopyTo(0, masked, lineStarts[i] - regionStart, lines[i].Length);
            LineMasker.MaskCodeSpans(lines[i]).CopyTo(0, code, lineStarts[i] - regionStart, lines[i].Length);
        }

        int best = Nearest(AllIndexes(new string(masked), note.Quote), note.Start);

        if (best >= 0)
        {
            (int s, int e) = Widen(region, best, best + note.Quote.Length);

            return CutsCode(region, code, s, e) ? null : (regionStart + s, regionStart + e);
        }

        (string text, int[] map) = Normalize(region);
        string quote = Normalize(note.Quote).Text.Trim();

        if (quote.Length == 0)
        {
            return null;
        }

        int match = Nearest(AllIndexes(text, quote), note.Start);

        if (match < 0)
        {
            return null;
        }

        (int start, int end) = Widen(region, map[match], map[match + quote.Length - 1] + 1);

        return CutsCode(region, code, start, end) ? null : (regionStart + start, regionStart + end);
    }

    /// <summary>
    /// Whether a wrap from <paramref name="start"/> to <paramref name="end"/> would put markup inside
    /// a code span. Inside one, CriticMarkup is not markup but literal text, so it would change
    /// the code - the one thing this never does. A wrap that takes in a whole span, backticks and
    /// all, is fine; one that starts or ends among its characters is not, and the note goes after
    /// the block instead.
    ///
    /// <paramref name="code"/> is the region with each code span masked, so a span is a run
    /// of positions where the two differ. A character in the code that happens to be the mask
    /// character splits its run in two, which asks the same question twice and answers it the
    /// same way.
    /// </summary>
    private static bool CutsCode(string region, char[] code, int start, int end)
    {
        for (int i = 0; i < region.Length; i++)
        {
            if (code[i] == region[i])
            {
                continue;
            }

            int runStart = i;

            while (i < region.Length && code[i] != region[i])
            {
                i++;
            }

            int runEnd = i;
            bool touches = start < runEnd && end > runStart;
            bool whole = start <= runStart && end >= runEnd;

            if (touches && !whole)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes in the markers standing directly against the passage, so "**bold** word" is wrapped
    /// whole rather than split through the middle of its emphasis, and a link's text takes its
    /// brackets and target with it.
    ///
    /// Only at a word boundary. An underscore inside <c>snake_case</c> is part of the word the
    /// reader saw, and pulling it into the wrap would cut the word in two.
    /// </summary>
    private static (int Start, int End) Widen(string region, int start, int end)
    {
        int s = start;

        while (s > 0 && (IsInlineMarkup(region[s - 1]) || region[s - 1] == '[' || region[s - 1] == '!'))
        {
            s--;
        }

        if (s < start && s > 0 && char.IsLetterOrDigit(region[s - 1]))
        {
            s = start;
        }

        int e = end;

        while (e < region.Length)
        {
            if (IsInlineMarkup(region[e]))
            {
                e++;
            }
            else if (region[e] == ']')
            {
                e = SkipLinkTail(region, e);
            }
            else
            {
                break;
            }
        }

        if (e > end && e < region.Length && char.IsLetterOrDigit(region[e]))
        {
            e = end;
        }

        // A bracket taken on one side and not the other would leave a link half inside the
        // markup; better to wrap only the words.
        bool openedLink = region.AsSpan(s, start - s).Contains('[');
        bool closedLink = region.AsSpan(end, e - end).Contains(']');

        if (openedLink != closedLink)
        {
            return (openedLink ? start : s, closedLink ? end : e);
        }

        return (s, e);
    }

    private static int Nearest(List<int> candidates, int wanted) =>
        candidates.Count == 0 ? -1 : candidates.MinBy(c => Math.Abs(c - wanted));

    /// <summary>
    /// A note written inside a line. A line break would end a table row or a heading and start a
    /// new paragraph anywhere else, so breaks become a pilcrow between paragraphs and a space
    /// within one; a pipe in a table row would open a new cell, so it is escaped.
    /// </summary>
    private static string InlineNote(string note, string line)
    {
        string text = Sanitize(note)
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        text = string.Join(" ¶ ", text
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Replace('\n', ' ')));

        return line.TrimStart().StartsWith('|') ? text.Replace("|", "\\|", StringComparison.Ordinal) : text;
    }

    /// <summary>
    /// "[Critical] " before a typed comment, and nothing before one without a label. Flattened and
    /// sanitized like a quote, because a label is a word and must not close the markup.
    /// </summary>
    private static string Prefix(Note note) =>
        string.IsNullOrWhiteSpace(note.Label) ? string.Empty : "[" + Flatten(note.Label) + "] ";

    /// <summary>A note on a line of its own keeps its paragraphs.</summary>
    private static string Standalone(string note, string newline) =>
        Sanitize(note)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Trim()
            .Replace("\n", newline, StringComparison.Ordinal);

    /// <summary>A quoted passage on one line, with its quotes made safe.</summary>
    private static string Flatten(string quote) =>
        string.Join(' ', Sanitize(quote).Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Replace("\"", "'", StringComparison.Ordinal);

    /// <summary>Keeps a note from closing the markup around it early.</summary>
    private static string Sanitize(string text) =>
        text.Replace("<<}", "<< }", StringComparison.Ordinal)
            .Replace("==}", "== }", StringComparison.Ordinal);
}
