// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;

namespace PaulTechGuy.MQ.Folders;

/// <summary>Reads the Git marks of a folder, or of one file. Behind an interface for the scheduling's tests.</summary>
public interface IGitStatusReader
{
    /// <summary>The changed files below a folder, of the kinds the folder panel lists.</summary>
    Task<GitSnapshot> ReadFolderAsync(string folder, bool showAllFiles, CancellationToken cancellationToken);

    /// <summary>The same for a single file, whatever its kind. The snapshot's root is the file's folder.</summary>
    Task<GitSnapshot> ReadFileAsync(string file, CancellationToken cancellationToken);
}

/// <summary>
/// Reads which files differ from the last commit: finds the repository, checks that using it
/// stays on this PC, asks Git for its three lists and compares.
/// </summary>
public sealed class GitStatusReader(Func<string?>? findGit = null, TimeSpan? timeout = null) : IGitStatusReader
{
    /// <summary>Files listed below the root before giving up, as the folder panel's own look does.</summary>
    public const int MaximumFiles = 20_000;

    /// <summary>The first Git that can be told not to use a repository lying loose in a folder.</summary>
    private static readonly Version Oldest = new(2, 38);

    /// <summary>The first that can be told not to fetch what a partial clone left on the server.</summary>
    private static readonly Version OldestForPartialClone = new(2, 45);

    private readonly Func<string?> _findGit = findGit ?? GitExecutable.Find;
    private readonly GitComparer _comparer = new();
    private readonly Dictionary<string, Checked> _checked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private (string Path, Version Version)? _git;

    public Task<GitSnapshot> ReadFolderAsync(string folder, bool showAllFiles, CancellationToken cancellationToken) =>
        Task.Run(() => ReadAsync(folder, file: null, path => IsShown(path, showAllFiles), cancellationToken), cancellationToken);

    public Task<GitSnapshot> ReadFileAsync(string file, CancellationToken cancellationToken) =>
        Task.Run(
            () => ReadAsync(Path.GetDirectoryName(file) ?? file, file, _ => true, cancellationToken),
            cancellationToken);

    /// <summary>Whether the folder panel would list this path, given relative to its root.</summary>
    public static bool IsShown(string relative, bool showAllFiles)
    {
        ArgumentNullException.ThrowIfNull(relative);

        string[] parts = relative.Split('/', '\\');

        return FolderListing.IsListedFile(parts[^1], showAllFiles)
            && !parts[..^1].Any(FolderListing.IsAlwaysHiddenFolder);
    }

    private async Task<GitSnapshot> ReadAsync(
        string folder,
        string? file,
        Func<string, bool> isShown,
        CancellationToken cancellationToken)
    {
        // The repository is found from the real path, and the answer given in the caller's.
        string real = GitRepository.RealPath(folder);

        if (GitRepository.Find(real) is not { } repository)
        {
            return new GitSnapshot(folder);
        }

        GitSnapshot Unread(GitUnread why) => new(folder, null, repository, why);

        try
        {
            if (await GitAsync(cancellationToken).ConfigureAwait(false) is not { } git)
            {
                return Unread(GitUnread.NoGit);
            }

            var process = new GitProcess(git.Path, timeout);

            GitUnread problem = await CheckAsync(process, repository, git.Version, cancellationToken).ConfigureAwait(false);

            if (problem != GitUnread.None)
            {
                return Unread(problem);
            }

            string? name = file is null ? null : Path.GetFileName(GitRepository.RealPath(file));
            string[] only = name is null ? [] : ["--", name];
            string? ceiling = Path.GetDirectoryName(repository.Top);

            Task<GitOutput> Ask(params string[] arguments) =>
                process.RunAsync(real, ceiling, [.. arguments, .. only], cancellationToken);

            // Before the lists: an index written while they are read then counts as newer.
            DateTime indexUtc = File.GetLastWriteTimeUtc(Path.Combine(repository.GitFolder, "index"));

            GitOutput[] answers = await Task.WhenAll(
                Ask("ls-tree", "-r", "-z", "HEAD"),
                Ask("ls-files", "-s", "--debug", "-z"),
                Ask("ls-files", "-o", "--exclude-standard", "-z")).ConfigureAwait(false);

            // No commit yet is an answer, not a failure: everything is new.
            bool unborn = answers[0].Error.Contains("valid object name HEAD", StringComparison.OrdinalIgnoreCase);

            foreach (GitOutput answer in unborn ? answers[1..] : answers)
            {
                if (!answer.Succeeded)
                {
                    return Unread(WhyFailed(answer));
                }
            }

            var lists = new GitLists(
                unborn ? [] : GitListParser.Commit(answers[0].Text),
                GitListParser.Index(answers[1].Text),
                GitListParser.Untracked(answers[2].Text),
                indexUtc);

            if (lists.Commit.Count(e => isShown(e.Path)) > MaximumFiles || lists.Untracked.Count(isShown) > MaximumFiles)
            {
                return Unread(GitUnread.TooManyFiles);
            }

            return new GitSnapshot(folder, _comparer.Compare(real, lists, isShown, cancellationToken), repository);
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex) || ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Unread(GitUnread.Failed);
        }
    }

    private static GitUnread WhyFailed(GitOutput answer) =>
        answer.TimedOut ? GitUnread.TimedOut
        : answer.TooLong ? GitUnread.TooManyFiles
        : answer.Error.Contains("dubious ownership", StringComparison.OrdinalIgnoreCase) ? GitUnread.AnotherOwner
        : GitUnread.Failed;

    /// <summary>The installed Git and its version, found once and looked for again only if it goes.</summary>
    private async Task<(string Path, Version Version)?> GitAsync(CancellationToken cancellationToken)
    {
        if (_git is { } known && File.Exists(known.Path))
        {
            return known;
        }

        if (_findGit() is not { } path)
        {
            return null;
        }

        GitOutput output = await new GitProcess(path, timeout)
            .RunAsync(Environment.SystemDirectory, null, ["version"], cancellationToken)
            .ConfigureAwait(false);

        // "git version 2.54.0.windows.1"
        string[] parts = output.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] numbers = parts.Length > 2 ? parts[2].Split('.') : [];

        if (numbers.Length < 2 || !int.TryParse(numbers[0], out int major) || !int.TryParse(numbers[1], out int minor))
        {
            return (path, new Version(0, 0));
        }

        _git = (path, new Version(major, minor));

        return _git;
    }

    /// <summary>
    /// Reads the repository's own settings before Git acts on them. <c>git config --file</c>, run
    /// from a folder that is in no repository, lists a file and follows nothing in it.
    /// </summary>
    private async Task<GitUnread> CheckAsync(
        GitProcess git,
        GitRepository repository,
        Version version,
        CancellationToken cancellationToken)
    {
        if (version < Oldest)
        {
            return GitUnread.GitTooOld;
        }

        bool strangerFolder = GitRepository.IsNetworkPath(repository.GitFolder) || GitRepository.IsNetworkPath(repository.CommonFolder);

        // The ceiling is a list, and this would end it early.
        if ((strangerFolder && !GitRepository.IsNetworkPath(repository.Top)) || repository.Top.Contains(Path.PathSeparator))
        {
            return GitUnread.ReachesElsewhere;
        }

        List<KeyValuePair<string, string>> settings = [];

        foreach (string file in (string[])
            [Path.Combine(repository.CommonFolder, "config"), Path.Combine(repository.GitFolder, "config.worktree")])
        {
            if (!File.Exists(file))
            {
                continue;
            }

            // Checked again whenever the contents change, not the date, which an unpacked file can
            // bring along with it.
            string contents = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            Checked? known;

            lock (_gate)
            {
                known = _checked.GetValueOrDefault(file);
            }

            if (known?.Contents != contents)
            {
                GitOutput output = await git
                    .RunAsync(
                        Environment.SystemDirectory,
                        Path.GetDirectoryName(Environment.SystemDirectory),
                        ["config", "--file", file, "--no-includes", "--list", "-z"],
                        cancellationToken)
                    .ConfigureAwait(false);

                if (!output.Succeeded)
                {
                    return WhyFailed(output);
                }

                known = new Checked(contents, GitRepository.ParseSettings(output.Text));

                lock (_gate)
                {
                    _checked[file] = known;
                }
            }

            settings.AddRange(known.Settings);
        }

        if (repository.ReachesElsewhere(settings))
        {
            return GitUnread.ReachesElsewhere;
        }

        return GitRepository.IsPartialClone(settings) && version < OldestForPartialClone
            ? GitUnread.GitTooOld
            : GitUnread.None;
    }

    private sealed record Checked(string Contents, IReadOnlyList<KeyValuePair<string, string>> Settings);
}
