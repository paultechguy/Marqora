// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// The two color classes a palette span carries, either of which may be missing. Here rather
/// than as a pair of strings so "the same colors" is one comparison.
/// </summary>
internal readonly record struct PaletteClasses(string? Text, string? Fill)
{
    public bool IsEmpty => Text is null && Fill is null;

    public PaletteClasses With(ColorKind kind, string? name) =>
        kind == ColorKind.Text ? this with { Text = name } : this with { Fill = name };

    /// <summary>The canonical opening tag: lowercase, double quotes, the text class first.</summary>
    public string OpenTag()
    {
        string classes = (Text, Fill) switch
        {
            ({ } text, { } fill) => $"mq-{text} mq-bg-{fill}",
            ({ } text, null) => $"mq-{text}",
            (null, { } fill) => $"mq-bg-{fill}",
            _ => string.Empty,
        };

        return $"<span class=\"{classes}\">";
    }

    public const string CloseTag = "</span>";
}

/// <summary>
/// A palette span on a line: a <c>&lt;span&gt;</c> whose only attribute is a <c>class</c> holding
/// only shared color classes (docs/TextColor-Plan.md, D2). Any other span is the author's own.
/// </summary>
internal readonly record struct PaletteSpan(int OpenStart, int OpenEnd, int CloseStart, int CloseEnd, PaletteClasses Classes)
{
    public InlineConstruct AsConstruct => new(ConstructKind.Element, OpenStart, CloseEnd, OpenEnd, CloseStart);
}

/// <summary>
/// Text and background colors in the source: the color command (docs/TextColor-Plan.md, D6).
///
/// The rule is to leave markdown that renders, every time. So a passage - the lines of one
/// paragraph, or one line - is read into what a span may cover - the text after each line's
/// prefix, or one table cell - and what it may not cut through: emphasis, links, code, math,
/// tags. Where a color cannot go, the command says why and writes nothing.
///
/// Every apply works the same way underneath. The stretch of passage it touches is read into its
/// characters, each carrying the colors the palette spans around it give it. The selection's
/// characters take the new color, and the stretch is written back as one canonical span per
/// run of characters that share their colors. That one step is a recolor in place, a split
/// around a selection inside a colored phrase, and a merge when a phrase with one blue word is
/// made red, so the three cannot disagree about what they write.
/// </summary>
internal static partial class ColorSpan
{
    public const string Crossing = "The selection crosses other formatting. Select inside it or all of it.";

    public const string InProtectedBlock = "Color can't go in a code block, a diagram, a math block, front matter or an HTML block.";

    public const string NoText = "There is no text here to color.";

    public static EditResult Apply(EditContext context, ColorKind kind, string? name)
    {
        if (name is not null && !Names(kind).Contains(name, StringComparer.Ordinal))
        {
            return EditResult.None;
        }

        return Run(context, Recoloring.One(kind, name));
    }

    private static EditResult Run(EditContext context, Recoloring recoloring)
    {
        var page = new Page(context);
        TextRange selection = Selections.Normalize(context);

        return selection.IsEmpty
            ? AtCaret(page, selection.Start, recoloring)
            : OverSelection(page, selection, recoloring);
    }

    public static IReadOnlyList<string> Names(ColorKind kind) =>
        kind == ColorKind.Text ? ThemeSlots.TextColorNames : ThemeSlots.TextFillNames;

    /// <summary>
    /// What an apply does to the colors of each character it covers: the one place the new
    /// colors are decided. The color command sets one kind and keeps the other; the format
    /// painter sets both, replacing what was there (docs/TextColor-Plan.md, P2). Everything
    /// downstream - the runs, the refusals, the group rule - is the same for both.
    /// </summary>
    private sealed record Recoloring(Func<PaletteClasses, PaletteClasses> To, string NothingToRemove)
    {
        public static Recoloring One(ColorKind kind, string? name) => new(
            colors => colors.With(kind, name),
            $"There is no {(kind == ColorKind.Text ? "text" : "background")} color here to remove.");

        public static Recoloring Both(PaletteClasses colors) => new(
            _ => colors,
            "There are no colors here to remove.");
    }

    // ------------------------------------------------------------------------ caret

    /// <summary>
    /// With nothing selected: the colored phrase the caret is in changes as a whole, however far
    /// it runs (Paul's rule, 2026-12-04); otherwise the word under the caret is colored, or an
    /// empty span is left with the caret inside it.
    /// </summary>
    private static EditResult AtCaret(Page page, TextPosition caret, Recoloring recoloring)
    {
        int line = caret.Line;

        if (page.Text(line) is not { } text)
        {
            return EditResult.None;
        }

        if (page.IsProtected(line))
        {
            return EditResult.Refused(InProtectedBlock);
        }

        Passage passage = page.PassageAt(line)!;
        LineReading reading = passage.Reading;
        int column = passage.ToColumn(new TextPosition(line, Math.Clamp(caret.Column, 0, text.Length)));

        if (GroupSpan(reading.Palette, column) is { } group)
        {
            return Regroup(page, passage, column, group, recoloring);
        }

        IReadOnlyList<Stretch> parts = passage.PartsOn(line);

        if (parts.Count == 0)
        {
            return EditResult.Refused(NoText);
        }

        if (recoloring.To(default).IsEmpty)
        {
            return EditResult.Refused(recoloring.NothingToRemove);
        }

        Stretch part = Nearest(parts, column);
        column = Math.Clamp(column, part.Start, part.End);
        (int start, int end) = WordAt(passage.Text, column, part);

        if (start < end)
        {
            return OverSegments([new Segment(passage, start, end)], recoloring, new TextRange(passage.ToPosition(start), passage.ToPosition(end)));
        }

        if (Refusal(reading, passage.Text, column, column) is { } refused)
        {
            return EditResult.Refused(refused);
        }

        string open = recoloring.To(default).OpenTag();
        TextPosition at = passage.ToPosition(column);

        return new EditResult(
            [new TextEdit(TextRange.At(at), open + PaletteClasses.CloseTag)],
            TextRange.At(at with { Column = at.Column + open.Length }));
    }

    /// <summary>Recolors the group the caret is in, every passage of it, and keeps the caret where it was in the text.</summary>
    private static EditResult Regroup(Page page, Passage passage, int column, PaletteSpan group, Recoloring recoloring)
    {
        List<TextEdit> edits = [];
        Chain chain = ChainOf(passage, group);
        TextPosition caret = passage.ToPosition(column);

        foreach ((Passage member, Chain span) in GroupPassages(page, passage, chain))
        {
            Change change = Recolor(member, span.Start, span.End, recoloring);

            if (change.Refusal is { } refused)
            {
                return EditResult.Refused(refused);
            }

            if (change.Edit is not { } edit)
            {
                continue;
            }

            edits.Add(edit.Edit);

            if (member == passage)
            {
                // A caret on the markup itself lands on the nearest edge of the words.
                int inText = Math.Clamp(column, chain.First.OpenEnd, chain.Last.CloseStart);
                bool atEnd = inText == chain.Last.CloseStart && inText != chain.First.OpenEnd;

                caret = edit.Map(inText, atEnd);
            }
        }

        return edits.Count == 0 ? EditResult.None : new EditResult(edits, TextRange.At(caret));
    }

    /// <summary>
    /// The palette span the caret is in, edges and tags included. Between two spans that touch,
    /// the one on the left wins: the caret has just finished typing it. Of nested spans, the
    /// innermost.
    /// </summary>
    private static PaletteSpan? GroupSpan(IReadOnlyList<PaletteSpan> palette, int column)
    {
        List<PaletteSpan> candidates = [.. palette.Where(p => p.OpenStart <= column && column <= p.CloseEnd)];

        if (candidates.Any(p => p.CloseEnd == column))
        {
            candidates.RemoveAll(p => p.OpenStart == column);
        }

        return candidates.Count == 0 ? null : candidates.MaxBy(p => p.OpenStart);
    }

    /// <summary>A phrase: one palette span, or several of the same colors meeting across line breaks.</summary>
    private readonly record struct Chain(PaletteSpan First, PaletteSpan Last)
    {
        public int Start => First.OpenStart;

        public int End => Last.CloseEnd;

        public PaletteClasses Classes => First.Classes;
    }

    /// <summary>
    /// The span and any of the same colors it meets across a line break: one ending its line,
    /// the next starting the line below. That is what a document colored one span per line has
    /// (Q3), and it is one phrase to the reader, so it is recolored as one and written back as
    /// one span.
    /// </summary>
    private static Chain ChainOf(Passage passage, PaletteSpan span)
    {
        IReadOnlyList<PaletteSpan> palette = passage.Reading.Palette;
        PaletteSpan first = span;
        PaletteSpan last = span;

        while (passage.Gaps.FirstOrDefault(g => g.End == first.OpenStart) is { IsEmpty: false } gap
            && palette.FirstOrDefault(p => p.CloseEnd == gap.Start && p.Classes == span.Classes) is { CloseEnd: > 0 } before)
        {
            first = before;
        }

        while (passage.Gaps.FirstOrDefault(g => g.Start == last.CloseEnd) is { IsEmpty: false } gap
            && palette.FirstOrDefault(p => p.OpenStart == gap.End && p.Classes == span.Classes) is { CloseEnd: > 0 } after)
        {
            last = after;
        }

        return new Chain(first, last);
    }

    /// <summary>
    /// The passages a group covers (Q4). A phrase that is its passage's whole text runs on
    /// through the passages above and below that are the same: wholly colored in the same
    /// colors, with no blank line between. A list item is a passage, and a multi-line apply over
    /// a list writes a span per item, so a colored list is recolored as the one block the
    /// reader sees.
    /// </summary>
    private static List<(Passage Passage, Chain Chain)> GroupPassages(Page page, Passage passage, Chain chain)
    {
        List<(Passage Passage, Chain Chain)> members = [(passage, chain)];

        if (WholeChain(passage) != chain)
        {
            return members;
        }

        for (Passage? above = page.PassageAt(passage.FirstLine - 1);
            above is not null && WholeChain(above) is { } span && span.Classes == chain.Classes;
            above = page.PassageAt(above.FirstLine - 1))
        {
            members.Insert(0, (above, span));
        }

        for (Passage? below = page.PassageAt(passage.LastLine + 1);
            below is not null && WholeChain(below) is { } span && span.Classes == chain.Classes;
            below = page.PassageAt(below.LastLine + 1))
        {
            members.Add((below, span));
        }

        return members;
    }

    private static Chain? WholeChain(Passage passage)
    {
        if (passage.Whole is not { } whole)
        {
            return null;
        }

        foreach (PaletteSpan span in passage.Reading.Palette.Where(p => p.OpenStart == whole.Start))
        {
            Chain chain = ChainOf(passage, span);

            if (chain.First == span && chain.End == whole.End)
            {
                return chain;
            }
        }

        return null;
    }

    // -------------------------------------------------------------------- selection

    private readonly record struct Segment(Passage Passage, int Start, int End);

    /// <summary>
    /// A selection: in each passage it touches, the part inside the text is colored as one
    /// stretch, across the passage's line breaks (docs/TextColor-Plan.md, section 9). A table
    /// row has each cell colored on its own. A span cannot cross from one block into the next,
    /// so two paragraphs, two list items or a heading and its paragraph get a span each. Blank
    /// lines and lines with nothing to color are passed over.
    /// </summary>
    private static EditResult OverSelection(Page page, TextRange selection, Recoloring recoloring)
    {
        List<Segment> segments = [];
        Passage? previous = null;

        for (int line = selection.Start.Line; line <= selection.End.Line; line++)
        {
            if (page.Text(line) is not { } text)
            {
                continue;
            }

            if (page.IsProtected(line))
            {
                if (text.Trim().Length > 0)
                {
                    return EditResult.Refused(InProtectedBlock);
                }

                continue;
            }

            Passage passage = page.PassageAt(line)!;

            if (passage == previous)
            {
                continue;
            }

            previous = passage;
            int from = passage.ToColumn(Later(selection.Start, new TextPosition(passage.FirstLine, 0)));
            int to = passage.ToColumn(Earlier(selection.End, new TextPosition(passage.LastLine, int.MaxValue)));

            if (passage.Content.IsTableRow)
            {
                foreach (Stretch part in passage.Parts)
                {
                    int start = Math.Max(from, part.Start);
                    int end = Math.Min(to, part.End);

                    if (start < end)
                    {
                        segments.Add(new Segment(passage, start, end));
                    }
                }

                continue;
            }

            // An end in a gap, or in a prefix, steps onto the nearest text inside the selection.
            if (passage.Parts.FirstOrDefault(p => p.End > from) is { IsEmpty: false } first
                && passage.Parts.LastOrDefault(p => p.Start < to) is { IsEmpty: false } last)
            {
                int start = Math.Max(from, first.Start);
                int end = Math.Min(to, last.End);

                if (start < end)
                {
                    segments.Add(new Segment(passage, start, end));
                }
            }
        }

        return segments.Count == 0
            ? EditResult.Refused(NoText)
            : OverSegments(segments, recoloring, selection);
    }

    private static TextPosition Later(TextPosition a, TextPosition b) => Compare(a, b) >= 0 ? a : b;

    private static TextPosition Earlier(TextPosition a, TextPosition b) => Compare(a, b) <= 0 ? a : b;

    private static int Compare(TextPosition a, TextPosition b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    /// <summary>
    /// Colors each segment, all or nothing: one refusal anywhere and nothing is written. The
    /// edits go back in one result, which the editor applies as one undo stop.
    /// </summary>
    private static EditResult OverSegments(List<Segment> segments, Recoloring recoloring, TextRange selection)
    {
        List<PassageEdit> done = [];

        foreach (Segment segment in segments)
        {
            Change change = Recolor(segment.Passage, segment.Start, segment.End, recoloring);

            if (change.Refusal is { } refused)
            {
                return EditResult.Refused(refused);
            }

            if (change.Edit is { } edit)
            {
                done.Add(edit);
            }
        }

        if (done.Count == 0)
        {
            return EditResult.None;
        }

        return new EditResult(
            [.. done.Select(e => e.Edit)],
            new TextRange(Mapped(selection.Start, atEnd: false), Mapped(selection.End, atEnd: true)));

        // Two cells of one table row are two edits on one line, each addressed against the
        // document as it was, so a column past the first is shifted by what the first wrote.
        // An edit never adds or removes a line, so line numbers need no shifting.
        TextPosition Mapped(TextPosition position, bool atEnd)
        {
            int shift = 0;

            foreach (PassageEdit edit in done.OrderBy(e => e.OldStart.Line).ThenBy(e => e.OldStart.Column))
            {
                if (Compare(position, edit.OldStart) >= 0 && Compare(position, edit.OldEnd) <= 0)
                {
                    TextPosition mapped = edit.Map(edit.Passage.ToColumn(position), atEnd);

                    return mapped.Line == position.Line ? mapped with { Column = mapped.Column + shift } : mapped;
                }

                if (edit.OldEnd.Line == position.Line && position.Column > edit.OldEnd.Column)
                {
                    shift += edit.NewEnd.Column - edit.OldEnd.Column;
                }
            }

            return position with { Column = position.Column + shift };
        }
    }

    // ------------------------------------------------------------------- one stretch

    /// <summary>
    /// One passage's rewrite: the stretch replaced, where it was and where its end is now, and
    /// where an old column lands. At a boundary between runs, a start lands after the opening
    /// tag and an end before the closing one, so a selection stays on the words rather than
    /// taking in the markup.
    /// </summary>
    private sealed record PassageEdit(
        Passage Passage,
        TextEdit Edit,
        TextPosition OldStart,
        TextPosition OldEnd,
        TextPosition NewEnd,
        Func<int, bool, TextPosition> MapColumn)
    {
        public TextPosition Map(int column, bool atEnd) => MapColumn(column, atEnd);
    }

    private readonly record struct Change(PassageEdit? Edit, string? Refusal);

    /// <summary>
    /// The edit replacing [<paramref name="start"/>, <paramref name="end"/>) of a passage with
    /// <paramref name="written"/>, which keeps every line break the stretch held.
    /// </summary>
    private static PassageEdit EditOf(Passage passage, int start, int end, string written, Func<int, bool, int> map)
    {
        TextPosition from = passage.ToPosition(start);
        TextPosition to = passage.ToPosition(end);
        string after = string.Concat(passage.Text.AsSpan(0, start), written, passage.Text.AsSpan(end));

        return new PassageEdit(
            passage,
            new TextEdit(new TextRange(from, to), written),
            from,
            to,
            PositionIn(after, passage.FirstLine, start + written.Length),
            (column, atEnd) => PositionIn(after, passage.FirstLine, map(column, atEnd)));
    }

    private static TextPosition PositionIn(string text, int firstLine, int offset)
    {
        int line = firstLine;
        int lineStart = 0;

        for (int i = 0; i < offset; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(line, offset - lineStart);
    }

    /// <summary>
    /// Gives the characters in [<paramref name="start"/>, <paramref name="end"/>) of a passage
    /// these colors, and writes the stretch back as canonical spans.
    /// </summary>
    private static Change Recolor(Passage passage, int start, int end, Recoloring recoloring)
    {
        string text = passage.Text;
        LineReading reading = passage.Reading;

        if (Refusal(reading, text, start, end) is { } refused)
        {
            return new Change(null, refused);
        }

        // The stretch grows to the palette spans holding the selection: their words are
        // written back too, either side of it.
        List<PaletteSpan> holding = [.. reading.Palette.Where(p => p.OpenStart <= start && end <= p.CloseEnd)];
        int regionStart = holding.Count == 0 ? start : Math.Min(start, holding.Min(p => p.OpenStart));
        int regionEnd = holding.Count == 0 ? end : Math.Max(end, holding.Max(p => p.CloseEnd));

        Flattened flat = Flatten(passage, regionStart, regionEnd, start, end, recoloring);
        Written written = Write(flat);

        bool valid = written.Runs.All(run =>
            Crossed(reading.Barriers, flat.Origins[run.First], flat.EndOf(run.Last)) is null
            && !LoneBackslashBefore(text, flat.Origins[run.First])
            && !LoneBackslashBefore(text, flat.EndOf(run.Last)));

        if (!valid)
        {
            return Nested(passage, holding, start, end, recoloring);
        }

        if (string.Equals(written.Text, text[regionStart..regionEnd], StringComparison.Ordinal))
        {
            return new Change(null, null);
        }

        int delta = written.Text.Length - (regionEnd - regionStart);

        int Map(int column, bool atEnd)
        {
            if (column < regionStart)
            {
                return column;
            }

            if (column > regionEnd)
            {
                return column + delta;
            }

            // Inside a gap, the column keeps its place in the gap, which is written back whole.
            for (int g = 0; g < flat.Origins.Count; g++)
            {
                if (flat.IsGap[g] && flat.Origins[g] < column && column < flat.EndOf(g))
                {
                    return regionStart + written.PieceAt[g] + (column - flat.Origins[g]);
                }
            }

            int k = flat.Origins.FindIndex(origin => origin >= column);
            k = k < 0 ? flat.Origins.Count : k;

            return regionStart + (atEnd ? written.CloseAt[k] : written.OpenAt[k]);
        }

        return new Change(EditOf(passage, regionStart, regionEnd, written.Text, Map), null);
    }

    /// <summary>
    /// The fallback when flat runs would cut through other formatting: a selection inside a
    /// colored phrase that also holds bold, say. The piece either side of it would hold one of
    /// the bold's markers, so instead the selection gets a span of its own, inside the one
    /// around it, carrying every color it should show. A span inside a span is the one shape
    /// the command otherwise never writes, and it is used only where flat runs cannot be, and
    /// never across a line break.
    /// </summary>
    private static Change Nested(Passage passage, List<PaletteSpan> holding, int start, int end, Recoloring recoloring)
    {
        string text = passage.Text;
        bool holdsSpans = passage.Reading.Palette.Any(p => p.OpenStart >= start && p.CloseEnd <= end);
        bool crossesBreak = passage.Gaps.Any(g => start < g.End && g.Start < end);

        if (holding.Count == 0 || holdsSpans || crossesBreak)
        {
            return new Change(null, Crossing);
        }

        PaletteClasses around = Effective(holding.OrderBy(p => p.OpenStart));
        PaletteClasses wanted = recoloring.To(around);

        if (wanted == around)
        {
            return new Change(null, null);
        }

        // A span inside a span can add a color or change one, but never take one away: the
        // outer span's color still shows through. So taking a kind off here is refused rather
        // than written as a span that changes nothing.
        if ((around.Text is not null && wanted.Text is null) || (around.Fill is not null && wanted.Fill is null))
        {
            return new Change(null, Crossing);
        }

        string open = wanted.OpenTag();
        string written = open + text[start..end] + PaletteClasses.CloseTag;

        int Map(int column, bool atEnd) =>
            column < start ? column
            : column > end ? column + open.Length + PaletteClasses.CloseTag.Length
            : column + open.Length;

        return new Change(EditOf(passage, start, end, written, Map), null);
    }

    /// <summary>
    /// The stretch's pieces, each with the colors it will wear and the column it came from. A
    /// piece is one character of text, or a whole gap between two lines, which is never split.
    /// </summary>
    private sealed record Flattened(List<string> Pieces, List<int> Origins, List<PaletteClasses> Classes, List<bool> IsGap, PaletteClasses Empty)
    {
        public int EndOf(int k) => Origins[k] + Pieces[k].Length;
    }

    private static Flattened Flatten(Passage passage, int regionStart, int regionEnd, int start, int end, Recoloring recoloring)
    {
        string text = passage.Text;
        Dictionary<int, PaletteSpan> opens = [];
        Dictionary<int, PaletteSpan> closes = [];

        foreach (PaletteSpan span in passage.Reading.Palette.Where(p => p.OpenStart >= regionStart && p.CloseEnd <= regionEnd))
        {
            opens[span.OpenStart] = span;
            closes[span.CloseStart] = span;
        }

        List<PaletteSpan> open = [];
        List<string> pieces = [];
        List<int> origins = [];
        List<PaletteClasses> classes = [];
        List<bool> isGap = [];
        PaletteClasses empty = default;

        for (int at = regionStart; at < regionEnd;)
        {
            if (opens.TryGetValue(at, out PaletteSpan opening))
            {
                open.Add(opening);
                at = opening.OpenEnd;

                // A span with no words still wears colors: it is written back with them, empty.
                if (opening.OpenEnd == opening.CloseStart)
                {
                    empty = recoloring.To(Effective(open));
                }

                continue;
            }

            if (closes.TryGetValue(at, out PaletteSpan closing) && open.Contains(closing))
            {
                open.Remove(closing);
                at = closing.CloseEnd;

                continue;
            }

            if (passage.Gaps.FirstOrDefault(g => g.Start == at) is { IsEmpty: false } gap)
            {
                pieces.Add(text[gap.Start..gap.End]);
                origins.Add(at);
                classes.Add(default);
                isGap.Add(true);
                at = gap.End;

                continue;
            }

            PaletteClasses wearing = Effective(open);

            if (at >= start && at < end)
            {
                wearing = recoloring.To(wearing);
            }

            pieces.Add(text[at].ToString());
            origins.Add(at);
            classes.Add(wearing);
            isGap.Add(false);
            at++;
        }

        // A gap wears the colors of the words either side when they agree, and so the run goes
        // straight across it. Where they differ it wears none: the span before it closes at the
        // end of its line, and the next opens at the start of the line below.
        for (int k = 0; k < pieces.Count; k++)
        {
            if (isGap[k])
            {
                int before = isGap.FindLastIndex(k, g => !g);
                int after = isGap.FindIndex(k, g => !g);
                PaletteClasses left = before < 0 ? default : classes[before];
                PaletteClasses right = after < 0 ? default : classes[after];

                classes[k] = left == right ? left : default;
            }
        }

        return new Flattened(pieces, origins, classes, isGap, empty);
    }

    /// <summary>
    /// The written stretch. For each piece: where its run's opening tag ends, where the previous
    /// run's closing tag starts, and where the piece itself was written. That is how a column is
    /// mapped through the rewrite.
    /// </summary>
    private sealed record Written(string Text, int[] OpenAt, int[] CloseAt, int[] PieceAt, List<(int First, int Last)> Runs);

    /// <summary>Writes the pieces back, one span per run of shared colors.</summary>
    private static Written Write(Flattened flat)
    {
        int count = flat.Origins.Count;
        StringBuilder written = new();
        int[] openAt = new int[count + 1];
        int[] closeAt = new int[count + 1];
        int[] pieceAt = new int[count + 1];
        List<(int First, int Last)> runs = [];

        if (count == 0)
        {
            if (!flat.Empty.IsEmpty)
            {
                written.Append(flat.Empty.OpenTag());
                openAt[0] = closeAt[0] = written.Length;
                written.Append(PaletteClasses.CloseTag);
            }

            return new Written(written.ToString(), openAt, closeAt, pieceAt, runs);
        }

        int runStart = 0;

        for (int k = 0; k <= count; k++)
        {
            bool boundary = k == 0 || k == count || flat.Classes[k] != flat.Classes[k - 1];

            if (!boundary)
            {
                openAt[k] = closeAt[k] = pieceAt[k] = written.Length;
                written.Append(flat.Pieces[k]);

                continue;
            }

            closeAt[k] = written.Length;

            if (k > 0 && !flat.Classes[k - 1].IsEmpty)
            {
                written.Append(PaletteClasses.CloseTag);
                runs.Add((runStart, k - 1));
            }

            if (k < count && !flat.Classes[k].IsEmpty)
            {
                written.Append(flat.Classes[k].OpenTag());
            }

            openAt[k] = pieceAt[k] = written.Length;
            runStart = k;

            if (k < count)
            {
                written.Append(flat.Pieces[k]);
            }
        }

        return new Written(written.ToString(), openAt, closeAt, pieceAt, runs);
    }

    /// <summary>The colors nested palette spans give their words: the innermost of each kind wins.</summary>
    private static PaletteClasses Effective(IEnumerable<PaletteSpan> outermostFirst)
    {
        PaletteClasses result = default;

        foreach (PaletteSpan span in outermostFirst)
        {
            result = new PaletteClasses(span.Classes.Text ?? result.Text, span.Classes.Fill ?? result.Fill);
        }

        return result;
    }

    // -------------------------------------------------------------------- refusals

    /// <summary>
    /// Why a span cannot open at <paramref name="start"/> and close at <paramref name="end"/>, or
    /// null when it can. Either end inside a construct is a crossing unless both ends are in text
    /// the construct holds; both inside one that holds no text names it instead.
    /// </summary>
    private static string? Refusal(LineReading reading, string text, int start, int end)
    {
        if (Crossed(reading.Barriers, start, end) is { } construct)
        {
            bool bothInside = construct.Start < start && end < construct.End;

            return bothInside && Inside(construct, start) is { } what ? $"Color can't go inside {what}." : Crossing;
        }

        if (reading.Palette.Any(p => Crosses(p.AsConstruct, start, end)))
        {
            return Crossing;
        }

        return LoneBackslashBefore(text, start) || LoneBackslashBefore(text, end) ? Crossing : null;
    }

    private static string? Inside(InlineConstruct construct, int at) => construct.Kind switch
    {
        ConstructKind.Code => "inline code",
        ConstructKind.Math => "math",
        ConstructKind.Link when at > construct.InnerEnd => "a link's address",
        ConstructKind.Image => "an image",
        ConstructKind.Autolink => "a link",
        ConstructKind.Tag => "an HTML tag",
        ConstructKind.Emoji => "an emoji code",
        ConstructKind.Attribute => "an attribute",
        ConstructKind.FootnoteReference => "a footnote reference",
        _ => null,
    };

    private static InlineConstruct? Crossed(IReadOnlyList<InlineConstruct> constructs, int start, int end)
    {
        foreach (InlineConstruct construct in constructs)
        {
            if (Crosses(construct, start, end))
            {
                return construct;
            }
        }

        return null;
    }

    private static bool Crosses(InlineConstruct construct, int start, int end)
    {
        if (construct.Kind == ConstructKind.Dangling)
        {
            return start == end
                ? construct.Start < start && start < construct.End
                : start < construct.End && construct.Start < end;
        }

        bool startInside = construct.Start < start && start < construct.End;
        bool endInside = construct.Start < end && end < construct.End;

        if (!startInside && !endInside)
        {
            return false;
        }

        return !(startInside && endInside && construct.HasInner
            && construct.InnerStart <= start && end <= construct.InnerEnd);
    }

    /// <summary>
    /// Whether a tag written at <paramref name="at"/> would follow a backslash that escapes it:
    /// <c>a\&lt;/span&gt;</c> is a literal angle bracket, and the span would never close.
    /// </summary>
    private static bool LoneBackslashBefore(string text, int at)
    {
        int slashes = 0;

        while (at - slashes - 1 >= 0 && text[at - slashes - 1] == '\\')
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    // ---------------------------------------------------------------------- reading

    private static Stretch Nearest(IReadOnlyList<Stretch> parts, int column) =>
        parts.MinBy(p => column < p.Start ? p.Start - column : column > p.End ? column - p.End : 0);

    private static (int Start, int End) WordAt(string text, int caret, Stretch part)
    {
        static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';

        int start = caret;
        int end = caret;

        while (start > part.Start && IsWordCharacter(text[start - 1]))
        {
            start--;
        }

        while (end < part.End && IsWordCharacter(text[end]))
        {
            end++;
        }

        return (start, end);
    }

    /// <summary>
    /// The colors a span's attributes name, or null when it is not a palette span: it must carry
    /// one attribute, <c>class</c>, naming only shared colors. Tag and attribute names are read in
    /// any case and either quote; the class names themselves are case-sensitive, as in a browser.
    /// </summary>
    private static PaletteClasses? ClassesOf(string attributes)
    {
        if (SoleClass().Match(attributes) is not { Success: true } match)
        {
            return null;
        }

        string[] tokens = match.Groups["value"].Value.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        string? text = null;
        string? fill = null;

        foreach (string token in tokens)
        {
            if (token.StartsWith("mq-bg-", StringComparison.Ordinal) && ThemeSlots.TextFillNames.Contains(token[6..], StringComparer.Ordinal))
            {
                fill = token[6..];
            }
            else if (token.StartsWith("mq-", StringComparison.Ordinal) && ThemeSlots.TextColorNames.Contains(token[3..], StringComparer.Ordinal))
            {
                text = token[3..];
            }
            else
            {
                return null;
            }
        }

        return tokens.Length == 0 ? null : new PaletteClasses(text, fill);
    }

    [GeneratedRegex(@"^\s+class\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'=<>`]+))\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SoleClass();
}
