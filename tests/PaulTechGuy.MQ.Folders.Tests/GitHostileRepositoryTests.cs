// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

/// <summary>
/// Opening a folder must not run anything that folder brought with it.
///
/// Each trap is first sprung with <c>git status</c>, which is what proves it is armed, and then
/// the reader is let loose on the same folder. A new Git version is a reason to run these again.
/// </summary>
public sealed class GitHostileRepositoryTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_filter_the_repository_names_does_not_run()
    {
        using ScratchRepository repo = Committed("*.md filter=evil\n");
        repo.Git("config", "filter.evil.clean", repo.Plant("clean"));

        await ShouldRunNothingAsync(repo, sprungByStatus: "clean");
    }

    [Fact]
    public async Task A_filter_process_does_not_run()
    {
        using ScratchRepository repo = Committed("*.md filter=evil\n");
        repo.Git("config", "filter.evil.process", repo.Plant("process", filter: false));

        await ShouldRunNothingAsync(repo, sprungByStatus: "process");
    }

    [Fact]
    public async Task A_file_monitor_the_repository_names_does_not_run()
    {
        using ScratchRepository repo = Committed();
        repo.Git("config", "core.fsmonitor", repo.Plant("monitor", filter: false));

        await ShouldRunNothingAsync(repo, sprungByStatus: "monitor");
    }

    [Fact]
    public async Task A_program_reached_through_Git_LFS_does_not_run()
    {
        using ScratchRepository repo = Committed();
        Assert.SkipWhen(repo.TryGit("config", "--get", "filter.lfs.clean").Length == 0, "Git LFS is not installed.");

        // Written after the commit, so that making the repository does not spring it.
        repo.File(".gitattributes", "*.md filter=lfs\n");
        repo.Git("config", "lfs.extension.evil.clean", repo.Plant("extension"));
        repo.Git("config", "lfs.extension.evil.smudge", "cat");
        repo.Git("config", "lfs.extension.evil.priority", "0");

        await ShouldRunNothingAsync(repo, sprungByStatus: "extension");
    }

    [Fact]
    public async Task A_hook_does_not_run()
    {
        using ScratchRepository repo = Committed();
        repo.PlantHook("post-index-change");

        await ShouldRunNothingAsync(repo, sprungByStatus: "post-index-change");
    }

    /// <summary>The filter is in the worktree's own settings, which are in another folder than the shared ones.</summary>
    [Fact]
    public async Task A_filter_in_a_worktrees_own_settings_does_not_run()
    {
        using ScratchRepository repo = Committed("*.md filter=evil\n");
        string worktree = Path.Combine(repo.Outside, "tree");
        repo.Git("config", "extensions.worktreeConfig", "true");
        repo.Git("worktree", "add", "-q", worktree, "-b", "side");
        ScratchRepository.GitIn(worktree, "config", "--worktree", "filter.evil.clean", repo.Plant("clean"));

        await File.WriteAllTextAsync(Path.Combine(worktree, "a.md"), "changed\n", Cancel);

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(worktree, false, Cancel);

        repo.Ran().ShouldBeEmpty();
        snapshot.StateOf(Path.Combine(worktree, "a.md")).ShouldBe(GitFileState.Modified);
    }

    /// <summary>An empty <c>.git</c> is not a repository to Git, which would go on to the one above.</summary>
    [Fact]
    public async Task A_broken_repository_does_not_send_Git_to_the_one_above()
    {
        using ScratchRepository repo = Committed();
        repo.Git("config", "core.fsmonitor", repo.Plant("monitor", filter: false));
        Directory.CreateDirectory(repo.Full("docs/.git"));

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(repo.Full("docs"), false, Cancel);

        repo.Ran().ShouldBeEmpty();
        snapshot.Unread.ShouldBe(GitUnread.Failed);
    }

    /// <summary>The parts of a repository lying loose in the folder, beside an empty <c>.git</c>.</summary>
    [Fact]
    public async Task A_repository_lying_loose_in_the_folder_is_not_used()
    {
        using ScratchRepository repo = Committed();
        string loose = Path.Combine(repo.Outside, "loose");
        ScratchRepository.GitIn(repo.Outside, "clone", "-q", "--bare", repo.Top, loose);
        ScratchRepository.GitIn(loose, "config", "core.bare", "false");
        ScratchRepository.GitIn(loose, "config", "core.worktree", ".");
        ScratchRepository.GitIn(loose, "config", "core.fsmonitor", repo.Plant("monitor", filter: false));
        Directory.CreateDirectory(Path.Combine(loose, ".git"));

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(loose, false, Cancel);

        repo.Ran().ShouldBeEmpty();
        snapshot.Unread.ShouldBe(GitUnread.Failed);
    }

    [Theory]
    [InlineData("include.path", "//nohost.invalid/share/config")]
    [InlineData("include.path", "../more-settings")]
    [InlineData("includeIf.gitdir:**.path", "//nohost.invalid/share/config")]
    [InlineData("core.worktree", "//nohost.invalid/share")]
    [InlineData("core.excludesFile", @"\\nohost.invalid\share\ignore")]
    [InlineData("core.attributesFile", "//nohost.invalid/share/attributes")]
    public async Task Settings_that_lead_elsewhere_are_not_followed(string key, string value)
    {
        using ScratchRepository repo = Committed();

        // Written to the file directly: asked to add one of these, Git would follow it.
        int dot = key.LastIndexOf('.');
        string[] name = key[..dot].Split('.', 2);
        string section = name.Length == 1 ? $"[{name[0]}]" : $"[{name[0]} \"{name[1]}\"]";
        await File.AppendAllTextAsync(
            repo.Full(".git/config"),
            $"{section}\n\t{key[(dot + 1)..]} = \"{value.Replace(@"\", @"\\")}\"\n",
            Cancel);

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(repo.Top, false, Cancel);

        snapshot.Unread.ShouldBe(GitUnread.ReachesElsewhere);
    }

    [Fact]
    public async Task Objects_borrowed_from_the_network_are_not_followed_even_at_one_remove()
    {
        using ScratchRepository repo = Committed();
        string other = Path.Combine(repo.Outside, "other", "objects");
        Directory.CreateDirectory(Path.Combine(other, "info"));
        await File.WriteAllTextAsync(Path.Combine(other, "info", "alternates"), "//nohost.invalid/share/objects\n", Cancel);
        await File.WriteAllTextAsync(repo.Full(".git/objects/info/alternates"), other.Replace('\\', '/') + "\n", Cancel);

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(repo.Top, false, Cancel);

        snapshot.Unread.ShouldBe(GitUnread.ReachesElsewhere);
    }

    [Fact]
    public async Task A_Git_folder_on_the_network_is_not_followed()
    {
        using var temp = new TempFolder();
        temp.File("a.md", "text");
        temp.File(".git", "gitdir: //nohost.invalid/share/.git\n");

        GitSnapshot snapshot = await new GitStatusReader(GitExecutable.Find).ReadFolderAsync(temp.Path, false, Cancel);

        snapshot.Unread.ShouldBeOneOf(GitUnread.ReachesElsewhere, GitUnread.NoGit);
    }

    [Fact]
    public async Task Git_is_never_asked_to_compare_files()
    {
        var git = new GitProcess("git.exe");

        foreach (string command in (string[])["status", "diff", "add", "fetch", "commit"])
        {
            await Should.ThrowAsync<ArgumentException>(() => git.RunAsync(".", null, [command], Cancel));
        }

        // Without a file named, config reads the repository's own settings and follows them.
        await Should.ThrowAsync<ArgumentException>(() => git.RunAsync(".", null, ["config", "--list"], Cancel));
    }

    private static ScratchRepository Committed(string? attributes = null)
    {
        var repo = new ScratchRepository();
        repo.File("a.md", "one\n");
        repo.File("docs/b.md", "two\n");

        if (attributes is not null)
        {
            repo.File(".gitattributes", attributes);
        }

        repo.Commit();

        return repo;
    }

    private static async Task ShouldRunNothingAsync(ScratchRepository repo, string sprungByStatus)
    {
        // The same size as before, so the size alone cannot settle it.
        repo.File("a.md", "ONE\n");

        repo.MakeDatesUseless();
        repo.TryGit("status", "--porcelain");
        repo.Ran().ShouldBe(sprungByStatus, "the trap was never armed, so this test would prove nothing");

        repo.File("a.md", "ONE\n");
        repo.MakeDatesUseless();
        string before = repo.Everything();

        GitSnapshot folder = await new GitStatusReader().ReadFolderAsync(repo.Top, showAllFiles: true, Cancel);
        GitSnapshot file = await new GitStatusReader().ReadFileAsync(repo.Full("a.md"), Cancel);

        repo.Ran().ShouldBeEmpty();
        repo.Everything().ShouldBe(before, "something was written");

        folder.Unread.ShouldBe(GitUnread.None);
        folder.StateOf(repo.Full("a.md")).ShouldBe(GitFileState.Modified);
        file.StateOf(repo.Full("a.md")).ShouldBe(GitFileState.Modified);
    }
}
