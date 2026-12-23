// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

/// <summary>The parts of the Git marks that need no repository: reading lists, totals and wording.</summary>
public sealed class GitListParserTests
{
    [Fact]
    public void The_index_gives_each_file_its_own_date_and_size()
    {
        const string output =
            "100644 aaa 0\tone.md\0  ctime: 5:0\n  mtime: 1000:123456700\n  dev: 0\tino: 0\n  uid: 0\tgid: 0\n  size: 6\tflags: 0\n"
            + "100644 bbb 2\ttwo words.md\0  ctime: 5:0\n  mtime: 2000:0\n  dev: 0\tino: 0\n  uid: 0\tgid: 0\n  size: 7\tflags: 0\n";

        IReadOnlyList<GitIndexEntry> entries = GitListParser.Index(output);

        entries.ShouldBe(
        [
            new GitIndexEntry("one.md", "100644", "aaa", 0, DateTime.UnixEpoch.AddTicks((1000 * TimeSpan.TicksPerSecond) + 1_234_567), 6),
            new GitIndexEntry("two words.md", "100644", "bbb", 2, DateTime.UnixEpoch.AddSeconds(2000), 7),
        ]);
    }

    /// <summary>Git does not promise the form of these details. Losing them only means hashing the file.</summary>
    [Fact]
    public void Details_in_another_form_are_passed_over()
    {
        IReadOnlyList<GitIndexEntry> entries = GitListParser.Index(
            "100644 aaa 0\tone.md\0  modified at noon\n  size: large\n100644 bbb 0\ttwo.md\0");

        entries.Select(e => (e.Path, e.ModifiedUtc, e.Size)).ShouldBe([("one.md", null, null), ("two.md", null, null)]);
    }

    [Fact]
    public void The_last_commit_gives_paths_and_ids() =>
        GitListParser.Commit("100644 blob aaa\tdocs/caf\u00e9.md\0" + "120000 blob bbb\tlink\0").ShouldBe(
        [
            new GitTreeEntry("docs/caf\u00e9.md", "100644", "aaa"),
            new GitTreeEntry("link", "120000", "bbb"),
        ]);

    [Fact]
    public void A_repository_inside_is_not_a_new_file() =>
        GitListParser.Untracked("a.md\0nested/\0").ShouldBe(["a.md"]);

    [Fact]
    public void Contents_are_named_as_Git_names_them() =>
        GitComparer.GitHash("hello\n"u8).ShouldBe("ce013625030ba8dba906f756967f9e9ca394464a");

    [Fact]
    public void A_folder_counts_everything_below_it_and_the_root_has_no_row_to_count_for()
    {
        var snapshot = new GitSnapshot(@"C:\repo", new Dictionary<string, GitFileState>
        {
            ["docs/a.md"] = GitFileState.Modified,
            ["docs/deep/b.md"] = GitFileState.New,
            ["c.md"] = GitFileState.Conflict,
        });

        snapshot.CountsOf(@"C:\repo\docs").ShouldBe(new GitFolderCounts(1, 1, 0));
        snapshot.CountsOf(@"c:\REPO\docs\deep\").ShouldBe(new GitFolderCounts(0, 1, 0));
        snapshot.CountsOf(@"C:\repo").Any.ShouldBeFalse();
    }

    [Fact]
    public void A_renamed_folder_takes_its_marks_along()
    {
        GitSnapshot snapshot = new GitSnapshot(
            @"C:\repo", new Dictionary<string, GitFileState> { ["docs/a.md"] = GitFileState.Modified })
            .Renamed(@"C:\repo\docs", @"C:\repo\guide");

        snapshot.StateOf(@"C:\repo\guide\a.md").ShouldBe(GitFileState.Modified);
        snapshot.StateOf(@"C:\repo\docs\a.md").ShouldBe(GitFileState.None);
        snapshot.CountsOf(@"C:\repo\guide").Modified.ShouldBe(1);
    }

    [Fact]
    public void A_folder_says_what_is_inside_worst_first()
    {
        GitWording.Describe(new GitFolderCounts(2, 1, 1)).ShouldBe("Changes inside: 1 conflict, 2 modified, 1 new");
        GitWording.Describe(default(GitFolderCounts)).ShouldBeNull();
    }

    [Theory]
    [InlineData("//server/share", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\/server/share", true)]
    [InlineData("\"//server/share\"", true)]
    [InlineData("../sub", false)]
    [InlineData("C:/repo", false)]
    public void A_network_path_is_known_however_it_is_written(string path, bool network) =>
        GitRepository.IsNetworkPath(path).ShouldBe(network);

    [Fact]
    public void Git_is_only_taken_from_a_full_path()
    {
        using var temp = new TempFolder();
        temp.File("bin/git.exe");

        GitExecutable.Find(@".;bin;" + temp.Full("bin"), []).ShouldBe(temp.Full(@"bin\git.exe"));
        GitExecutable.Find(@".;bin", []).ShouldBeNull();
    }
}
