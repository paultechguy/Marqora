// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// The format painter's two halves (docs/TextColor-Plan.md, section 8): reading the colors at
/// the cursor, and painting a pair of them on. The painting is the color command with both
/// kinds set at once; the reading uses the same lines, spans and group rule the command does,
/// so what is copied from a phrase is what a recolor of that phrase would have changed.
/// </summary>
internal static partial class ColorSpan
{
    public const string NoColorsToCopy = "There are no colors here to copy.";

    /// <summary>
    /// Paints exactly these colors, replacing both kinds (P2). Plain colors, or a name the
    /// palette does not have, change nothing: a copy never holds either.
    /// </summary>
    public static EditResult Paint(EditContext context, DocumentColors colors)
    {
        bool known = (colors.Text is null || Names(ColorKind.Text).Contains(colors.Text, StringComparer.Ordinal))
            && (colors.Fill is null || Names(ColorKind.Fill).Contains(colors.Fill, StringComparer.Ordinal));

        if (colors.IsEmpty || !known)
        {
            return EditResult.None;
        }

        return Run(context, Recoloring.Both(new PaletteClasses(colors.Text, colors.Fill)));
    }

    /// <summary>
    /// The colors to copy (P3): the caret's colored phrase, or the first character of text in
    /// the selection. Only palette colors count. Where there are none, the reason comes back
    /// instead, and a code, front matter, math or HTML block is refused as the color command
    /// refuses it, because a span written there is literal text rather than a color.
    /// </summary>
    public static ColorReading Read(EditContext context)
    {
        var page = new Page(context);
        TextRange selection = Selections.Normalize(context);

        return selection.IsEmpty
            ? ReadAtCaret(page, selection.Start)
            : ReadSelection(page, selection);
    }

    /// <summary>
    /// The phrase the caret is in, found by the same group rule a recolor uses: edges and tags
    /// count, the left phrase wins where two touch. Its words wear its own colors and those of
    /// any span around it, the innermost of each kind, so that is what is read.
    /// </summary>
    private static ColorReading ReadAtCaret(Page page, TextPosition caret)
    {
        int line = caret.Line;

        if (page.Text(line) is not { } text)
        {
            return ColorReading.Refused(NoColorsToCopy);
        }

        if (page.IsProtected(line))
        {
            return ColorReading.Refused(InProtectedBlock);
        }

        Passage passage = page.PassageAt(line)!;
        LineReading reading = passage.Reading;
        int column = passage.ToColumn(new TextPosition(line, Math.Clamp(caret.Column, 0, text.Length)));

        if (GroupSpan(reading.Palette, column) is not { } group)
        {
            return ColorReading.Refused(NoColorsToCopy);
        }

        // The palette is sorted by where each span opens, so this is outermost first.
        return Found(Effective(reading.Palette.Where(p => p.OpenStart <= group.OpenStart && group.CloseEnd <= p.CloseEnd)));
    }

    /// <summary>
    /// The first character of text the selection holds. A prefix, a table row's pipes and a
    /// line with nothing to color are passed over, as a recolor passes over them, and so are
    /// palette tags: the character read is the first one a reader would see.
    /// </summary>
    private static ColorReading ReadSelection(Page page, TextRange selection)
    {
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
                    return ColorReading.Refused(InProtectedBlock);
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
            LineReading reading = passage.Reading;

            foreach (Stretch part in passage.Parts)
            {
                int stop = Math.Min(to, part.End);
                int at = PastPaletteTags(reading.Palette, Math.Max(from, part.Start), stop);

                if (at < stop)
                {
                    return Found(Effective(reading.Palette.Where(p => p.OpenEnd <= at && at < p.CloseStart)));
                }
            }
        }

        return ColorReading.Refused(NoColorsToCopy);
    }

    /// <summary>Steps over any palette tags that start at <paramref name="at"/>, so the column lands on a word.</summary>
    private static int PastPaletteTags(IReadOnlyList<PaletteSpan> palette, int at, int stop)
    {
        while (at < stop)
        {
            if (palette.FirstOrDefault(p => p.OpenStart == at) is { OpenEnd: > 0 } opening)
            {
                at = opening.OpenEnd;
            }
            else if (palette.FirstOrDefault(p => p.CloseStart == at) is { CloseEnd: > 0 } closing)
            {
                at = closing.CloseEnd;
            }
            else
            {
                break;
            }
        }

        return at;
    }

    private static ColorReading Found(PaletteClasses colors) =>
        colors.IsEmpty
            ? ColorReading.Refused(NoColorsToCopy)
            : ColorReading.Of(new DocumentColors(colors.Text, colors.Fill));
}
