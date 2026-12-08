// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// The unit the color command works in: the lines of one paragraph (docs/TextColor-Plan.md,
/// section 9). Markdown reads a line break inside a paragraph as a space, and one span per
/// line left that space outside every span, so a background showed a white gap at each break.
/// A span across the lines of a paragraph renders as one element, the breaks inside it.
/// </summary>
internal static partial class ColorSpan
{
    /// <summary>A line as the command sees it: where its text is, its palette spans, and what a span may not cut.</summary>
    private sealed record LineReading(LineContent Content, IReadOnlyList<PaletteSpan> Palette, IReadOnlyList<InlineConstruct> Barriers);

    /// <summary>
    /// One or more lines of one paragraph, addressed by a single column: the lines joined by
    /// <c>\n</c>, so a passage of one line is that line and its columns are the line's own.
    ///
    /// Between the text of one line and the next sits a gap: the first line's trailing space or
    /// hard break, the newline, and the next line's indentation or <c>&gt;</c> markers. Markdown
    /// reads a gap as a line break, so a span may run across one, but a tag is never written
    /// inside one. The reading is taken with each gap blanked, apart from its newline, so the
    /// inline markup is read as markdown reads it, prefixes gone, at the same columns.
    /// </summary>
    private sealed class Passage
    {
        private readonly int[] _bases;

        public Passage(int firstLine, IReadOnlyList<string> lines, LineContent content, LineReading reading, IReadOnlyList<Stretch> gaps, int[] bases)
        {
            FirstLine = firstLine;
            LastLine = firstLine + lines.Count - 1;
            Text = string.Join('\n', lines);
            Content = content;
            Reading = reading;
            Gaps = gaps;
            _bases = bases;
        }

        public int FirstLine { get; }

        public int LastLine { get; }

        /// <summary>The source, lines joined by <c>\n</c>: what is written back.</summary>
        public string Text { get; }

        public LineContent Content { get; }

        public LineReading Reading { get; }

        /// <summary>Between one line's text and the next line's, in order. Empty for one line.</summary>
        public IReadOnlyList<Stretch> Gaps { get; }

        public IReadOnlyList<Stretch> Parts => Content.Parts;

        /// <summary>Every line's text, from the first line's start to the last line's end; null for a table row or a line with none.</summary>
        public Stretch? Whole => !Content.IsTableRow && Parts.Count > 0 ? new Stretch(Parts[0].Start, Parts[^1].End) : null;

        public int ToColumn(TextPosition position)
        {
            int index = Math.Clamp(position.Line - FirstLine, 0, _bases.Length - 1);
            int length = (index + 1 < _bases.Length ? _bases[index + 1] - 1 : Text.Length) - _bases[index];

            return _bases[index] + Math.Clamp(position.Column, 0, length);
        }

        public TextPosition ToPosition(int column)
        {
            int index = _bases.Length - 1;

            while (index > 0 && _bases[index] > column)
            {
                index--;
            }

            return new TextPosition(FirstLine + index, column - _bases[index]);
        }

        /// <summary>The parts on one line of the passage: the caret's own line is where its word is looked for.</summary>
        public IReadOnlyList<Stretch> PartsOn(int line) =>
            [.. Parts.Where(p => ToPosition(p.Start).Line == line)];
    }

    /// <summary>The document, read lazily a passage at a time, with its protected blocks found once.</summary>
    private sealed class Page(EditContext context)
    {
        private readonly bool[] _protected = MarkdownRegionScanner.FindProtectedLines(context.Lines, includeIndentedCode: true, includeMathAndHtml: true);

        private readonly Dictionary<int, Passage> _passages = [];

        public string? Text(int line) => context.LineAt(line);

        public bool IsProtected(int line) => _protected[line - context.FirstLine];

        /// <summary>The passage holding a line, or null for a line outside the document or in a protected block.</summary>
        public Passage? PassageAt(int line)
        {
            if (Text(line) is null || IsProtected(line))
            {
                return null;
            }

            if (_passages.TryGetValue(line, out Passage? passage))
            {
                return passage;
            }

            int first = line;
            int last = line;

            while (Joins(first - 1, first))
            {
                first--;
            }

            while (Joins(last, last + 1))
            {
                last++;
            }

            passage = Build(first, last);

            for (int member = first; member <= last; member++)
            {
                _passages[member] = passage;
            }

            return passage;
        }

        private LineContent ContentOf(int line) => LineContents.Of(context.Lines, line - context.FirstLine);

        /// <summary>
        /// Whether the line below continues the paragraph of the line above (Q1): the same depth
        /// of quote, nothing on it that starts a block of its own, and, under a list item, a
        /// footnote or a definition, indented to show it belongs there. A lazy continuation, with
        /// its markers left off, ends the run. Joining two lines of different blocks would write
        /// a span markdown cannot render, so every doubt here falls on the side of not joining.
        /// </summary>
        private bool Joins(int above, int below)
        {
            if (Text(above) is not { } upper || Text(below) is not { } lower || IsProtected(above) || IsProtected(below)
                || ContentOf(above).Whole is null || ContentOf(below).Whole is null)
            {
                return false;
            }

            Shape top = ShapeOf(upper);
            Shape bottom = ShapeOf(lower);

            if (top.Depth != bottom.Depth || top.Heading || bottom.Heading || bottom.Opener)
            {
                return false;
            }

            return bottom.Indent > 0 || !(top.Opener || top.Indent > 0);
        }

        private Passage Build(int first, int last)
        {
            List<string> lines = [];

            for (int line = first; line <= last; line++)
            {
                lines.Add(Text(line)!);
            }

            int[] bases = new int[lines.Count];

            for (int i = 1; i < lines.Count; i++)
            {
                bases[i] = bases[i - 1] + lines[i - 1].Length + 1;
            }

            if (lines.Count == 1)
            {
                LineContent single = ContentOf(first);

                return new Passage(first, lines, single, Read(lines[0], single), [], bases);
            }

            List<Stretch> parts = [];
            StringBuilder blanked = new(string.Join('\n', lines));

            for (int i = 0; i < lines.Count; i++)
            {
                Stretch part = ContentOf(first + i).Whole!.Value;

                parts.Add(new Stretch(bases[i] + part.Start, bases[i] + part.End));

                if (i > 0)
                {
                    Blank(blanked, bases[i], bases[i] + part.Start);
                }

                if (i < lines.Count - 1)
                {
                    Blank(blanked, bases[i] + part.End, bases[i] + lines[i].Length);
                }
            }

            List<Stretch> gaps = [];

            for (int i = 0; i + 1 < parts.Count; i++)
            {
                gaps.Add(new Stretch(parts[i].End, parts[i + 1].Start));
            }

            var content = new LineContent(parts, false);

            return new Passage(first, lines, content, Read(blanked.ToString(), content), gaps, bases);
        }

        private static void Blank(StringBuilder text, int start, int end)
        {
            for (int at = start; at < end; at++)
            {
                text[at] = ' ';
            }
        }

        private static LineReading Read(string text, LineContent content)
        {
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

            return new LineReading(content, palette, barriers);
        }
    }

    /// <summary>
    /// What a line's prefix says about the block it is in, as far as joining lines needs.
    /// <paramref name="Opener"/> is a list marker, a footnote label or a definition's colon: each
    /// starts a block, and its own paragraph's later lines are indented.
    /// </summary>
    private readonly record struct Shape(int Depth, int Indent, bool Opener, bool Heading);

    private static Shape ShapeOf(string text)
    {
        int at = 0;
        int depth = 0;

        while (true)
        {
            int next = at;

            while (next < text.Length && next - at < 3 && text[next] == ' ')
            {
                next++;
            }

            if (next < text.Length && text[next] == '>')
            {
                depth++;
                at = next + 1;

                if (at < text.Length && text[at] is ' ' or '\t')
                {
                    at++;
                }

                continue;
            }

            break;
        }

        int indent = 0;

        while (at + indent < text.Length && text[at + indent] is ' ' or '\t')
        {
            indent++;
        }

        string rest = text[(at + indent)..];
        bool heading = indent <= 3 && AtxHeading().IsMatch(rest);
        bool opener = BlockOpener().IsMatch(rest);

        return new Shape(depth, indent, opener, heading);
    }

    [GeneratedRegex(@"^#{1,6}(?:[ \t]|$)")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^(?:(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$)|\[\^[^\]]+\]:|:[ \t])")]
    private static partial Regex BlockOpener();
}
