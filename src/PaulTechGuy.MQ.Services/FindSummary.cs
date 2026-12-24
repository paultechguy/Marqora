// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Services;

/// <summary>What a search of a folder covered, and what it had to leave out.</summary>
public sealed record FindCoverage(
    string FolderName,
    int Files,
    int UnreadableFiles = 0,
    int UnreadableFolders = 0,
    int OnlineOnly = 0,
    int TooLarge = 0,
    int SkippedLinks = 0,
    bool IsIncomplete = false);

/// <summary>
/// Find All's status line.
///
/// A folder search says how much it looked at and what it passed over, because the files are not
/// on screen as tabs are: "no matches" means little if three files were never read.
/// </summary>
public static class FindSummary
{
    /// <summary>For a search of the open tabs.</summary>
    public static string Tabs(FindResults results)
    {
        ArgumentNullException.ThrowIfNull(results);

        if (results.TotalMatches == 0)
        {
            return "No matches.";
        }

        string where = results.Documents.Count == 1
            ? results.Documents[0].Name
            : $"{results.Documents.Count} documents";

        return results.Truncated ? Cut(results, where) : $"{Matches(results)} in {where}.";
    }

    /// <summary>For a search of a folder.</summary>
    public static string Folder(FindResults results, FindCoverage coverage)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(coverage);

        return Said(results, coverage) + LeftOut(coverage);
    }

    public static string Missing(string folderName) => $"{folderName} can't be found.";

    private static string Said(FindResults results, FindCoverage coverage)
    {
        if (results.Truncated)
        {
            // No total: the search stopped here, so the rest of the folder was never counted.
            return Cut(results, Count(results.Documents.Count, "file"));
        }

        if (coverage.Files == 0)
        {
            return $"There are no markdown files to search in {coverage.FolderName}.";
        }

        string files = Count(coverage.Files, "file");

        return results.TotalMatches == 0
            ? $"No matches in {files} in {coverage.FolderName}."
            : $"{Matches(results)} in {results.Documents.Count:N0} of {files} in {coverage.FolderName}.";
    }

    private static string LeftOut(FindCoverage coverage)
    {
        var said = new List<string>();

        void Add(int count, string one, string many)
        {
            if (count > 0)
            {
                said.Add(count == 1 ? $"1 {one}" : $"{count:N0} {many}");
            }
        }

        Add(coverage.UnreadableFiles, "file could not be read.", "files could not be read.");
        Add(coverage.UnreadableFolders, "folder could not be read.", "folders could not be read.");
        Add(coverage.OnlineOnly, "online-only item was not searched.", "online-only items were not searched.");
        Add(coverage.TooLarge, "very large file was not searched.", "very large files were not searched.");
        Add(coverage.SkippedLinks, "linked folder was not followed.", "linked folders were not followed.");

        if (coverage.IsIncomplete)
        {
            said.Add("Not every folder was searched.");
        }

        return said.Count == 0 ? string.Empty : " " + string.Join(" ", said);
    }

    private static string Cut(FindResults results, string where) =>
        $"The first {Matches(results)} in {where}. Narrow the search to see the rest.";

    private static string Matches(FindResults results) =>
        results.TotalMatches == 1 ? "1 match" : $"{results.TotalMatches} matches";

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";
}
