// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using PaulTechGuy.MQ.Editing;

namespace PaulTechGuy.MQ.Cli.Text;

/// <summary>
/// What --dry-run prints: a unified diff from a file's text to what a verb would make of it,
/// written so that git apply takes it (CLI-OUT-05).
///
/// Lines are compared with their endings, so a change that is only an ending shows, and each line
/// is printed with the ending it has: a CRLF file's diff carries CRLF, as git's own does. A last
/// line with no newline gets git's "\ No newline at end of file" marker.
///
/// The edit script is <see cref="LineDiff"/>, Myers' algorithm, shared with the bookmarks. A
/// difference too large to trace in reasonable memory is printed as one hunk replacing everything
/// between the common start and end, which is still a correct diff, only not the smallest.
/// </summary>
internal static class UnifiedDiff
{
    private const int Context = 3;

    /// <returns>The diff, or an empty string when the two are equal.</returns>
    public static string Create(string oldText, string newText, string path)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        ArgumentNullException.ThrowIfNull(path);

        if (oldText == newText)
        {
            return string.Empty;
        }

        string[] a = SplitKeepingEndings(oldText);
        string[] b = SplitKeepingEndings(newText);

        IReadOnlyList<LineEdit> edits = LineDiff.Of(a, b);
        var output = new StringBuilder();
        string name = path.Replace('\\', '/');

        output.Append("--- a/").Append(name).Append('\n');
        output.Append("+++ b/").Append(name).Append('\n');

        foreach ((int start, int end) in Hunks(edits))
        {
            WriteHunk(output, edits, start, end, a, b);
        }

        return output.ToString();
    }

    /// <summary>Lines with their own endings attached; the last has none when the text has no final newline.</summary>
    private static string[] SplitKeepingEndings(string text)
    {
        var lines = new List<string>();
        int start = 0;

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines.Add(text[start..(i + 1)]);
                start = i + 1;
            }
            else if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                lines.Add(text[start..(i + 1)]);
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return [.. lines];
    }

    /// <summary>Runs of edits that change something, each widened by the context around it and merged with any it then touches.</summary>
    private static IEnumerable<(int Start, int End)> Hunks(IReadOnlyList<LineEdit> edits)
    {
        int i = 0;

        while (i < edits.Count)
        {
            while (i < edits.Count && edits[i].Kind == LineChange.Same)
            {
                i++;
            }

            if (i == edits.Count)
            {
                yield break;
            }

            int start = Math.Max(0, i - Context);
            int end = i;

            while (true)
            {
                while (end < edits.Count && edits[end].Kind != LineChange.Same)
                {
                    end++;
                }

                int same = end;

                while (same < edits.Count && edits[same].Kind == LineChange.Same)
                {
                    same++;
                }

                // Close enough to the next change that their context would overlap: one hunk.
                if (same < edits.Count && same - end <= 2 * Context)
                {
                    end = same;
                    continue;
                }

                end = Math.Min(edits.Count, end + Context);
                break;
            }

            yield return (start, end);
            i = end;
        }
    }

    private static void WriteHunk(StringBuilder output, IReadOnlyList<LineEdit> edits, int start, int end, string[] a, string[] b)
    {
        int oldStart = -1;
        int newStart = -1;
        int oldCount = 0;
        int newCount = 0;

        for (int i = start; i < end; i++)
        {
            LineEdit edit = edits[i];

            if (edit.Kind != LineChange.Added)
            {
                oldCount++;
                oldStart = oldStart < 0 ? edit.Old : oldStart;
            }

            if (edit.Kind != LineChange.Removed)
            {
                newCount++;
                newStart = newStart < 0 ? edit.New : newStart;
            }
        }

        // An empty side is numbered by the line before it, as diff does: "-0,0" at the very top.
        oldStart = oldCount == 0 ? edits[start].Old : oldStart + 1;
        newStart = newCount == 0 ? edits[start].New : newStart + 1;

        output.Append(CultureInfo.InvariantCulture, $"@@ -{Range(oldStart, oldCount)} +{Range(newStart, newCount)} @@\n");

        for (int i = start; i < end; i++)
        {
            LineEdit edit = edits[i];

            (char sign, string line) = edit.Kind switch
            {
                LineChange.Removed => ('-', a[edit.Old]),
                LineChange.Added => ('+', b[edit.New]),
                _ => (' ', a[edit.Old]),
            };

            output.Append(sign).Append(line);

            if (!line.EndsWith('\n') && !line.EndsWith('\r'))
            {
                output.Append("\n\\ No newline at end of file\n");
            }
        }
    }

    private static string Range(int start, int count) =>
        count == 1 ? start.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{start},{count}");
}
