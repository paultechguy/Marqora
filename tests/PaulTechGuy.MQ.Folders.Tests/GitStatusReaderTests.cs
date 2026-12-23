// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

/// <summary>The marks against real repositories, and against what <c>git status</c> says of them.</summary>
public sealed class GitStatusReaderTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_kind_of_change_agrees_with_Git()
    {
        using var repo = new ScratchRepository();

        foreach (string name in (string[])["same", "edited", "staged", "both", "touched", "deleted", "café note", "[a]", "a", "removed"])
        {
            repo.File($"docs/{name}.md", $"{name}\n");
        }

        repo.File(".gitignore", "ignored.md\n");
        repo.Commit();

        repo.File("docs/edited.md", "EDITED\n");
        repo.File("docs/café note.md", "CAFÉ\n");
        repo.File("docs/a.md", "A\n");
        repo.File("docs/staged.md", "STAGED\n");
        repo.File("docs/both.md", "BOTH\n");
        repo.File("docs/added.md", "added\n");
        repo.Git("add", "docs/staged.md", "docs/both.md", "docs/added.md");
        repo.File("docs/both.md", "both again\n");
        repo.File("docs/fresh.md", "fresh\n");
        repo.File("new/deep/fresh.md", "fresh\n");
        repo.File("ignored.md", "ignored\n");
        repo.File("docs/intended.md", "intended\n");
        repo.Git("add", "-N", "docs/intended.md");
        File.SetLastWriteTimeUtc(repo.Full("docs/touched.md"), DateTime.UtcNow.AddMinutes(-5));
        File.Delete(repo.Full("docs/deleted.md"));

        GitSnapshot snapshot = await ReadAsync(repo);

        snapshot.HasMarks.ShouldBeTrue();

        // Git's own answer, with the deletion left out because it has no row.
        Dictionary<string, GitFileState> expected = repo.Git("status", "--porcelain", "-z", "-uall", "--no-renames")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l[..2].Contains('D', StringComparison.Ordinal))
            .ToDictionary(l => l[3..], l => l[0] is '?' or 'A' || l[1] == 'A' ? GitFileState.New : GitFileState.Modified);

        expected.Count.ShouldBe(9);

        foreach (string file in Directory.EnumerateFiles(repo.Top, "*.md", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(repo.Top, file).Replace('\\', '/');
            snapshot.StateOf(file).ShouldBe(expected.GetValueOrDefault(relative), relative);
        }

        snapshot.CountsOf(repo.Full("docs")).ShouldBe(new GitFolderCounts(Modified: 5, New: 3, Conflicts: 0));
        snapshot.CountsOf(repo.Full("new")).ShouldBe(new GitFolderCounts(0, 1, 0));
    }

    [Fact]
    public async Task A_merge_conflict_is_one()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "base\n");
        repo.Commit();
        repo.Git("switch", "-q", "-c", "side");
        repo.File("a.md", "one side\n");
        repo.Commit();
        repo.Git("switch", "-q", "main");
        repo.File("a.md", "the other\n");
        repo.Commit();
        repo.TryGit("merge", "side");

        (await ReadAsync(repo)).StateOf(repo.Full("a.md")).ShouldBe(GitFileState.Conflict);
    }

    [Fact]
    public async Task Before_the_first_commit_everything_is_new()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.File("b.md", "b\n");
        repo.Git("add", "a.md");

        GitSnapshot snapshot = await ReadAsync(repo);

        snapshot.StateOf(repo.Full("a.md")).ShouldBe(GitFileState.New);
        snapshot.StateOf(repo.Full("b.md")).ShouldBe(GitFileState.New);
    }

    [Fact]
    public async Task Line_endings_Git_converted_are_not_a_change()
    {
        using var repo = new ScratchRepository();
        repo.Git("config", "core.autocrlf", "true");
        repo.File("a.md", "one\r\ntwo\r\n");
        repo.Commit();
        File.SetLastWriteTimeUtc(repo.Full("a.md"), DateTime.UtcNow.AddMinutes(-5));

        (await ReadAsync(repo)).StateOf(repo.Full("a.md")).ShouldBe(GitFileState.None);
    }

    [Fact]
    public async Task A_name_changed_only_in_case_is_one_file()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.Commit();
        repo.Git("mv", "a.md", "A.md");

        (await ReadAsync(repo)).StateOf(repo.Full("A.md")).ShouldBe(GitFileState.None);
    }

    [Fact]
    public async Task A_file_taken_out_of_Git_but_kept_is_modified()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.Commit();
        repo.Git("rm", "-q", "--cached", "a.md");

        (await ReadAsync(repo)).StateOf(repo.Full("a.md")).ShouldBe(GitFileState.Modified);
    }

    [Fact]
    public async Task A_subfolder_typed_in_another_case_is_found_and_answered_in_that_case()
    {
        using var repo = new ScratchRepository();
        repo.File("Docs/a.md", "a\n");
        repo.File("Docs/b.md", "b\n");
        repo.Commit();
        repo.File("Docs/a.md", "changed\n");
        string typed = Path.Combine(repo.Top, "docs");

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(typed, false, Cancel);

        snapshot.Root.ShouldBe(typed);
        snapshot.StateOf(Path.Combine(typed, "a.md")).ShouldBe(GitFileState.Modified);
        snapshot.StateOf(Path.Combine(typed, "b.md")).ShouldBe(GitFileState.None);
    }

    [Fact]
    public async Task A_folder_reached_through_a_junction_is_read()
    {
        using var repo = new ScratchRepository();
        repo.File("docs/a.md", "a\n");
        repo.Commit();
        repo.File("docs/a.md", "changed\n");
        string junction = Path.Combine(repo.Outside, "link");
        using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", junction, repo.Full("docs") },
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!)
        {
            await made.WaitForExitAsync(Cancel);
        }

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(junction, false, Cancel);
        Directory.Delete(junction);

        snapshot.StateOf(Path.Combine(junction, "a.md")).ShouldBe(GitFileState.Modified);
    }

    [Fact]
    public async Task A_worktree_and_a_submodule_are_read()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.Commit();
        string worktree = Path.Combine(repo.Outside, "tree");
        repo.Git("worktree", "add", "-q", worktree, "-b", "side");
        await File.WriteAllTextAsync(Path.Combine(worktree, "a.md"), "changed\n", Cancel);

        using var parent = new ScratchRepository("parent");
        parent.File("p.md", "p\n");
        parent.Commit();
        parent.Git("-c", "protocol.file.allow=always", "submodule", "add", "-q", repo.Top.Replace('\\', '/'), "sub");
        parent.File("sub/a.md", "changed\n");

        (await new GitStatusReader().ReadFolderAsync(worktree, false, Cancel))
            .StateOf(Path.Combine(worktree, "a.md")).ShouldBe(GitFileState.Modified);
        (await new GitStatusReader().ReadFolderAsync(parent.Full("sub"), false, Cancel))
            .StateOf(parent.Full("sub/a.md")).ShouldBe(GitFileState.Modified);
        (await ReadAsync(parent)).StateOf(parent.Full("sub")).ShouldBe(GitFileState.None);
    }

    [Fact]
    public async Task One_file_is_asked_about_by_name_and_not_as_a_pattern()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.File("[a].md", "brackets\n");
        repo.File("notes.txt", "text\n");
        repo.Commit();
        repo.File("a.md", "changed\n");
        repo.File("notes.txt", "changed\n");
        var reader = new GitStatusReader();

        (await reader.ReadFileAsync(repo.Full("[a].md"), Cancel)).StateOf(repo.Full("[a].md")).ShouldBe(GitFileState.None);
        (await reader.ReadFileAsync(repo.Full("a.md"), Cancel)).StateOf(repo.Full("a.md")).ShouldBe(GitFileState.Modified);
        (await reader.ReadFileAsync(repo.Full("notes.txt"), Cancel)).StateOf(repo.Full("notes.txt")).ShouldBe(GitFileState.Modified);
    }

    [Fact]
    public async Task What_the_panel_never_shows_does_not_count()
    {
        using var repo = new ScratchRepository();
        repo.File("docs/.notes/x.md", "x");
        repo.File("docs/node_modules/y.md", "y");
        repo.File("docs/code.cs", "z");

        (await ReadAsync(repo)).CountsOf(repo.Full("docs")).Any.ShouldBeFalse();
        (await new GitStatusReader().ReadFolderAsync(repo.Top, showAllFiles: true, Cancel))
            .CountsOf(repo.Full("docs")).ShouldBe(new GitFolderCounts(0, 1, 0));
    }

    [Fact]
    public async Task A_folder_in_no_repository_has_nothing_to_say()
    {
        using var temp = new TempFolder();
        temp.File("a.md");

        GitSnapshot snapshot = await new GitStatusReader(() => throw new InvalidOperationException("Git is not needed here"))
            .ReadFolderAsync(temp.Path, false, Cancel);

        snapshot.HasMarks.ShouldBeFalse();
        snapshot.Unread.ShouldBe(GitUnread.None);
    }

    [Fact]
    public async Task Without_Git_a_repository_says_why()
    {
        using var temp = new TempFolder();
        temp.File(".git/HEAD", "ref: refs/heads/main\n");

        (await new GitStatusReader(() => null).ReadFolderAsync(temp.Path, false, Cancel)).Unread.ShouldBe(GitUnread.NoGit);
    }

    [Fact]
    public async Task A_Git_that_does_not_answer_is_stopped()
    {
        Assert.SkipWhen(GitExecutable.Find() is null, "Git is not installed.");
        using var temp = new TempFolder();

        GitOutput output = await new GitProcess(GitExecutable.Find()!, TimeSpan.Zero)
            .RunAsync(temp.Path, null, ["version"], Cancel);

        output.TimedOut.ShouldBeTrue();
    }

    [Fact]
    public async Task A_partial_clone_is_read_without_its_server()
    {
        using var repo = new ScratchRepository();
        repo.File("a.md", "a\n");
        repo.File("b.md", "b\n");
        repo.Commit();
        repo.Git("config", "uploadpack.allowFilter", "true");
        string clone = Path.Combine(repo.Outside, "partial");
        ScratchRepository.GitIn(
            repo.Outside, "clone", "-q", "--filter=blob:none", "file:///" + repo.Top.Replace('\\', '/'), clone);
        ScratchRepository.GitIn(clone, "config", "remote.origin.url", "file:///nowhere");
        await File.WriteAllTextAsync(Path.Combine(clone, "a.md"), "changed\n", Cancel);

        GitSnapshot snapshot = await new GitStatusReader().ReadFolderAsync(clone, false, Cancel);

        snapshot.StateOf(Path.Combine(clone, "a.md")).ShouldBe(GitFileState.Modified);
        snapshot.StateOf(Path.Combine(clone, "b.md")).ShouldBe(GitFileState.None);
    }

    private static Task<GitSnapshot> ReadAsync(ScratchRepository repo) =>
        new GitStatusReader().ReadFolderAsync(repo.Top, showAllFiles: false, Cancel);
}
