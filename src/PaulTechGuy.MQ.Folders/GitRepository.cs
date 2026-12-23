// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace PaulTechGuy.MQ.Folders;

/// <summary>Why there are no Git marks for a folder that is in a repository.</summary>
public enum GitUnread
{
    /// <summary>It was read, or it is not in a repository and there is nothing to say.</summary>
    None,

    NoGit,

    GitTooOld,

    /// <summary>The repository's own settings point at a network place, or at further settings files.</summary>
    ReachesElsewhere,

    /// <summary>Git will not read a repository that belongs to another Windows user.</summary>
    AnotherOwner,

    TimedOut,

    TooManyFiles,

    Failed,
}

/// <summary>Where a repository keeps its things.</summary>
/// <param name="Top">The folder holding <c>.git</c>.</param>
/// <param name="GitFolder">This working copy's own Git folder: its index, HEAD and <c>config.worktree</c>.</param>
/// <param name="CommonFolder">The shared one: <c>config</c> and the objects. The same folder unless this is a worktree.</param>
public sealed record GitRepository(string Top, string GitFolder, string CommonFolder)
{
    /// <summary>
    /// The repository a folder is in, worked out from files alone, or null. Expects a real path,
    /// from <see cref="RealPath"/>.
    /// </summary>
    public static GitRepository? Find(string folder)
    {
        if (GitIgnoreReader.FindRepositoryTop(folder) is not { } top)
        {
            return null;
        }

        try
        {
            string git = Path.Combine(top, ".git");

            if (File.Exists(git))
            {
                // A worktree or a submodule: one line saying where the folder is.
                const string prefix = "gitdir:";
                string line = File.ReadAllText(git).Trim();

                if (!line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return null;
                }

                git = Resolve(top, line[prefix.Length..].Trim());
            }

            string pointer = Path.Combine(git, "commondir");

            // A network path is not touched here, not even to see whether it is there.
            string common = IsNetworkPath(git) && !IsNetworkPath(top)
                ? git
                : File.Exists(pointer) ? Resolve(git, File.ReadAllText(pointer).Trim()) : git;

            return new GitRepository(top, git, common);
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex) || ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether using this repository would touch the network, or settings that have not been
    /// checked. Git follows these as soon as it opens a repository, whatever it is asked, and
    /// Windows signs in to a network place the moment a path to it is opened.
    /// </summary>
    /// <param name="settings">The repository's own settings, from <see cref="ParseSettings"/>.</param>
    public bool ReachesElsewhere(IReadOnlyList<KeyValuePair<string, string>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // A repository opened on a share is where somebody chose to be.
        if (IsNetworkPath(Top))
        {
            return settings.Any(s => IsInclude(s.Key));
        }

        return IsNetworkPath(GitFolder)
            || IsNetworkPath(CommonFolder)
            || settings.Any(s => IsInclude(s.Key) || (IsPathSetting(s.Key) && IsNetworkPath(s.Value)))
            || BorrowsFromNetwork(Path.Combine(CommonFolder, "objects"), depth: 0);
    }

    /// <summary>Whether some of this repository's objects are left on a server, to be fetched when wanted.</summary>
    public static bool IsPartialClone(IReadOnlyList<KeyValuePair<string, string>> settings) =>
        settings.Any(s =>
            s.Key.Equals("extensions.partialclone", StringComparison.OrdinalIgnoreCase)
            || (s.Key.StartsWith("remote.", StringComparison.OrdinalIgnoreCase)
                && s.Key.EndsWith(".promisor", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Reads <c>git config --list -z</c>: a key, a line break, the value, a NUL.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseSettings(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        return
        [
            .. output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(item =>
            {
                int end = item.IndexOf('\n', StringComparison.Ordinal);

                return end < 0
                    ? new KeyValuePair<string, string>(item, string.Empty)
                    : new KeyValuePair<string, string>(item[..end], item[(end + 1)..]);
            }),
        ];
    }

    public static bool IsNetworkPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        string p = path.Trim().Trim('"');

        return p.Length >= 2 && (p[0] is '\\' or '/') && (p[1] is '\\' or '/');
    }

    /// <summary>
    /// The path Windows finally arrives at, in the case it is stored in: through a junction, a
    /// <c>subst</c> drive, or a name typed in another case. Git compares all of those as text.
    /// The path itself when it cannot be worked out.
    /// </summary>
    public static string RealPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        const uint anyShare = 7;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;

        using var handle = CreateFileW(path, 0, anyShare, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return path;
        }

        char[] buffer = new char[32 * 1024];
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);

        if (length == 0 || length >= buffer.Length)
        {
            return path;
        }

        string full = new(buffer, 0, (int)length);

        return full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + full[8..]
            : full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full[4..]
            : full;
    }

    private static bool IsInclude(string key) =>
        key.StartsWith("include.", StringComparison.OrdinalIgnoreCase)
        || key.StartsWith("includeif.", StringComparison.OrdinalIgnoreCase);

    private static bool IsPathSetting(string key) =>
        key.Equals("core.worktree", StringComparison.OrdinalIgnoreCase)
        || key.Equals("core.excludesfile", StringComparison.OrdinalIgnoreCase)
        || key.Equals("core.attributesfile", StringComparison.OrdinalIgnoreCase)
        || key.Equals("core.hookspath", StringComparison.OrdinalIgnoreCase);

    /// <summary>A repository can borrow objects from another, which can borrow from a third.</summary>
    private static bool BorrowsFromNetwork(string objects, int depth)
    {
        string file = Path.Combine(objects, "info", "alternates");

        try
        {
            if (!File.Exists(file))
            {
                return false;
            }

            // Git itself stops at five.
            return depth > 5 || File.ReadLines(file)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && l[0] != '#')
                .Any(l => IsNetworkPath(l) || BorrowsFromNetwork(Resolve(objects, l.Trim('"')), depth + 1));
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex) || ex is ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    /// <summary>A path from a Git file, which may be relative and uses '/'. A network path is left as it is.</summary>
    private static string Resolve(string folder, string path) =>
        IsNetworkPath(path) ? path : Path.GetFullPath(path, folder);

    // DllImport rather than LibraryImport, as elsewhere: it needs no unsafe code in the project.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        Microsoft.Win32.SafeHandles.SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
