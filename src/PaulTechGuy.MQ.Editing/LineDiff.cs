// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Editing;

/// <summary>What happened to one line between two texts.</summary>
public enum LineChange
{
    /// <summary>The line is in both, at <see cref="LineEdit.Old"/> and <see cref="LineEdit.New"/>.</summary>
    Same,

    /// <summary>The old line at <see cref="LineEdit.Old"/> is gone; <see cref="LineEdit.New"/> is where it would have been.</summary>
    Removed,

    /// <summary>The new line at <see cref="LineEdit.New"/> was added; <see cref="LineEdit.Old"/> is where it went in.</summary>
    Added,
}

/// <summary>One step of an edit script, with zero-based line indexes into both texts.</summary>
public readonly record struct LineEdit(LineChange Kind, int Old, int New);

/// <summary>
/// The shortest edit script from one list of lines to another: Myers' algorithm, after the common
/// start and end are set aside. Lines are compared ordinally, so the caller decides what a line
/// is - the CLI's dry-run diff keeps each line's ending, bookmarks drop it.
///
/// A difference too large to trace in reasonable memory comes back as one run replacing
/// everything between the common start and end, which is still a correct script, only not the
/// smallest.
///
/// Two callers share it: <c>UnifiedDiff</c> in the CLI, and <see cref="BookmarkRelocator"/>,
/// which needs an unchanged line mapped to exactly where it went even when the document is full
/// of identical lines such as <c>---</c> or a fence.
/// </summary>
public static class LineDiff
{
    /// <summary>Beyond this many edits the trace is not kept, and the middle is replaced whole.</summary>
    private const int MaxEdits = 4000;

    /// <summary>Every line of both texts in order: each old line once, as Same or Removed, and each new line once, as Same or Added.</summary>
    public static IReadOnlyList<LineEdit> Of(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        int prefix = 0;

        while (prefix < a.Count && prefix < b.Count && string.Equals(a[prefix], b[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int suffix = 0;

        while (suffix < a.Count - prefix && suffix < b.Count - prefix
            && string.Equals(a[a.Count - suffix - 1], b[b.Count - suffix - 1], StringComparison.Ordinal))
        {
            suffix++;
        }

        var edits = new List<LineEdit>(a.Count + b.Count);

        for (int i = 0; i < prefix; i++)
        {
            edits.Add(new LineEdit(LineChange.Same, i, i));
        }

        edits.AddRange(Middle(a, b, prefix, a.Count - suffix, b.Count - suffix));

        for (int i = 0; i < suffix; i++)
        {
            edits.Add(new LineEdit(LineChange.Same, a.Count - suffix + i, b.Count - suffix + i));
        }

        return edits;
    }

    /// <summary>The shortest edit script between a[offset..aEnd] and b[offset..bEnd].</summary>
    private static List<LineEdit> Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int offset, int aEnd, int bEnd)
    {
        int n = aEnd - offset;
        int m = bEnd - offset;
        int max = n + m;

        if (max == 0)
        {
            return [];
        }

        var v = new int[(2 * max) + 2];
        var trace = new List<int[]>();

        for (int d = 0; d <= max; d++)
        {
            if (d > MaxEdits)
            {
                return ReplaceWhole(offset, aEnd, bEnd);
            }

            trace.Add((int[])v.Clone());

            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[max + k - 1] < v[max + k + 1])
                    ? v[max + k + 1]
                    : v[max + k - 1] + 1;
                int y = x - k;

                while (x < n && y < m && string.Equals(a[offset + x], b[offset + y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[max + k] = x;

                if (x >= n && y >= m)
                {
                    return Backtrack(trace, max, n, m, offset);
                }
            }
        }

        return ReplaceWhole(offset, aEnd, bEnd);
    }

    private static List<LineEdit> Backtrack(List<int[]> trace, int max, int n, int m, int offset)
    {
        var edits = new List<LineEdit>();
        int x = n;
        int y = m;

        for (int d = trace.Count - 1; d >= 0; d--)
        {
            int[] v = trace[d];
            int k = x - y;
            int previousK = k == -d || (k != d && v[max + k - 1] < v[max + k + 1]) ? k + 1 : k - 1;
            int previousX = v[max + previousK];
            int previousY = previousX - previousK;

            while (x > previousX && y > previousY)
            {
                edits.Add(new LineEdit(LineChange.Same, offset + x - 1, offset + y - 1));
                x--;
                y--;
            }

            if (d > 0)
            {
                edits.Add(x == previousX
                    ? new LineEdit(LineChange.Added, offset + x, offset + y - 1)
                    : new LineEdit(LineChange.Removed, offset + x - 1, offset + y));
            }

            x = previousX;
            y = previousY;
        }

        edits.Reverse();
        return edits;
    }

    private static List<LineEdit> ReplaceWhole(int offset, int aEnd, int bEnd)
    {
        var edits = new List<LineEdit>();

        for (int i = offset; i < aEnd; i++)
        {
            edits.Add(new LineEdit(LineChange.Removed, i, offset));
        }

        for (int j = offset; j < bEnd; j++)
        {
            edits.Add(new LineEdit(LineChange.Added, aEnd, j));
        }

        return edits;
    }
}
