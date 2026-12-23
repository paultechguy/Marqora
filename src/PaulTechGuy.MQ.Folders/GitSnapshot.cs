// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Folders;

/// <summary>How many files below a folder differ from the last commit, by kind.</summary>
public readonly record struct GitFolderCounts(int Modified, int New, int Conflicts)
{
    public bool Any => Modified + New + Conflicts > 0;

    internal GitFolderCounts Plus(GitFileState state) => state switch
    {
        GitFileState.Modified => this with { Modified = Modified + 1 },
        GitFileState.New => this with { New = New + 1 },
        GitFileState.Conflict => this with { Conflicts = Conflicts + 1 },
        _ => this,
    };
}

/// <summary>
/// The files below a folder that differ from the last commit, at one moment. Folder totals are
/// worked out here once, because the rows that show them are redrawn far more often.
/// </summary>
public sealed class GitSnapshot
{
    private readonly Dictionary<string, GitFileState> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GitFolderCounts> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="root">The folder, spelled as the caller spells it.</param>
    /// <param name="states">Changed files by path relative to it, with either separator.</param>
    /// <param name="repository">The repository it is in, or null when it is in none.</param>
    /// <param name="unread">Why there is nothing here, when there should have been.</param>
    public GitSnapshot(
        string root,
        IReadOnlyDictionary<string, GitFileState>? states = null,
        GitRepository? repository = null,
        GitUnread unread = GitUnread.None)
    {
        Root = FolderPaths.TrimEnd(root);
        Repository = repository;
        Unread = unread;

        foreach ((string path, GitFileState state) in states ?? new Dictionary<string, GitFileState>())
        {
            Add(Path.Combine(Root, path.Replace('/', '\\')), state);
        }
    }

    private GitSnapshot(GitSnapshot from, Func<string, string> rename)
        : this(from.Root, null, from.Repository, from.Unread)
    {
        foreach ((string path, GitFileState state) in from._files)
        {
            Add(rename(path), state);
        }
    }

    public string Root { get; }

    public GitRepository? Repository { get; }

    public GitUnread Unread { get; }

    /// <summary>Whether the folder is in a repository that was read, so its rows have a place for a letter.</summary>
    public bool HasMarks => Repository is not null && Unread == GitUnread.None;

    public GitFileState StateOf(string file) => _files.GetValueOrDefault(file);

    public GitFolderCounts CountsOf(string folder) => _folders.GetValueOrDefault(FolderPaths.TrimEnd(folder));

    /// <summary>The same marks after a file or folder was renamed, to stand until Git is asked again.</summary>
    public GitSnapshot Renamed(string from, string to) =>
        new(this, path => FolderPaths.IsSameOrUnder(path, from) ? FolderPaths.Rebase(path, from, to) : path);

    private void Add(string file, GitFileState state)
    {
        _files[file] = state;

        for (string? folder = Path.GetDirectoryName(file);
             folder is not null && FolderPaths.IsUnder(folder, Root);
             folder = Path.GetDirectoryName(folder))
        {
            _folders[folder] = _folders.GetValueOrDefault(folder).Plus(state);
        }
    }
}

/// <summary>Everything the Git marks say, in one place: the letters, and the words behind them.</summary>
public static class GitWording
{
    public static string Letter(GitFileState state) => state switch
    {
        GitFileState.Modified => "M",
        GitFileState.New => "U",
        GitFileState.Conflict => "C",
        _ => string.Empty,
    };

    /// <summary>For a tooltip, and for Narrator in lower case.</summary>
    public static string? Describe(GitFileState state) => state switch
    {
        GitFileState.Modified => "Changed since the last commit",
        GitFileState.New => "New, not in the last commit",
        GitFileState.Conflict => "Merge conflict",
        _ => null,
    };

    /// <summary>For the status bar; empty when there is nothing to say.</summary>
    public static string Status(GitFileState state) => state switch
    {
        GitFileState.Modified => "Git: modified",
        GitFileState.New => "Git: new",
        GitFileState.Conflict => "Git: conflict",
        _ => string.Empty,
    };

    /// <summary>What a folder holds, as "Changes inside: 2 modified, 1 new".</summary>
    public static string? Describe(GitFolderCounts counts)
    {
        if (!counts.Any)
        {
            return null;
        }

        List<string> parts = [];

        if (counts.Conflicts > 0)
        {
            parts.Add(counts.Conflicts == 1 ? "1 conflict" : $"{counts.Conflicts} conflicts");
        }

        if (counts.Modified > 0)
        {
            parts.Add($"{counts.Modified} modified");
        }

        if (counts.New > 0)
        {
            parts.Add($"{counts.New} new");
        }

        return "Changes inside: " + string.Join(", ", parts);
    }

    /// <summary>Why a repository has no marks, for the panel's menu; null when there is nothing to explain.</summary>
    public static string? Describe(GitUnread unread) => unread switch
    {
        GitUnread.NoGit => "No Git status: Git is not installed",
        GitUnread.GitTooOld => "No Git status: this repository needs a newer Git",
        GitUnread.ReachesElsewhere => "No Git status: this repository's settings point outside it",
        GitUnread.AnotherOwner => "No Git status: another Windows user owns this repository",
        GitUnread.TimedOut => "No Git status: Git took too long",
        GitUnread.TooManyFiles => "No Git status: too many files",
        GitUnread.Failed => "No Git status: Git could not read this repository",
        _ => null,
    };
}
