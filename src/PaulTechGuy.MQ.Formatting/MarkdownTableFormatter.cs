// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Markdown;
using static PaulTechGuy.MQ.Formatting.MarkdownFormatter;

namespace PaulTechGuy.MQ.Formatting;

/// <summary>
/// Pads table cells so the pipes line up.
///
/// The reading and the writing are <see cref="MarkdownTable"/>'s, which the editor's table
/// commands use too, so Format Document and the editor never disagree about what a table is.
/// Alignment colons in the divider row are preserved exactly: they are the only part of a table
/// that changes what it renders to, so they are read, kept, and written back rather than
/// regenerated from a guess.
///
/// A table that reaches outside a Format Selection range is left alone. Aligning the part inside
/// would leave its pipes out of line with the rows the range does not cover, and nothing outside
/// the range may change.
/// </summary>
internal static class MarkdownTableFormatter
{
    public static void Apply(List<Line> lines)
    {
        string[] texts = [.. lines.Select(l => l.Text)];

        // The formatter's own classification says what is code or front matter. Frozen is not
        // passed in: it marks a Format Selection range, not content, and a table must be read
        // whole before deciding whether the range covers it.
        bool[] keepOut = [.. lines.Select(l => l.Kind != LineKind.Text)];

        foreach (MarkdownTable table in MarkdownTable.FindAll(texts, keepOut))
        {
            if (lines.Skip(table.HeaderLine).Take(table.LastLine - table.HeaderLine + 1).Any(l => l.Frozen))
            {
                continue;
            }

            IReadOnlyList<string> aligned = table.Aligned();

            for (int r = 0; r < aligned.Count; r++)
            {
                lines[table.HeaderLine + r].Text = aligned[r];
            }
        }
    }
}
