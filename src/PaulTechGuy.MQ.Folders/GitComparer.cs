// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;

namespace PaulTechGuy.MQ.Folders;

/// <summary>How a file differs from the last commit.</summary>
public enum GitFileState
{
    /// <summary>It does not, or Git has no part in it.</summary>
    None,

    Modified,

    /// <summary>Not in the last commit, whether or not it has been added to the next.</summary>
    New,

    Conflict,
}

/// <summary>
/// Works out which files differ from the last commit, from what Git has recorded and the files
/// themselves. Git is not asked to compare them; see <see cref="GitProcess"/> for why.
///
/// A file whose date and size are the ones Git noted is unchanged, which settles nearly all of
/// them without opening one. The rest are hashed the way Git does it. Two things follow. A file
/// stored through a filter, as Git LFS does, never hashes to what was committed, so one that was
/// touched but not changed shows as modified until Git next notes its date. And a change of line
/// endings alone is not a change here, since Git's own settings decide whether it is one.
/// </summary>
public sealed class GitComparer
{
    /// <summary>A file larger than this is taken as changed rather than read.</summary>
    public const long MaximumHashedSize = 50L * 1024 * 1024;

    private const string RegularFile = "100";

    /// <summary>What a file hashed to, kept until its date or size changes.</summary>
    private readonly Dictionary<string, Hashed> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    /// <summary>The changed files, by path relative to the folder the lists are of.</summary>
    /// <param name="folder">The folder the lists are of.</param>
    /// <param name="isShown">Whether a relative path is one the caller has any use for. The others are never touched.</param>
    public IReadOnlyDictionary<string, GitFileState> Compare(
        string folder,
        GitLists lists,
        Func<string, bool> isShown,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(isShown);

        // Ignoring case, so a file renamed only in case is one file and not a deletion and an addition.
        Dictionary<string, GitFileState> states = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, GitTreeEntry> commit = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, GitIndexEntry> index = new(StringComparer.OrdinalIgnoreCase);

        foreach (GitTreeEntry entry in lists.Commit.Where(e => isShown(e.Path)))
        {
            commit[entry.Path] = entry;
        }

        foreach (GitIndexEntry entry in lists.Index.Where(e => isShown(e.Path)))
        {
            if (entry.Stage > 0)
            {
                states[entry.Path] = GitFileState.Conflict;
            }

            index[entry.Path] = entry;
        }

        IEnumerable<string> paths = commit.Keys
            .Concat(index.Keys)
            .Concat(lists.Untracked.Where(isShown))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (states.ContainsKey(path))
            {
                continue;
            }

            GitTreeEntry? committed = commit.GetValueOrDefault(path);
            GitIndexEntry? noted = index.GetValueOrDefault(path);

            // Links and nested repositories are not files with contents to compare.
            if ((committed?.Mode ?? noted?.Mode ?? RegularFile) is { } mode
                && !mode.StartsWith(RegularFile, StringComparison.Ordinal))
            {
                continue;
            }

            GitFileState state = StateOf(Path.Combine(folder, path), committed, noted, lists.IndexUtc);

            if (state != GitFileState.None)
            {
                states[path] = state;
            }
        }

        return states;
    }

    private GitFileState StateOf(string file, GitTreeEntry? committed, GitIndexEntry? noted, DateTime indexUtc)
    {
        FileInfo info;

        try
        {
            info = new FileInfo(file);

            // A deleted file has no row to put a mark on.
            if (!info.Exists)
            {
                return GitFileState.None;
            }

            if (committed is null)
            {
                return GitFileState.New;
            }

            if (noted is null || noted.Id != committed.Id)
            {
                return GitFileState.Modified;
            }

            // Written in the same moment as the index, a file may have changed again without its
            // date showing it, so only an older date is proof.
            if (noted.Size == info.Length && noted.ModifiedUtc == info.LastWriteTimeUtc && info.LastWriteTimeUtc < indexUtc)
            {
                return GitFileState.None;
            }

            if (info.Length > MaximumHashedSize)
            {
                return GitFileState.Modified;
            }

            Hashed hashed = HashOf(info, committed.Id.Length);

            return hashed.AsIs == committed.Id || hashed.WithLineFeeds == committed.Id
                ? GitFileState.None
                : GitFileState.Modified;
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex))
        {
            // Locked or gone since. The next look will say.
            return GitFileState.None;
        }
    }

    private Hashed HashOf(FileInfo info, int idLength)
    {
        lock (_gate)
        {
            if (_hashes.TryGetValue(info.FullName, out Hashed? known)
                && known.Size == info.Length
                && known.ModifiedUtc == info.LastWriteTimeUtc
                && known.AsIs.Length == idLength
                && DateTime.UtcNow - known.ModifiedUtc > TimeSpan.FromSeconds(2))
            {
                return known;
            }
        }

        byte[] bytes;

        using (var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }

        string asIs = GitHash(bytes, idLength);
        var hashed = new Hashed(info.Length, info.LastWriteTimeUtc, asIs, WithLineFeeds(bytes) is { } text ? GitHash(text, idLength) : asIs);

        lock (_gate)
        {
            _hashes[info.FullName] = hashed;
        }

        return hashed;
    }

    /// <summary>The id Git gives contents: a hash of the word "blob", the length, a NUL and the bytes.</summary>
    public static string GitHash(ReadOnlySpan<byte> bytes, int idLength = 40)
    {
        // SHA-1 because it is what names things in a repository, not for safety. A newer
        // repository can use SHA-256, which its longer ids give away.
#pragma warning disable CA5350
        using var hash = IncrementalHash.CreateHash(idLength == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
#pragma warning restore CA5350

        hash.AppendData(System.Text.Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"));
        hash.AppendData(bytes);

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The bytes with CRLF as LF, or null when there is nothing to change or it is not text.</summary>
    private static byte[]? WithLineFeeds(byte[] bytes)
    {
        // Git's own test for text: no NUL near the start.
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0) || bytes.AsSpan().IndexOf("\r\n"u8) < 0)
        {
            return null;
        }

        byte[] result = new byte[bytes.Length];
        int length = 0;

        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != (byte)'\r' || i + 1 == bytes.Length || bytes[i + 1] != (byte)'\n')
            {
                result[length++] = bytes[i];
            }
        }

        return result[..length];
    }

    private sealed record Hashed(long Size, DateTime ModifiedUtc, string AsIs, string WithLineFeeds);
}
