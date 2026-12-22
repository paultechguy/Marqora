// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Which documents were unticked in the Folio window, kept as a list of paths so that a large set
/// does not have to be picked through again on the next share.
///
/// The ones left out are what is remembered, not the ones that went, so a document it has never
/// seen starts ticked. Sending one too many is seen in the list; leaving a new one out is not.
/// </summary>
public static class FolioSelection
{
    /// <summary>How many paths are worth remembering. Past it the closed documents go first.</summary>
    public const int Limit = 500;

    /// <summary>
    /// The documents to open unticked. None when that would be every one of them: they were left
    /// out of some other set, and a window with nothing ticked has nothing to share.
    /// </summary>
    public static IReadOnlyList<string> Unticked(IReadOnlyList<string> leftOut, IReadOnlyList<string> documents)
    {
        ArgumentNullException.ThrowIfNull(leftOut);
        ArgumentNullException.ThrowIfNull(documents);

        HashSet<string> remembered = new(leftOut, StringComparer.OrdinalIgnoreCase);
        string[] unticked = [.. documents.Where(remembered.Contains)];

        return unticked.Length < documents.Count ? unticked : [];
    }

    /// <summary>
    /// What to remember, given the documents on screen and the ones unticked among them. A
    /// document that is not on screen stays as it was.
    /// </summary>
    public static IReadOnlyList<string> Remember(
        IReadOnlyList<string> leftOut,
        IReadOnlyList<string> documents,
        IReadOnlyList<string> unticked)
    {
        ArgumentNullException.ThrowIfNull(leftOut);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(unticked);

        return
        [
            .. unticked
                .Concat(leftOut.Except(documents, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(Limit),
        ];
    }
}
