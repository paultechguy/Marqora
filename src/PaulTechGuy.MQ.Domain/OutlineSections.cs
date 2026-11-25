// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>One row the outline panel shows: which heading it is, and where it sits in the tree.</summary>
/// <param name="Index">The heading's place in the document's whole outline.</param>
/// <param name="Parent">The listed heading this one sits under, by place in the outline, or -1.</param>
/// <param name="Depth">How many listed headings it sits under; zero at the top.</param>
/// <param name="CanExpand">Whether it has listed headings under it to show or hide.</param>
/// <param name="IsExpanded">Whether those are showing. False when there are none.</param>
/// <param name="PositionInSet">Its place among its siblings, from one.</param>
/// <param name="SizeOfSet">How many siblings there are, itself included.</param>
public readonly record struct OutlineSectionRow(
    int Index,
    int Parent,
    int Depth,
    bool CanExpand,
    bool IsExpanded,
    int PositionInSet,
    int SizeOfSet);

/// <summary>
/// The outline's headings as sections: which sits under which, which rows a set of collapsed
/// sections leaves showing, and which heading is which after an edit.
///
/// A section is a heading and everything to the next heading at its level or above. A heading
/// inside a quote, a list or a container is part of the section around it and has none of its
/// own (see <see cref="OutlineHeading.IsNested"/>).
/// </summary>
public static class OutlineSections
{
    /// <summary>
    /// The rows to show.
    ///
    /// Only listed headings count as parents. One the depth limit leaves out cannot be opened
    /// from the panel, so a collapse it remembers must not hide anything.
    ///
    /// A filter ignores collapse altogether, and nothing can be expanded while it is on: a match
    /// hidden by a collapsed section would look like no match.
    /// </summary>
    public static IReadOnlyList<OutlineSectionRow> Rows(
        IReadOnlyList<OutlineHeading> outline,
        IReadOnlySet<int> collapsed,
        string? term,
        int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(collapsed);

        if (!string.IsNullOrWhiteSpace(term))
        {
            return Filtered(outline, term.Trim(), maxDepth);
        }

        int[] parents = ListedParents(outline, maxDepth);
        int[] childCount = new int[outline.Count];
        int[] position = new int[outline.Count];
        int[] depth = new int[outline.Count];
        bool[] hidden = new bool[outline.Count];
        int roots = 0;

        for (int i = 0; i < outline.Count; i++)
        {
            if (!IsListed(outline[i], maxDepth))
            {
                continue;
            }

            int parent = parents[i];

            position[i] = parent < 0 ? ++roots : ++childCount[parent];

            // A parent always comes before its children, so its own answers are settled.
            if (parent >= 0)
            {
                depth[i] = depth[parent] + 1;
                hidden[i] = hidden[parent] || collapsed.Contains(parent);
            }
        }

        List<OutlineSectionRow> rows = [];

        for (int i = 0; i < outline.Count; i++)
        {
            if (hidden[i] || !IsListed(outline[i], maxDepth))
            {
                continue;
            }

            bool canExpand = childCount[i] > 0;
            int parent = parents[i];

            rows.Add(new OutlineSectionRow(
                i,
                parent,
                depth[i],
                canExpand,
                canExpand && !collapsed.Contains(i),
                position[i],
                parent < 0 ? roots : childCount[parent]));
        }

        return rows;
    }

    /// <summary>Every listed heading with listed headings under it, for Collapse All.</summary>
    public static IReadOnlySet<int> Expandable(IReadOnlyList<OutlineHeading> outline, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(outline);

        int[] parents = ListedParents(outline, maxDepth);
        HashSet<int> found = [];

        for (int i = 0; i < outline.Count; i++)
        {
            if (parents[i] >= 0 && IsListed(outline[i], maxDepth))
            {
                found.Add(parents[i]);
            }
        }

        return found;
    }

    /// <summary>
    /// For each heading of <paramref name="after"/>, the heading of <paramref name="before"/> it
    /// is, or -1 for a new one. What lets a collapsed section stay collapsed through an edit.
    ///
    /// The surest evidence first. A heading found once under the same ancestors in both is the
    /// same one wherever it has moved to; then one whose level and words are found once; then
    /// equal ones taken in order; and last, a single unmatched heading between two matched
    /// neighbors, which is a rename. Taking equal ones in order any earlier would hand one
    /// section's state to its namesake when the two trade places.
    /// </summary>
    public static int[] Match(IReadOnlyList<OutlineHeading> before, IReadOnlyList<OutlineHeading> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        int[] matches = new int[after.Count];

        // An edit to a paragraph leaves every heading as it was, and that is nearly every edit.
        if (SameHeadings(before, after))
        {
            for (int i = 0; i < matches.Length; i++)
            {
                matches[i] = i;
            }

            return matches;
        }

        Array.Fill(matches, -1);

        bool[] taken = new bool[before.Count];

        Pair(Paths(before), Paths(after), matches, taken, uniqueOnly: true);

        string[] wordsBefore = [.. before.Select(Words)];
        string[] wordsAfter = [.. after.Select(Words)];

        Pair(wordsBefore, wordsAfter, matches, taken, uniqueOnly: true);
        Pair(wordsBefore, wordsAfter, matches, taken, uniqueOnly: false);

        PairRenames(before.Count, matches, taken);

        return matches;
    }

    /// <summary>Carries a set of collapsed sections across an edit.</summary>
    public static HashSet<int> Carry(IReadOnlySet<int> collapsed, int[] matches)
    {
        ArgumentNullException.ThrowIfNull(collapsed);
        ArgumentNullException.ThrowIfNull(matches);

        HashSet<int> carried = [];

        for (int i = 0; i < matches.Length; i++)
        {
            if (matches[i] >= 0 && collapsed.Contains(matches[i]))
            {
                carried.Add(i);
            }
        }

        return carried;
    }

    private static List<OutlineSectionRow> Filtered(
        IReadOnlyList<OutlineHeading> outline, string term, int maxDepth)
    {
        List<int> kept = [];

        for (int i = 0; i < outline.Count; i++)
        {
            if (IsListed(outline[i], maxDepth) && OutlineNavigation.Matches(outline[i], term))
            {
                kept.Add(i);
            }
        }

        return [.. kept.Select((index, place) =>
            new OutlineSectionRow(index, -1, 0, false, false, place + 1, kept.Count))];
    }

    private static bool IsListed(OutlineHeading heading, int maxDepth) =>
        maxDepth <= OutlineNavigation.UnlimitedDepth || heading.Level <= maxDepth;

    /// <summary>The nearest listed heading each one sits under, or -1.</summary>
    private static int[] ListedParents(IReadOnlyList<OutlineHeading> outline, int maxDepth)
    {
        int[] parents = Parents(outline);

        for (int i = 0; i < parents.Length; i++)
        {
            // A parent comes first, so its own has already been made a listed one.
            if (parents[i] >= 0 && !IsListed(outline[parents[i]], maxDepth))
            {
                parents[i] = parents[parents[i]];
            }
        }

        return parents;
    }

    private static int[] Parents(IReadOnlyList<OutlineHeading> outline)
    {
        int[] parents = new int[outline.Count];
        Stack<int> open = [];

        for (int i = 0; i < outline.Count; i++)
        {
            OutlineHeading heading = outline[i];

            if (heading.ClosesLevel > 0)
            {
                Close(heading.ClosesLevel);
            }

            if (!heading.IsNested)
            {
                Close(heading.Level);
            }

            parents[i] = open.Count > 0 ? open.Peek() : -1;

            if (!heading.IsNested)
            {
                open.Push(i);
            }
        }

        return parents;

        void Close(int level)
        {
            while (open.Count > 0 && outline[open.Peek()].Level >= level)
            {
                open.Pop();
            }
        }
    }

    private static bool SameHeadings(IReadOnlyList<OutlineHeading> before, IReadOnlyList<OutlineHeading> after)
    {
        if (before.Count != after.Count)
        {
            return false;
        }

        for (int i = 0; i < before.Count; i++)
        {
            if (before[i].Level != after[i].Level || before[i].Text != after[i].Text)
            {
                return false;
            }
        }

        return true;
    }

    private static string Words(OutlineHeading heading) => $"{heading.Level} {heading.Text}";

    /// <summary>Each heading's words after its ancestors', joined by a line break, which no heading can hold.</summary>
    private static string[] Paths(IReadOnlyList<OutlineHeading> outline)
    {
        int[] parents = Parents(outline);
        string[] paths = new string[outline.Count];

        for (int i = 0; i < paths.Length; i++)
        {
            paths[i] = parents[i] < 0 ? Words(outline[i]) : paths[parents[i]] + "\n" + Words(outline[i]);
        }

        return paths;
    }

    private static void Pair(string[] before, string[] after, int[] matches, bool[] taken, bool uniqueOnly)
    {
        Dictionary<string, List<int>> waiting = [];
        Dictionary<string, int> wanted = [];
        Dictionary<string, int> used = [];

        for (int i = 0; i < before.Length; i++)
        {
            if (taken[i])
            {
                continue;
            }

            if (!waiting.TryGetValue(before[i], out List<int>? places))
            {
                waiting[before[i]] = places = [];
            }

            places.Add(i);
        }

        for (int i = 0; i < after.Length; i++)
        {
            if (matches[i] < 0)
            {
                wanted[after[i]] = wanted.GetValueOrDefault(after[i]) + 1;
            }
        }

        for (int i = 0; i < after.Length; i++)
        {
            if (matches[i] >= 0
                || !waiting.TryGetValue(after[i], out List<int>? places)
                || (uniqueOnly && (places.Count != 1 || wanted[after[i]] != 1)))
            {
                continue;
            }

            int next = used.GetValueOrDefault(after[i]);

            if (next < places.Count)
            {
                matches[i] = places[next];
                taken[places[next]] = true;
                used[after[i]] = next + 1;
            }
        }
    }

    private static void PairRenames(int beforeCount, int[] matches, bool[] taken)
    {
        for (int i = 0; i < matches.Length; i++)
        {
            int previous = i == 0 ? -1 : matches[i - 1];

            // Already matched, or the heading above is new too and there is nothing to count on from.
            if (matches[i] >= 0 || (i > 0 && previous < 0))
            {
                continue;
            }

            int candidate = previous + 1;
            int next = i + 1 < matches.Length ? matches[i + 1] : beforeCount;

            if (candidate < beforeCount && !taken[candidate] && next == candidate + 1)
            {
                matches[i] = candidate;
                taken[candidate] = true;
            }
        }
    }
}
