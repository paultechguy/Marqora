// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What bookmarks are filed under (docs/Bookmarks-Plan.md, D2): a file's normalized path, or for a
/// document with no file yet, its id. An untitled document's bookmarks live only as long as its
/// tab and are never written to disk; Save As files them under the new path (D12).
/// </summary>
public static class BookmarkKeys
{
    private const string UntitledPrefix = "untitled:";

    /// <summary>The key of a document that has no file.</summary>
    public static string Untitled(Guid documentId) => UntitledPrefix + documentId.ToString("N");

    /// <summary>Whether a key names an untitled document rather than a file.</summary>
    public static bool IsUntitled(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.StartsWith(UntitledPrefix, StringComparison.Ordinal);
    }
}
