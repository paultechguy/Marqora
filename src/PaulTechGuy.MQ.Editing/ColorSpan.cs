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
/// The rule is to leave markdown that renders, every time. So a line is read into what a span
/// may cover - the text after its prefix, or one table cell - and what it may not cut through:
/// emphasis, links, code, math, tags. Where a color cannot go, the command says why and writes
/// nothing.
///
/// Every apply works the same way underneath. The stretch of line it touches is read into its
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

        LineReading reading = page.Read(line);
        int column = Math.Clamp(caret.Column, 0, text.Length);

        if (GroupSpan(reading.Palette, column) is { } group)
        {
            return Regroup(page, line, column, group, recoloring);
        }

        if (reading.Content.Parts.Count == 0)
        {
            return EditResult.Refused(NoText);
        }

        if (recoloring.To(default).IsEmpty)
        {
            return EditResult.Refused(recoloring.NothingToRemove);
        }

        Stretch part = Nearest(reading.Content.Parts, column);
        column = Math.Clamp(column, part.Start, part.End);
        (int start, int end) = WordAt(text, column, part);

        if (start < end)
        {
            return OverSegments(page, [new Segment(line, start, end)], recoloring, new TextRange(new TextPosition(line, start), new TextPosition(line, end)));
        }

        if (Refusal(reading, text, column, column) is { } refused)
        {
            return EditResult.Refused(refused);
        }

        string open = recoloring.To(default).OpenTag();
        var at = new TextPosition(line, column);

        return new EditResult(
            [new TextEdit(TextRange.At(at), open + PaletteClasses.CloseTag)],
            TextRange.At(new TextPosition(line, column + open.Length)));
    }

    /// <summary>Recolors the group the caret is in, every line of it, and keeps the caret where it was in the text.</summary>
    private static EditResult Regroup(Page page, int line, int column, PaletteSpan group, Recoloring recoloring)
    {
        List<TextEdit> edits = [];
        TextPosition caret = new(line, column);

        foreach ((int member, PaletteSpan span) in GroupLines(page, line, group))
        {
            Change change = Recolor(page, member, span.OpenStart, span.CloseEnd, recoloring);

            if (change.Refusal is { } refused)
            {
                return EditResult.Refused(refused);
            }

            if (change.Edit is not { } edit)
            {
                continue;
            }

            edits.Add(edit.Edit);

            if (member == line)
            {
                // A caret on the markup itself lands on the nearest edge of the words.
                int inText = Math.Clamp(column, span.OpenEnd, span.CloseStart);
                bool atEnd = inText == span.CloseStart && inText != span.OpenEnd;

                caret = new TextPosition(line, edit.Map(inText, atEnd));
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

    /// <summary>
    /// The lines a group covers. A span that is its line's whole text runs on through the lines
    /// above and below that are the same: whole-line spans of the same colors, with no blank
    /// line between. That is what one multi-line apply writes, so a colored note is recolored as
    /// the one block the reader sees.
    /// </summary>
    private static List<(int Line, PaletteSpan Span)> GroupLines(Page page, int line, PaletteSpan group)
    {
        List<(int Line, PaletteSpan Span)> lines = [(line, group)];

        if (WholeLineSpan(page, line) != group)
        {
            return lines;
        }

        for (int above = line - 1; WholeLineSpan(page, above) is { } span && span.Classes == group.Classes; above--)
        {
            lines.Insert(0, (above, span));
        }

        for (int below = line + 1; WholeLineSpan(page, below) is { } span && span.Classes == group.Classes; below++)
        {
            lines.Add((below, span));
        }

        return lines;
    }

    private static PaletteSpan? WholeLineSpan(Page page, int line)
    {
        if (page.Text(line) is null || page.IsProtected(line) || page.Read(line) is not { Content.Whole: { } whole } reading)
        {
            return null;
        }

        foreach (PaletteSpan span in reading.Palette)
        {
            if (span.OpenStart == whole.Start && span.CloseEnd == whole.End)
            {
                return span;
            }
        }

        return null;
    }

    // -------------------------------------------------------------------- selection

    private readonly record struct Segment(int Line, int Start, int End);

    /// <summary>
    /// A selection: on each line it touches, the part inside the line's text - or inside each
    /// table cell - is colored on its own. One span across lines would break at a list item or a
    /// paragraph, and per line is right everywhere. Blank lines and lines with nothing to color
    /// are passed over.
    /// </summary>
    private static EditResult OverSelection(Page page, TextRange selection, Recoloring recoloring)
    {
        List<Segment> segments = [];

        for (int line = selection.Start.Line; line <= selection.End.Line; line++)
        {
            if (page.Text(line) is not { } text)
            {
                continue;
            }

            if (text.Trim().Length > 0 && page.IsProtected(line))
            {
                return EditResult.Refused(InProtectedBlock);
            }

            int from = line == selection.Start.Line ? selection.Start.Column : 0;
            int to = line == selection.End.Line ? selection.End.Column : text.Length;

            foreach (Stretch part in page.Read(line).Content.Parts)
            {
                int start = Math.Max(from, part.Start);
                int end = Math.Min(to, part.End);

                if (start < end)
                {
                    segments.Add(new Segment(line, start, end));
                }
            }
        }

        return segments.Count == 0
            ? EditResult.Refused(NoText)
            : OverSegments(page, segments, recoloring, selection);
    }

    /// <summary>
    /// Colors each segment, all or nothing: one refusal anywhere and nothing is written. The
    /// edits go back in one result, which the editor applies as one undo stop.
    /// </summary>
    private static EditResult OverSegments(Page page, List<Segment> segments, Recoloring recoloring, TextRange selection)
    {
        List<LineEdit> done = [];

        foreach (Segment segment in segments)
        {
            Change change = Recolor(page, segment.Line, segment.Start, segment.End, recoloring);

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
        // line as it was, so a column past the first is shifted by what the first wrote.
        TextPosition Mapped(TextPosition position, bool atEnd)
        {
            int column = position.Column;
            int shift = 0;

            foreach (LineEdit edit in done.Where(e => e.Line == position.Line).OrderBy(e => e.Start))
            {
                if (column >= edit.Start && column <= edit.End)
                {
                    return new TextPosition(position.Line, edit.Map(column, atEnd) + shift);
                }

                if (column > edit.End)
                {
                    shift += edit.Edit.Text.Length - (edit.End - edit.Start);
                }
            }

            return new TextPosition(position.Line, column + shift);
        }
    }

    // ------------------------------------------------------------------- one stretch

    /// <summary>One line's rewrite: the stretch replaced, its new text, and where old columns land.</summary>
    private sealed record LineEdit(int Line, int Start, int End, TextEdit Edit, Func<int, bool, int> MapColumn)
    {
        /// <summary>
        /// Where an old column in the stretch is now. At a boundary between runs, a start lands
        /// after the opening tag and an end before the closing one, so a selection stays on
        /// the words rather than taking in the markup.
        /// </summary>
        public int Map(int column, bool atEnd) => MapColumn(column, atEnd);
    }

    private readonly record struct Change(LineEdit? Edit, string? Refusal);

    /// <summary>
    /// Gives the characters in [<paramref name="start"/>, <paramref name="end"/>) of a line this
    /// kind of color, and writes the stretch back as canonical spans.
    /// </summary>
    private static Change Recolor(Page page, int line, int start, int end, Recoloring recoloring)
    {
        string text = page.Text(line)!;
        LineReading reading = page.Read(line);

        if (Refusal(reading, text, start, end) is { } refused)
        {
            return new Change(null, refused);
        }

        // The stretch grows to the palette spans holding the selection: their words are
        // written back too, either side of it.
        List<PaletteSpan> holding = [.. reading.Palette.Where(p => p.OpenStart <= start && end <= p.CloseEnd)];
        int regionStart = holding.Count == 0 ? start : Math.Min(start, holding.Min(p => p.OpenStart));
        int regionEnd = holding.Count == 0 ? end : Math.Max(end, holding.Max(p => p.CloseEnd));

        Flattened flat = Flatten(text, reading.Palette, regionStart, regionEnd, start, end, recoloring);
        (string written, int[] openAt, int[] closeAt, List<(int First, int Last)> runs) = Write(flat);

        bool valid = runs.All(run =>
            Crossed(reading.Barriers, flat.Origins[run.First], flat.Origins[run.Last] + 1) is null
            && !LoneBackslashBefore(text, flat.Origins[run.First])
            && !LoneBackslashBefore(text, flat.Origins[run.Last] + 1));

        if (!valid)
        {
            return Nested(text, line, reading, holding, start, end, recoloring);
        }

        if (string.Equals(written, text[regionStart..regionEnd], StringComparison.Ordinal))
        {
            return new Change(null, null);
        }

        int delta = written.Length - (regionEnd - regionStart);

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

            int k = flat.Origins.FindIndex(origin => origin >= column);
            k = k < 0 ? flat.Origins.Count : k;

            return regionStart + (atEnd ? closeAt[k] : openAt[k]);
        }

        var range = new TextRange(new TextPosition(line, regionStart), new TextPosition(line, regionEnd));
        var edit = new LineEdit(line, regionStart, regionEnd, new TextEdit(range, written), Map);

        return new Change(edit, null);
    }

    /// <summary>
    /// The fallback when flat runs would cut through other formatting: a selection inside a
    /// colored phrase that also holds bold, say. The piece either side of it would hold one of
    /// the bold's markers, so instead the selection gets a span of its own, inside the one
    /// around it, carrying every color it should show. A span inside a span is the one shape
    /// the command otherwise never writes, and it is used only where flat runs cannot be.
    /// </summary>
    private static Change Nested(string text, int line, LineReading reading, List<PaletteSpan> holding, int start, int end, Recoloring recoloring)
    {
        bool holdsSpans = reading.Palette.Any(p => p.OpenStart >= start && p.CloseEnd <= end);

        if (holding.Count == 0 || holdsSpans)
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
        var range = new TextRange(new TextPosition(line, start), new TextPosition(line, end));

        int Map(int column, bool atEnd) =>
            column < start ? column
            : column > end ? column + open.Length + PaletteClasses.CloseTag.Length
            : column + open.Length;

        var edit = new LineEdit(line, start, end, new TextEdit(range, written), Map);

        return new Change(edit, null);
    }

    /// <summary>The stretch's words, each with the colors it will wear and the column it came from.</summary>
    private sealed record Flattened(StringBuilder Characters, List<int> Origins, List<PaletteClasses> Classes, PaletteClasses Empty);

    private static Flattened Flatten(string text, IReadOnlyList<PaletteSpan> palette, int regionStart, int regionEnd, int start, int end, Recoloring recoloring)
    {
        Dictionary<int, PaletteSpan> opens = [];
        Dictionary<int, PaletteSpan> closes = [];

        foreach (PaletteSpan span in palette.Where(p => p.OpenStart >= regionStart && p.CloseEnd <= regionEnd))
        {
            opens[span.OpenStart] = span;
            closes[span.CloseStart] = span;
        }

        List<PaletteSpan> open = [];
        StringBuilder characters = new();
        List<int> origins = [];
        List<PaletteClasses> classes = [];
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

            PaletteClasses wearing = Effective(open);

            if (at >= start && at < end)
            {
                wearing = recoloring.To(wearing);
            }

            characters.Append(text[at]);
            origins.Add(at);
            classes.Add(wearing);
            at++;
        }

        return new Flattened(characters, origins, classes, empty);
    }

    /// <summary>
    /// Writes the words back, one span per run of shared colors. For each word it records where
    /// its run's opening tag ends and where the previous run's closing tag starts, which is how a
    /// column is mapped through the rewrite.
    /// </summary>
    private static (string Text, int[] OpenAt, int[] CloseAt, List<(int First, int Last)> Runs) Write(Flattened flat)
    {
        int count = flat.Origins.Count;
        StringBuilder written = new();
        int[] openAt = new int[count + 1];
        int[] closeAt = new int[count + 1];
        List<(int First, int Last)> runs = [];

        if (count == 0)
        {
            if (!flat.Empty.IsEmpty)
            {
                written.Append(flat.Empty.OpenTag());
                openAt[0] = closeAt[0] = written.Length;
                written.Append(PaletteClasses.CloseTag);
            }

            return (written.ToString(), openAt, closeAt, runs);
        }

        int runStart = 0;

        for (int k = 0; k <= count; k++)
        {
            bool boundary = k == 0 || k == count || flat.Classes[k] != flat.Classes[k - 1];

            if (!boundary)
            {
                openAt[k] = closeAt[k] = written.Length;
                written.Append(flat.Characters[k]);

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

            openAt[k] = written.Length;
            runStart = k;

            if (k < count)
            {
                written.Append(flat.Characters[k]);
            }
        }

        return (written.ToString(), openAt, closeAt, runs);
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

    /// <summary>A line as the command sees it: where its text is, its palette spans, and what a span may not cut.</summary>
    private sealed record LineReading(LineContent Content, IReadOnlyList<PaletteSpan> Palette, IReadOnlyList<InlineConstruct> Barriers);

    /// <summary>The document, read lazily one line at a time, with its protected blocks found once.</summary>
    private sealed class Page(EditContext context)
    {
        private readonly bool[] _protected = MarkdownRegionScanner.FindProtectedLines(context.Lines, includeIndentedCode: true, includeMathAndHtml: true);

        private readonly Dictionary<int, LineReading> _read = [];

        public string? Text(int line) => context.LineAt(line);

        public bool IsProtected(int line) => _protected[line - context.FirstLine];

        public LineReading Read(int line)
        {
            if (_read.TryGetValue(line, out LineReading? reading))
            {
                return reading;
            }

            string text = context.LineAt(line)!;
            InlineReading inline = InlineMarks.Read(text);
            List<PaletteSpan> palette = [];
            List<InlineConstruct> barriers = [.. inline.Constructs];

            foreach (InlineElement element in inline.Elements)
            {
                if (string.Equals(element.Open.Name, "span", StringComparison.OrdinalIgnoreCase)
                    && ClassesOf(element.Open.Attributes) is { } classes)
                {
                    palette.Add(new PaletteSpan(element.Open.Start, element.Open.End, element.Close.Start, element.Close.End, classes));
                }
                else
                {
                    barriers.Add(new InlineConstruct(ConstructKind.Element, element.Open.Start, element.Close.End, element.Open.End, element.Close.Start));
                }
            }

            foreach (InlineTag tag in inline.LooseTags)
            {
                barriers.Add(new InlineConstruct(ConstructKind.Tag, tag.Start, tag.End));
            }

            palette.Sort((x, y) => x.OpenStart.CompareTo(y.OpenStart));
            reading = new LineReading(LineContents.Of(context.Lines, line - context.FirstLine), palette, barriers);
            _read[line] = reading;

            return reading;
        }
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
