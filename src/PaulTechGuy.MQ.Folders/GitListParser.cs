// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Folders;

/// <summary>One file of the last commit, as <c>git ls-tree</c> lists it.</summary>
public sealed record GitTreeEntry(string Path, string Mode, string Id);

/// <summary>
/// One file of Git's index, as <c>git ls-files -s --debug</c> lists it. The date and size are the
/// file's when Git last looked; null when they could not be read, and the file is then hashed.
/// </summary>
/// <param name="Stage">0, or 1 to 3 for the sides of a merge conflict.</param>
public sealed record GitIndexEntry(string Path, string Mode, string Id, int Stage, DateTime? ModifiedUtc, long? Size);

/// <summary>What Git has recorded about a folder. Paths are relative to it, with '/' separators.</summary>
/// <param name="IndexUtc">When the index was written: a file as new as that may have changed since.</param>
public sealed record GitLists(
    IReadOnlyList<GitTreeEntry> Commit,
    IReadOnlyList<GitIndexEntry> Index,
    IReadOnlyList<string> Untracked,
    DateTime IndexUtc);

/// <summary>
/// Reads the output of the three listing commands. All of them are asked for with <c>-z</c>, so
/// names are never quoted and each ends in a NUL.
/// </summary>
public static class GitListParser
{
    /// <summary><c>mode type id TAB path</c>.</summary>
    public static IReadOnlyList<GitTreeEntry> Commit(string output)
    {
        List<GitTreeEntry> entries = [];

        foreach (string item in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = item.IndexOf('\t', StringComparison.Ordinal);
            string[] fields = tab < 0 ? [] : item[..tab].Split(' ');

            if (fields.Length >= 3)
            {
                entries.Add(new GitTreeEntry(item[(tab + 1)..], fields[0], fields[2]));
            }
        }

        return entries;
    }

    /// <summary>
    /// <c>mode id stage TAB path</c>, a NUL, and then indented lines with what Git remembers of
    /// the file. Those lines run up to the next entry, so each piece between two NULs holds the
    /// details of one file followed by the start of the next. Git does not promise their form,
    /// so anything unexpected in them only loses the date and size.
    /// </summary>
    public static IReadOnlyList<GitIndexEntry> Index(string output)
    {
        List<GitIndexEntry> entries = [];

        foreach (string piece in output.Split('\0'))
        {
            int start = 0;

            while (start < piece.Length && piece[start] == ' ')
            {
                int end = piece.IndexOf('\n', start);
                string line = end < 0 ? piece[start..] : piece[start..end];

                if (entries.Count > 0)
                {
                    entries[^1] = WithDetail(entries[^1], line.Trim());
                }

                start = end < 0 ? piece.Length : end + 1;
            }

            string item = piece[start..];
            int tab = item.IndexOf('\t', StringComparison.Ordinal);
            string[] fields = tab < 0 ? [] : item[..tab].Split(' ');

            if (fields.Length == 3 && int.TryParse(fields[2], out int stage))
            {
                entries.Add(new GitIndexEntry(item[(tab + 1)..], fields[0], fields[1], stage, null, null));
            }
        }

        return entries;
    }

    /// <summary>One path each. A nested repository ends in '/' and is not a file, so it is left out.</summary>
    public static IReadOnlyList<string> Untracked(string output) =>
        [.. output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.EndsWith('/'))];

    private static GitIndexEntry WithDetail(GitIndexEntry entry, string line)
    {
        string[] parts = line.Split([':', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

        if (parts is ["mtime", string seconds, string nanoseconds]
            && long.TryParse(seconds, out long s)
            && long.TryParse(nanoseconds, out long n)
            && s is >= 0 and < 253_402_300_800
            && n is >= 0 and < 1_000_000_000)
        {
            return entry with { ModifiedUtc = DateTime.UnixEpoch.AddTicks((s * TimeSpan.TicksPerSecond) + (n / 100)) };
        }

        return parts is ["size", string size, ..] && long.TryParse(size, out long bytes)
            ? entry with { Size = bytes }
            : entry;
    }
}
