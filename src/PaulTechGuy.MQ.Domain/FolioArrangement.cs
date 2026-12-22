// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>What puts the documents in order when the Folio window opens.</summary>
public enum FolioOrder
{
    /// <summary>The order of the tabs, which is where everybody starts.</summary>
    Tabs = 0,

    /// <summary>By document name, A to Z.</summary>
    Name = 1,

    /// <summary>The order the documents were last dragged into.</summary>
    Custom = 2,
}

/// <summary>
/// The order somebody dragged a Folio's documents into, kept as a list of paths so that it can
/// be used again on whatever is open next time.
///
/// There is one arrangement, the latest. It outlives the exact set it was made from: documents
/// that are closed keep their places in it, and documents it has never seen go last.
/// </summary>
public static class FolioArrangement
{
    /// <summary>
    /// How many paths are worth remembering. Past it the closed documents are let go, so that a
    /// list which only ever gains names cannot grow for as long as Marqora is installed.
    /// </summary>
    public const int Limit = 500;

    /// <summary>Whether an arrangement has anything to say about these documents.</summary>
    public static bool Covers(IReadOnlyList<string> arrangement, IReadOnlyList<string> documents)
    {
        ArgumentNullException.ThrowIfNull(arrangement);
        ArgumentNullException.ThrowIfNull(documents);

        return arrangement.Intersect(documents, StringComparer.OrdinalIgnoreCase).Any();
    }

    /// <summary>
    /// The documents in the arranged order, with the ones it does not name after them in the
    /// order they were given.
    /// </summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> arrangement, IReadOnlyList<string> documents)
    {
        ArgumentNullException.ThrowIfNull(arrangement);
        ArgumentNullException.ThrowIfNull(documents);

        Dictionary<string, int> places = new(StringComparer.OrdinalIgnoreCase);

        foreach (string path in arrangement)
        {
            places.TryAdd(path, places.Count);
        }

        // A stable sort, so everything without a place stays in the order it came.
        return [.. documents.OrderBy(path => places.GetValueOrDefault(path, int.MaxValue))];
    }

    /// <summary>
    /// The arrangement after the documents on screen have been dragged into a new order.
    ///
    /// A document that is not on screen stays behind the one it used to follow. When nothing on
    /// screen was in the old arrangement it belonged to some other set, and the new one simply
    /// replaces it.
    /// </summary>
    public static IReadOnlyList<string> Rearrange(IReadOnlyList<string> arrangement, IReadOnlyList<string> documents)
    {
        ArgumentNullException.ThrowIfNull(arrangement);
        ArgumentNullException.ThrowIfNull(documents);

        if (!Covers(arrangement, documents))
        {
            return [.. documents];
        }

        List<string> result = [.. documents];
        string? previous = null;

        foreach (string path in arrangement.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!documents.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                int after = previous is null
                    ? -1
                    : result.FindIndex(p => string.Equals(p, previous, StringComparison.OrdinalIgnoreCase));

                result.Insert(after + 1, path);
            }

            previous = path;
        }

        return result.Count <= Limit ? result : [.. documents];
    }
}
