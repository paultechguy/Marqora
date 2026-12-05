// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Markdown;

/// <summary>
/// Marks the lines a text rule must keep out of: the inside of fenced code blocks, their fence
/// lines, YAML front matter, and — on request — four-space indented code blocks.
///
/// Two callers, and they want different answers. The style checks in Analysis have always
/// ignored indented blocks, because that is what the formatter protects and the two must agree.
/// Spell checking cannot afford to: an indented code sample would be underlined end to end. So
/// indented blocks are opt-in rather than a change of behavior for the existing caller.
///
/// The formatter carries the same knowledge in its own line classifier, but that one is
/// internal to its assembly and welded to a mutable line type it needs for rewriting. This is a
/// second, read-only implementation rather than a refactoring of that one, because reshaping the
/// formatter's internals without a test suite behind it would put its promise — that formatting
/// never changes what a document renders to — at risk for no gain here. The two should be folded
/// together once the formatter has tests of its own, and this project is where that should land.
/// </summary>
public static class MarkdownRegionScanner
{
    /// <summary>
    /// One flag per line: true where a rule should keep out. Links are not filtered here
    /// because a link inside a fence never becomes a link in the first place — the parser does
    /// not look inside one.
    /// </summary>
    /// <param name="includeIndentedCode">
    /// Also protect four-space indented code blocks. Off by default, which is what the style
    /// checks have always seen.
    ///
    /// The rule is deliberately conservative: a block starts only where an indented line follows
    /// a blank one, which is what stops a lazy list continuation being read as code. The cost is
    /// the reverse case — a list item's second paragraph, indented and blank-line separated, is
    /// read as code and goes unchecked. That errs towards silence, which is the right direction
    /// for a spell checker: a missed squiggle is cheaper than a false one.
    /// </param>
    /// <param name="includeMathAndHtml">
    /// Also protect <c>$$</c> math blocks and raw HTML blocks. Off by default, which is what every
    /// caller saw before the color command needed it: markup written into either would show as
    /// text, or break the block, rather than color anything.
    /// </param>
    public static bool[] FindProtectedLines(
        IReadOnlyList<string> lines,
        bool includeIndentedCode = false,
        bool includeMathAndHtml = false)
    {
        ArgumentNullException.ThrowIfNull(lines);

        bool[] result = new bool[lines.Count];
        string? fence = null;
        bool inFrontMatter = false;
        bool inIndentedCode = false;
        bool inMath = false;

        // What ends the HTML block the scan is in: null for none, empty for a blank line, or
        // the text whose line closes it.
        string? htmlEnd = null;

        // True at the top of the file, so a document opening with an indented line reads as a
        // code block, exactly as it renders.
        bool previousWasBlank = true;

        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].TrimStart();

            // Front matter only counts as front matter at the very top of the file.
            if (i == 0 && trimmed == "---")
            {
                inFrontMatter = true;
                result[i] = true;
                previousWasBlank = false;

                continue;
            }

            if (inFrontMatter)
            {
                result[i] = true;
                inFrontMatter = trimmed is not ("---" or "...");
                previousWasBlank = false;

                continue;
            }

            if (fence is null && includeMathAndHtml && ScanMathAndHtml(lines[i], trimmed, previousWasBlank, ref inMath, ref htmlEnd))
            {
                result[i] = true;
                inIndentedCode = false;
                previousWasBlank = trimmed.Length == 0;

                continue;
            }

            if (fence is null)
            {
                if (TryReadFence(trimmed, out string? opened))
                {
                    fence = opened;
                    result[i] = true;
                    inIndentedCode = false;
                    previousWasBlank = false;

                    continue;
                }

                if (includeIndentedCode)
                {
                    ScanIndentedCode(lines[i], trimmed, result, i, ref inIndentedCode, ref previousWasBlank);
                }
                else
                {
                    // Read only by the HTML-block rule here; the indented-code scan keeps its own.
                    previousWasBlank = trimmed.Length == 0;
                }

                continue;
            }

            result[i] = true;

            // A closing fence has to be the same character, at least as long, and carry no
            // info string of its own.
            if (TryReadFence(trimmed, out string? closer)
                && closer![0] == fence[0]
                && closer.Length >= fence.Length
                && trimmed.TrimEnd().Length == closer.Length)
            {
                fence = null;
            }

            previousWasBlank = false;
        }

        return result;
    }

    /// <summary>
    /// Carries the math-block and HTML-block state across one line, and says whether the line
    /// belongs to either.
    ///
    /// A math block runs from a line starting <c>$$</c> to the next line holding <c>$$</c>, and a
    /// line that opens and closes it is a block of its own. An HTML block is read as CommonMark
    /// reads one: <c>script</c>, <c>pre</c>, <c>style</c> and <c>textarea</c> run to their closing
    /// tag, a comment to <c>--&gt;</c>, a block-level tag such as <c>div</c> or <c>table</c> to the
    /// next blank line, and any other tag alone on its line, after a blank line, to the next
    /// blank line too. Indentation of four or more is code, not HTML, so it is not read here.
    /// </summary>
    private static bool ScanMathAndHtml(string line, string trimmed, bool previousWasBlank, ref bool inMath, ref string? htmlEnd)
    {
        if (inMath)
        {
            inMath = !trimmed.Contains("$$", StringComparison.Ordinal);

            return true;
        }

        if (htmlEnd is not null)
        {
            bool ends = htmlEnd.Length == 0
                ? trimmed.Length == 0
                : line.Contains(htmlEnd, StringComparison.OrdinalIgnoreCase);

            if (ends)
            {
                // A blank line is not part of the block it ends.
                bool blankEnd = htmlEnd.Length == 0;
                htmlEnd = null;

                return !blankEnd;
            }

            return true;
        }

        if (trimmed.Length > 0 && IsIndented(line))
        {
            return false;
        }

        if (trimmed.StartsWith("$$", StringComparison.Ordinal))
        {
            inMath = !(trimmed.Length >= 4 && trimmed[2..].Contains("$$", StringComparison.Ordinal));

            return true;
        }

        if (HtmlBlockEnd(trimmed, previousWasBlank) is not { } end)
        {
            return false;
        }

        // A block whose end is on its own first line is that line alone.
        bool closedHere = end.Length > 0 && trimmed.IndexOf(end, 1, StringComparison.OrdinalIgnoreCase) > 0;
        htmlEnd = closedHere ? null : end;

        return true;
    }

    private static readonly string[] RawTextTags = ["script", "pre", "style", "textarea"];

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "base", "basefont", "blockquote", "body", "caption", "center",
        "col", "colgroup", "dd", "details", "dialog", "dir", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "frame", "frameset", "h1", "h2", "h3", "h4", "h5",
        "h6", "head", "header", "hr", "html", "iframe", "legend", "li", "link", "main", "menu",
        "menuitem", "nav", "noframes", "ol", "optgroup", "option", "p", "param", "search", "section",
        "summary", "table", "tbody", "td", "tfoot", "th", "thead", "title", "tr", "track", "ul",
    };

    /// <summary>What closes the HTML block a line opens - empty for a blank line - or null when it opens none.</summary>
    private static string? HtmlBlockEnd(string trimmed, bool previousWasBlank)
    {
        if (trimmed.Length < 2 || trimmed[0] != '<')
        {
            return null;
        }

        if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
        {
            return "-->";
        }

        if (trimmed.StartsWith("<?", StringComparison.Ordinal))
        {
            return "?>";
        }

        if (trimmed.StartsWith("<![CDATA[", StringComparison.Ordinal))
        {
            return "]]>";
        }

        if (trimmed.Length > 2 && trimmed[1] == '!' && char.IsAsciiLetter(trimmed[2]))
        {
            return ">";
        }

        bool closing = trimmed[1] == '/';
        int nameStart = closing ? 2 : 1;
        int nameEnd = nameStart;

        while (nameEnd < trimmed.Length && (char.IsAsciiLetterOrDigit(trimmed[nameEnd]) || trimmed[nameEnd] == '-'))
        {
            nameEnd++;
        }

        if (nameEnd == nameStart || !char.IsAsciiLetter(trimmed[nameStart]))
        {
            return null;
        }

        string name = trimmed[nameStart..nameEnd];
        char after = nameEnd < trimmed.Length ? trimmed[nameEnd] : ' ';

        if (!closing && RawTextTags.Contains(name, StringComparer.OrdinalIgnoreCase) && (after is ' ' or '\t' or '>'))
        {
            return $"</{name}>";
        }

        if (BlockTags.Contains(name)
            && (after is ' ' or '\t' or '>' || trimmed.AsSpan(nameEnd).StartsWith("/>")))
        {
            return string.Empty;
        }

        // Any other tag starts a block only when it is the whole line, and it cannot interrupt
        // a paragraph - so a line of prose that happens to open with <span> stays prose.
        return previousWasBlank && IsWholeTag(trimmed, nameEnd, closing) ? string.Empty : null;
    }

    /// <summary>Whether the rest of a line, from the end of a tag's name, is that tag and nothing more.</summary>
    private static bool IsWholeTag(string trimmed, int nameEnd, bool closing)
    {
        int close = trimmed.IndexOf('>', nameEnd);

        if (close < 0 || trimmed[(close + 1)..].Trim().Length > 0)
        {
            return false;
        }

        string inside = trimmed[nameEnd..close];

        return closing ? inside.Trim().Length == 0 : inside.Length == 0 || char.IsWhiteSpace(inside[0]) || inside == "/";
    }

    /// <summary>
    /// Carries the indented-block state across one line. A blank line does not end a block —
    /// only the next line that carries content at less than four columns does — so a code sample
    /// with a gap in it stays one block rather than two.
    /// </summary>
    private static void ScanIndentedCode(
        string line,
        string trimmed,
        bool[] result,
        int index,
        ref bool inIndentedCode,
        ref bool previousWasBlank)
    {
        bool blank = trimmed.Length == 0;
        bool indented = IsIndented(line);

        if (inIndentedCode)
        {
            if (blank || indented)
            {
                result[index] = true;
            }
            else
            {
                inIndentedCode = false;
            }
        }
        else if (indented && previousWasBlank)
        {
            inIndentedCode = true;
            result[index] = true;
        }

        previousWasBlank = blank;
    }

    /// <summary>
    /// Whether a line carries content starting at the fourth column or later. A tab counts as
    /// four, which is what CommonMark does. A line of nothing but whitespace is not indented
    /// code; it is blank.
    /// </summary>
    private static bool IsIndented(string line)
    {
        int width = 0;

        foreach (char c in line)
        {
            if (c == ' ')
            {
                width++;
            }
            else if (c == '\t')
            {
                width += 4;
            }
            else
            {
                return width >= 4;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads a run of at least three backticks or tildes from the start of a line. Backtick
    /// fences may not carry a backtick in their info string, which is what stops an inline
    /// code span being mistaken for one.
    /// </summary>
    private static bool TryReadFence(string trimmed, out string? fence)
    {
        fence = null;

        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
        {
            return false;
        }

        char marker = trimmed[0];
        int length = 0;

        while (length < trimmed.Length && trimmed[length] == marker)
        {
            length++;
        }

        if (length < 3)
        {
            return false;
        }

        if (marker == '`' && trimmed[length..].Contains('`', StringComparison.Ordinal))
        {
            return false;
        }

        fence = trimmed[..length];

        return true;
    }
}
