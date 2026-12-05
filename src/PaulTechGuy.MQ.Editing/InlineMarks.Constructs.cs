// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Editing;

/// <summary>What a construct on a line is, for saying why a color cannot go there.</summary>
internal enum ConstructKind
{
    Emphasis,
    Code,
    Math,
    Link,
    Image,
    Autolink,
    Tag,
    Element,
    Emoji,
    Attribute,
    FootnoteReference,
    Escape,

    /// <summary>
    /// An emphasis marker with no partner on its line. Its partner may be on the line above or
    /// below, so a span holding it could hold half of a bold phrase.
    /// </summary>
    Dangling,
}

/// <summary>
/// One inline construct on a line: where it starts and ends, and, for the ones that hold text a
/// span may sit inside, where that text is. Emphasis holds the text between its markers, a link
/// the text between its brackets, an HTML element the text between its tags. The rest - code,
/// math, an address, a tag, an emoji code - hold nothing a span can go into.
/// </summary>
internal readonly record struct InlineConstruct(ConstructKind Kind, int Start, int End, int InnerStart = -1, int InnerEnd = -1)
{
    public bool HasInner => InnerStart >= 0;
}

/// <summary>One inline HTML tag on a line, read far enough to pair it and to know its attributes.</summary>
internal readonly record struct InlineTag(int Start, int End, string Name, bool IsClosing, bool IsSelfClosing, string Attributes);

/// <summary>An opening tag and the closing tag it pairs with.</summary>
internal readonly record struct InlineElement(InlineTag Open, InlineTag Close);

/// <summary>Everything <see cref="InlineMarks.Read"/> found on a line.</summary>
/// <param name="Constructs">Every construct except HTML tags, which come apart as elements and loose tags.</param>
/// <param name="Elements">Tags that pair, in the order their closing tags were reached.</param>
/// <param name="LooseTags">Tags that pair with nothing: a void element, a self-closing tag, or a stray.</param>
internal sealed record InlineReading(
    IReadOnlyList<InlineConstruct> Constructs,
    IReadOnlyList<InlineElement> Elements,
    IReadOnlyList<InlineTag> LooseTags);

/// <summary>
/// The rest of a line's inline constructs, for the color command (docs/TextColor-Plan.md, D6).
///
/// A colored span may not open inside one construct and close outside it: the browser repairs
/// <c>**b&lt;span&gt;old** x&lt;/span&gt;</c> in ways nobody predicts. So the command needs to know
/// every construct a selection could cut through, not only the emphasis pairs the toggles ask
/// about. Like the rest of this class it is not a markdown parser. It follows CommonMark as far
/// as telling where a construct starts and ends, and where it is unsure it reports more rather
/// than less: a refused color costs a status message, a broken one costs the document.
/// </summary>
internal static partial class InlineMarks
{
    /// <summary>Every construct on a line, with what a span may and may not cut through.</summary>
    public static InlineReading Read(string text)
    {
        bool[] escaped = Escapes(text, out List<InlineConstruct> constructs);
        bool[] masked = new bool[text.Length];
        List<InlineTag> tags = [];

        ReadCode(text, escaped, masked, constructs);
        ReadAngles(text, escaped, masked, constructs, tags);
        ReadMath(text, escaped, masked, constructs);
        ReadPattern(text, masked, EmojiPattern(), ConstructKind.Emoji, constructs);
        ReadPattern(text, masked, AttributePattern(), ConstructKind.Attribute, constructs);
        ReadLinks(text, escaped, masked, constructs);
        ReadEmphasis(text, escaped, masked, constructs);

        (List<InlineElement> elements, List<InlineTag> loose) = Pair(tags);

        return new InlineReading(constructs, elements, loose);
    }

    /// <summary>
    /// Which characters a backslash makes literal. Each escape is a construct too: a tag written
    /// between the backslash and its character would be escaped in its place.
    /// </summary>
    private static bool[] Escapes(string text, out List<InlineConstruct> constructs)
    {
        bool[] escaped = new bool[text.Length];
        constructs = [];

        for (int i = 0; i + 1 < text.Length; i++)
        {
            if (text[i] == '\\' && char.IsAscii(text[i + 1]) && (char.IsPunctuation(text[i + 1]) || char.IsSymbol(text[i + 1])))
            {
                escaped[i + 1] = true;
                constructs.Add(new InlineConstruct(ConstructKind.Escape, i, i + 2));
                i++;
            }
        }

        return escaped;
    }

    private static void ReadCode(string text, bool[] escaped, bool[] masked, List<InlineConstruct> constructs)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '`' || escaped[i])
            {
                continue;
            }

            int run = RunLength(text, i, '`');
            int close = FindBacktickRun(text, i + run, run);

            if (close < 0)
            {
                i += run - 1;

                continue;
            }

            constructs.Add(new InlineConstruct(ConstructKind.Code, i, close + run));
            Mask(masked, i, close + run);
            i = close + run - 1;
        }
    }

    /// <summary>Comments, autolinks and tags: everything that starts with an angle bracket.</summary>
    private static void ReadAngles(string text, bool[] escaped, bool[] masked, List<InlineConstruct> constructs, List<InlineTag> tags)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '<' || escaped[i] || masked[i])
            {
                continue;
            }

            int end = -1;

            if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                int close = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                end = close < 0 ? -1 : close + 3;

                if (end > 0)
                {
                    constructs.Add(new InlineConstruct(ConstructKind.Tag, i, end));
                }
            }
            else if (AutolinkPattern().Match(text, i) is { Success: true } autolink)
            {
                end = i + autolink.Length;
                constructs.Add(new InlineConstruct(ConstructKind.Autolink, i, end));
            }
            else if (OpenTagPattern().Match(text, i) is { Success: true } open)
            {
                end = i + open.Length;
                tags.Add(new InlineTag(i, end, open.Groups["name"].Value, false, open.Groups["self"].Length > 0, open.Groups["attrs"].Value));
            }
            else if (CloseTagPattern().Match(text, i) is { Success: true } close)
            {
                end = i + close.Length;
                tags.Add(new InlineTag(i, end, close.Groups["name"].Value, true, false, string.Empty));
            }

            if (end > 0)
            {
                Mask(masked, i, end);
                i = end - 1;
            }
        }
    }

    /// <summary>
    /// <c>$x$</c> and <c>$$x$$</c>, read as the math extension reads them: no space just inside
    /// either dollar, and no digit just after the closing one, so "$5 and $10" is money.
    /// </summary>
    private static void ReadMath(string text, bool[] escaped, bool[] masked, List<InlineConstruct> constructs)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$' || escaped[i] || masked[i])
            {
                continue;
            }

            int run = RunLength(text, i, '$');

            if (run > 2 || i + run >= text.Length || char.IsWhiteSpace(text[i + run]))
            {
                i += run - 1;

                continue;
            }

            for (int j = i + run; j < text.Length; j++)
            {
                if (text[j] != '$' || escaped[j] || masked[j])
                {
                    continue;
                }

                int closing = RunLength(text, j, '$');

                if (closing == run
                    && !char.IsWhiteSpace(text[j - 1])
                    && (j + run >= text.Length || !char.IsAsciiDigit(text[j + run])))
                {
                    constructs.Add(new InlineConstruct(ConstructKind.Math, i, j + run));
                    Mask(masked, i, j + run);
                    i = j + run - 1;

                    break;
                }

                j += closing - 1;
            }
        }
    }

    private static void ReadPattern(string text, bool[] masked, Regex pattern, ConstructKind kind, List<InlineConstruct> constructs)
    {
        foreach (Match match in pattern.Matches(text))
        {
            int end = match.Index + match.Length;

            if (Array.IndexOf(masked, true, match.Index, match.Length) >= 0)
            {
                continue;
            }

            constructs.Add(new InlineConstruct(kind, match.Index, end));
            Mask(masked, match.Index, end);
        }
    }

    /// <summary>
    /// Links, images and footnote references. A link's text may hold a span; its address may
    /// not, and is masked so nothing inside it is read as emphasis. An image is whole: its alt
    /// text is not shown as text, so a color inside it would color nothing.
    /// </summary>
    private static void ReadLinks(string text, bool[] escaped, bool[] masked, List<InlineConstruct> constructs)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '[' || escaped[i] || masked[i])
            {
                continue;
            }

            int close = MatchBracket(text, escaped, masked, i, '[', ']');

            if (close < 0)
            {
                continue;
            }

            bool image = i > 0 && text[i - 1] == '!' && !escaped[i - 1] && !masked[i - 1];
            int start = image ? i - 1 : i;

            if (!image && i + 1 < close && text[i + 1] == '^')
            {
                constructs.Add(new InlineConstruct(ConstructKind.FootnoteReference, i, close + 1));
                Mask(masked, i, close + 1);
                i = close;

                continue;
            }

            int end = close + 1;

            if (close + 1 < text.Length && text[close + 1] is '(' or '[')
            {
                char opener = text[close + 1];
                int destination = MatchBracket(text, escaped, masked, close + 1, opener, opener == '(' ? ')' : ']');
                end = destination < 0 ? end : destination + 1;
            }

            if (image)
            {
                constructs.Add(new InlineConstruct(ConstructKind.Image, start, end));
                Mask(masked, start, end);
                i = end - 1;

                continue;
            }

            if (end == close + 1)
            {
                // Bare brackets: a shortcut reference at most, whose text a span can sit in.
                continue;
            }

            constructs.Add(new InlineConstruct(ConstructKind.Link, start, end, i + 1, close));
            Mask(masked, close, end);
        }
    }

    private static int MatchBracket(string text, bool[] escaped, bool[] masked, int open, char opener, char closer)
    {
        int depth = 0;

        for (int i = open; i < text.Length; i++)
        {
            if (escaped[i] || (masked[i] && i != open))
            {
                continue;
            }

            if (text[i] == opener)
            {
                depth++;
            }
            else if (text[i] == closer && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Emphasis pairs, read over the line with everything already found blanked out, so an
    /// asterisk in a code span or an address is not a marker. Asterisks and tildes pair as
    /// <see cref="On"/> pairs them for the toggles; underscores and the <c>==</c> highlight pair
    /// here. Whatever marker is left without a partner is reported as dangling.
    /// </summary>
    private static void ReadEmphasis(string text, bool[] escaped, bool[] masked, List<InlineConstruct> constructs)
    {
        char[] blanked = text.ToCharArray();

        for (int i = 0; i < blanked.Length; i++)
        {
            if (masked[i] || escaped[i])
            {
                blanked[i] = 'x';
            }
        }

        string clean = new(blanked);
        bool[] covered = new bool[clean.Length];

        foreach (InlineMark mark in On(clean))
        {
            if (mark.Marker[0] is '*' or '~')
            {
                Emphasis(constructs, covered, mark.OpenStart, mark.CloseStart, mark.Marker.Length);
            }
        }

        PairRuns(clean, '_', constructs, covered);
        PairRuns(clean, '=', constructs, covered);

        for (int i = 0; i < clean.Length; i++)
        {
            if (clean[i] is not ('*' or '_' or '~' or '='))
            {
                continue;
            }

            int run = RunLength(clean, i, clean[i]);

            if (IsMarkerRun(clean, i, run) && Array.IndexOf(covered, false, i, run) >= 0)
            {
                (bool canOpen, bool canClose) = Flanking(clean, i, run);

                if (canOpen || canClose)
                {
                    constructs.Add(new InlineConstruct(ConstructKind.Dangling, i, i + run));
                }
            }

            i += run - 1;
        }
    }

    /// <summary>A run that can be emphasis at all: one tilde or equals sign is just a character.</summary>
    private static bool IsMarkerRun(string text, int start, int run) => text[start] switch
    {
        '~' => run >= 2,
        '=' => run == 2,
        _ => true,
    };

    /// <summary>
    /// Pairs runs of one marker last-opened-first. An underscore inside a word is a character,
    /// not a marker, so <c>snake_case</c> stays one word.
    /// </summary>
    private static void PairRuns(string text, char marker, List<InlineConstruct> constructs, bool[] covered)
    {
        List<(int Start, int Length)> open = [];

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != marker)
            {
                continue;
            }

            int run = RunLength(text, i, marker);

            if (!IsMarkerRun(text, i, run) || run > 2)
            {
                i += run - 1;

                continue;
            }

            (bool canOpen, bool canClose) = Flanking(text, i, run);

            if (canClose && open.Count > 0 && open[^1].Length == run)
            {
                Emphasis(constructs, covered, open[^1].Start, i, run);
                open.RemoveAt(open.Count - 1);
            }
            else if (canOpen)
            {
                open.Add((i, run));
            }

            i += run - 1;
        }
    }

    private static (bool CanOpen, bool CanClose) Flanking(string text, int start, int run)
    {
        char before = start > 0 ? text[start - 1] : ' ';
        char after = start + run < text.Length ? text[start + run] : ' ';
        bool intraword = text[start] == '_';

        bool canOpen = !char.IsWhiteSpace(after) && !(intraword && char.IsLetterOrDigit(before));
        bool canClose = !char.IsWhiteSpace(before) && !(intraword && char.IsLetterOrDigit(after));

        return (canOpen, canClose);
    }

    private static void Emphasis(List<InlineConstruct> constructs, bool[] covered, int openStart, int closeStart, int length)
    {
        constructs.Add(new InlineConstruct(ConstructKind.Emphasis, openStart, closeStart + length, openStart + length, closeStart));
        Array.Fill(covered, true, openStart, length);
        Array.Fill(covered, true, closeStart, length);
    }

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>
    /// Pairs opening and closing tags by name. A closing tag pairs with the nearest open tag of
    /// its name, and anything opened after that one is left loose, as a browser would close it.
    /// </summary>
    private static (List<InlineElement> Elements, List<InlineTag> Loose) Pair(List<InlineTag> tags)
    {
        List<InlineElement> elements = [];
        List<InlineTag> loose = [];
        List<InlineTag> open = [];

        foreach (InlineTag tag in tags)
        {
            if (!tag.IsClosing)
            {
                if (tag.IsSelfClosing || VoidElements.Contains(tag.Name))
                {
                    loose.Add(tag);
                }
                else
                {
                    open.Add(tag);
                }

                continue;
            }

            int match = open.FindLastIndex(o => string.Equals(o.Name, tag.Name, StringComparison.OrdinalIgnoreCase));

            if (match < 0)
            {
                loose.Add(tag);

                continue;
            }

            loose.AddRange(open.GetRange(match + 1, open.Count - match - 1));
            elements.Add(new InlineElement(open[match], tag));
            open.RemoveRange(match, open.Count - match);
        }

        loose.AddRange(open);

        return (elements, loose);
    }

    private static void Mask(bool[] masked, int start, int end) => Array.Fill(masked, true, start, end - start);

    [GeneratedRegex(@"\G<(?:[A-Za-z][A-Za-z0-9+.\-]{1,31}:[^\s<>]*|[A-Za-z0-9.!#$%&'*+/=?^_`{|}~\-]+@[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*)>")]
    private static partial Regex AutolinkPattern();

    [GeneratedRegex(@"\G<(?<name>[A-Za-z][A-Za-z0-9\-]*)(?<attrs>(?:\s+[A-Za-z_:][A-Za-z0-9_.:\-]*(?:\s*=\s*(?:[^\s""'=<>`]+|'[^']*'|""[^""]*""))?)*)\s*(?<self>/?)>")]
    private static partial Regex OpenTagPattern();

    [GeneratedRegex(@"\G</(?<name>[A-Za-z][A-Za-z0-9\-]*)\s*>")]
    private static partial Regex CloseTagPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9]):[a-z0-9_+\-]*[a-z][a-z0-9_+\-]*:")]
    private static partial Regex EmojiPattern();

    [GeneratedRegex(@"\{[#.][^{}]*\}")]
    private static partial Regex AttributePattern();
}
