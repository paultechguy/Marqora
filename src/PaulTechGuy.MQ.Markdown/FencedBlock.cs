// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Markdown;

/// <summary>
/// A fenced code block: where it opens and closes, what its info string says, and the quote
/// markers its lines carry.
/// </summary>
/// <param name="Open">The opening fence's line.</param>
/// <param name="Close">
/// The closing fence's line, or the last line of the block when nothing closes it: the end of the
/// document, or the end of the quote it is in.
/// </param>
/// <param name="Closed">Whether <see cref="Close"/> is a closing fence rather than the block's last line.</param>
/// <param name="Info">The info string after the opening fence, trimmed: <c>csv</c>, <c>python title="x"</c>.</param>
/// <param name="QuotePrefix">The quote markers on the opening line, as written.</param>
public sealed record FencedBlock(int Open, int Close, bool Closed, string Info, string QuotePrefix)
{
    /// <summary>The first word of the info string, lowercased: the language a fence is tagged with.</summary>
    public string Tag => Info.Split(' ', 2)[0].ToLowerInvariant();

    /// <summary>
    /// The fence holding <paramref name="line"/>, its fence lines included, or null when the line is
    /// in none. Backtick and tilde fences, inside quotes too; a fence opens with up to three
    /// spaces before it, as CommonMark has it.
    /// </summary>
    public static FencedBlock? At(IReadOnlyList<string> lines, int line)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (line < 0 || line >= lines.Count)
        {
            return null;
        }

        int i = 0;

        while (i < lines.Count && i <= line)
        {
            if (Opening(lines[i]) is not { } open)
            {
                i++;
                continue;
            }

            (int close, bool closed) = CloseOf(lines, i, open);

            if (line <= close)
            {
                return new FencedBlock(i, close, closed, open.Info, open.Quote);
            }

            i = close + 1;
        }

        return null;
    }

    private readonly record struct Fence(char Mark, int Length, string Info, string Quote);

    private static Fence? Opening(string text)
    {
        string quote = MarkdownTable.QuotePrefix(text);
        string rest = text[quote.Length..];
        int indent = 0;

        while (indent < rest.Length && rest[indent] == ' ')
        {
            indent++;
        }

        if (indent > 3 || indent >= rest.Length || rest[indent] is not ('`' or '~'))
        {
            return null;
        }

        char mark = rest[indent];
        int length = DelimitedText.RunOf(rest, indent, mark);

        if (length < 3)
        {
            return null;
        }

        string info = rest[(indent + length)..].Trim();

        // A backtick fence's info string may not hold a backtick: ``` a ` b ``` is a code span.
        if (mark == '`' && info.Contains('`', StringComparison.Ordinal))
        {
            return null;
        }

        return new Fence(mark, length, info, quote);
    }

    private static (int Close, bool Closed) CloseOf(IReadOnlyList<string> lines, int open, Fence fence)
    {
        int depth = Depth(fence.Quote);

        for (int i = open + 1; i < lines.Count; i++)
        {
            string quote = MarkdownTable.QuotePrefix(lines[i]);

            // A quoted fence ends with its quote.
            if (Depth(quote) < depth)
            {
                return (i - 1, false);
            }

            string rest = lines[i][quote.Length..];
            string trimmed = rest.TrimStart(' ');

            if (rest.Length - trimmed.Length <= 3
                && DelimitedText.RunOf(trimmed, 0, fence.Mark) is int run
                && run >= fence.Length
                && trimmed[run..].Trim().Length == 0)
            {
                return (i, true);
            }
        }

        return (lines.Count - 1, false);
    }

    private static int Depth(string quote) => quote.Count(c => c == '>');
}
