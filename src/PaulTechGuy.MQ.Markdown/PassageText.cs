// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Markdown;

/// <summary>
/// What finding preview text in its markdown takes, whoever is looking: a block's lines, and its
/// text with the markup dropped. Shared by <see cref="CriticMarkupWriter"/>, which wraps what it
/// finds, and <see cref="PassageLocator"/>, which only selects it.
/// </summary>
internal static partial class PassageText
{
    /// <summary>How far past its first line a block is searched before giving up on it.</summary>
    private const int MaxBlockLines = 200;

    /// <summary>
    /// Characters that mark text up rather than being part of it: emphasis, strikethrough and
    /// code, and the <c>^sup^</c>, <c>++inserted++</c> and <c>==marked==</c> the pipeline's
    /// advanced extensions add.
    /// </summary>
    public static bool IsInlineMarkup(char c) => c is '*' or '_' or '~' or '`' or '^' or '+' or '=';

    /// <summary>
    /// The passage's text reduced to what the preview would have shown, with a map from each
    /// kept character back to where it came from.
    /// </summary>
    /// <param name="text">The passage, from either side.</param>
    /// <param name="side">
    /// Which side the text is from, for a caller that wants tags and pictures dropped as well.
    /// The CriticMarkup writer does not: its wrap must not start inside a span and end outside it.
    /// </param>
    public static (string Text, int[] Map) Normalize(string text, PassageSide side = PassageSide.Either)
    {
        var kept = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        bool atLineStart = true;
        int codeEnd = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c is '\r' or '\n' || char.IsWhiteSpace(c))
            {
                if (c == '\n')
                {
                    atLineStart = true;
                }

                if (kept.Length > 0 && kept[^1] != ' ')
                {
                    kept.Append(' ');
                    map.Add(i);
                }

                continue;
            }

            // A blockquote's marker on a continuation line is not part of the paragraph.
            if (atLineStart && c == '>')
            {
                continue;
            }

            atLineStart = false;

            if (side != PassageSide.Either)
            {
                if (side == PassageSide.Source && c == '`' && i >= codeEnd)
                {
                    codeEnd = CodeSpanEnd(text, i);
                }

                // Only the source has tags. One the preview shows was in code, or escaped, and
                // there it is text on both sides: the brackets go and the words stay.
                if (side == PassageSide.Source && i >= codeEnd && HtmlOrPictureEnd(text, i) is { } past)
                {
                    i = past - 1;
                    continue;
                }

                if (c is '<' or '>')
                {
                    continue;
                }
            }

            if (IsInlineMarkup(c) || c == '[' || (c == '!' && i + 1 < text.Length && text[i + 1] == '['))
            {
                continue;
            }

            if (c == ']')
            {
                i = SkipLinkTail(text, i) - 1;
                continue;
            }

            if (c == '\\' && i + 1 < text.Length && (char.IsPunctuation(text[i + 1]) || char.IsSymbol(text[i + 1])))
            {
                i++;
                c = text[i];
            }

            kept.Append(c);
            map.Add(i);
        }

        return (kept.ToString(), [.. map]);
    }

    /// <summary>
    /// Past the code span whose backticks open at <paramref name="i"/>, or past those backticks
    /// when nothing closes them.
    /// </summary>
    private static int CodeSpanEnd(string text, int i)
    {
        int ticks = i;

        while (ticks < text.Length && text[ticks] == '`')
        {
            ticks++;
        }

        for (int at = ticks; at < text.Length; at++)
        {
            int run = at;

            while (run < text.Length && text[run] == '`')
            {
                run++;
            }

            if (run - at == ticks - i)
            {
                return run;
            }

            at = Math.Max(at, run - 1);
        }

        return ticks;
    }

    /// <summary>
    /// Where the tag, comment, picture or lone markup character at <paramref name="i"/> ends, or
    /// null when what is there is text. A bracket that opens no tag is dropped by itself, so an
    /// address written as <c>&lt;https://example.com&gt;</c> reads as the preview shows it.
    /// </summary>
    private static int? HtmlOrPictureEnd(string text, int i)
    {
        char c = text[i];

        if (c == '<')
        {
            Match tag = HtmlTag().Match(text, i);

            return tag.Success ? i + tag.Length : i + 1;
        }

        if (c == '>' || (c == '\\' && i + 1 < text.Length && text[i + 1] is '\r' or '\n'))
        {
            return i + 1;
        }

        if (c != '!' || i + 1 >= text.Length || text[i + 1] != '[')
        {
            return null;
        }

        int depth = 0;

        for (int at = i + 1; at < text.Length; at++)
        {
            if (text[at] == '\\')
            {
                at++;
            }
            else if (text[at] == '[')
            {
                depth++;
            }
            else if (text[at] == ']' && --depth == 0)
            {
                return SkipLinkTail(text, at);
            }
        }

        return null;
    }

    [GeneratedRegex(@"\G(?:<!--.*?-->|</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>)", RegexOptions.Singleline)]
    private static partial Regex HtmlTag();

    /// <summary>
    /// Past a link's closing bracket and whatever target follows it: <c>](url)</c>,
    /// <c>][ref]</c>, or just the bracket.
    /// </summary>
    public static int SkipLinkTail(string text, int bracket)
    {
        int i = bracket + 1;

        if (i < text.Length && text[i] is '(' or '[')
        {
            char open = text[i];
            char close = open == '(' ? ')' : ']';
            int depth = 0;

            for (; i < text.Length; i++)
            {
                if (text[i] == open)
                {
                    depth++;
                }
                else if (text[i] == close && --depth == 0)
                {
                    return i + 1;
                }
                else if (text[i] == '\n')
                {
                    break;
                }
            }

            return bracket + 1;
        }

        return i;
    }

    public static List<int> AllIndexes(string text, string value)
    {
        var found = new List<int>();

        for (int i = text.IndexOf(value, StringComparison.Ordinal);
            i >= 0;
            i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            found.Add(i);
        }

        return found;
    }

    /// <summary>
    /// The last line of the block starting at <paramref name="line"/>: through a whole code
    /// block or front matter if it starts in one, otherwise up to the next blank line.
    /// </summary>
    public static int BlockEnd(string[] lines, bool[] protectedLines, int line)
    {
        int last = line;
        bool inProtected = protectedLines[line];
        int cap = Math.Min(lines.Length - 1, line + MaxBlockLines);

        while (last < cap)
        {
            int next = last + 1;

            if (inProtected ? !protectedLines[next] : lines[next].Trim().Length == 0 || protectedLines[next])
            {
                break;
            }

            last = next;
        }

        return last;
    }

    public static List<int> LineStarts(string source)
    {
        var starts = new List<int> { 0 };

        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    /// <summary>A line's text without its terminator.</summary>
    public static string LineText(string source, List<int> starts, int line)
    {
        int start = starts[line];
        int end = line + 1 < starts.Count ? starts[line + 1] - 1 : source.Length;

        if (end > start && source[end - 1] == '\r')
        {
            end--;
        }

        return source[start..Math.Max(start, end)];
    }
}

/// <summary>Which side of the search a text comes from.</summary>
internal enum PassageSide
{
    /// <summary>Both sides are reduced alike, and tags are left as text.</summary>
    Either,

    /// <summary>Markdown as written: tags and pictures are dropped, except inside a code span.</summary>
    Source,

    /// <summary>Text as shown, which never holds a tag, only text that looks like one.</summary>
    Preview,
}
