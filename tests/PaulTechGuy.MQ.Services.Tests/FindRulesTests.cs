// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Services.Tests;

/// <summary>Find All's smaller rules: where it looks, which pick counts, and what it says.</summary>
public sealed class FindRulesTests
{
    private const string Root = @"C:\notes";

    // --------------------------------------------------------------- scopes

    [Fact]
    public void The_stored_folder_scope_needs_a_folder_open()
    {
        var scopes = new FindScopes(AppSettings.Default with { FindInFolder = true, FolderRoot = null });

        scopes.Folder.ShouldBeNull();
        scopes.SetRoot(Root).ShouldBeTrue();
        scopes.Folder.ShouldBe(Root);
        scopes.SetRoot(null).ShouldBeTrue();
        scopes.Folder.ShouldBeNull();
        scopes.InFolder.ShouldBeTrue();
    }

    [Fact]
    public void A_folder_asked_for_lasts_until_something_else_is_picked_and_stores_nothing()
    {
        FindScopes scopes = In(folder: false);
        scopes.Ask(@"C:\notes\sub");

        scopes.Folder.ShouldBe(@"C:\notes\sub");
        scopes.Subfolder.ShouldBe(@"C:\notes\sub");
        scopes.InFolder.ShouldBeFalse();

        scopes.PickTabs(FindScope.ActiveDocument);
        scopes.Folder.ShouldBeNull();
        scopes.Tabs.ShouldBe(FindScope.ActiveDocument);
    }

    [Fact]
    public void Asking_for_the_panels_own_folder_is_not_a_subfolder()
    {
        FindScopes scopes = In(folder: false);
        scopes.Ask(@"C:\Notes\");

        scopes.Folder.ShouldNotBeNull();
        scopes.Subfolder.ShouldBeNull();
    }

    [Fact]
    public void A_folder_asked_for_ends_with_the_panels_folder_or_when_it_has_gone()
    {
        FindScopes changed = In(folder: false);
        changed.Ask(@"C:\notes\sub");
        changed.SetRoot(@"C:\notes").ShouldBeFalse();
        changed.Folder.ShouldNotBeNull();
        changed.SetRoot(@"C:\other");
        changed.Folder.ShouldBeNull();

        FindScopes gone = In(folder: true);
        gone.Ask(@"C:\notes\sub");
        gone.DropMissing(_ => false);
        gone.Folder.ShouldBe(Root);
    }

    [Fact]
    public void Results_are_from_another_folder_until_the_panel_goes_back()
    {
        FindScopes scopes = In(folder: true);
        string? searched = scopes.Root;
        scopes.HasLeft(searched).ShouldBeFalse();

        scopes.SetRoot(@"C:\other");
        scopes.HasLeft(searched).ShouldBeTrue();

        scopes.SetRoot(null);
        scopes.HasLeft(searched).ShouldBeTrue();

        scopes.SetRoot(@"C:\Notes");
        scopes.HasLeft(searched).ShouldBeFalse();
    }

    [Fact]
    public void Replace_all_looks_at_the_tabs_for_now_and_leaves_the_stored_scope()
    {
        FindScopes scopes = In(folder: true);
        scopes.AskTabs();

        scopes.Folder.ShouldBeNull();
        scopes.InFolder.ShouldBeTrue();

        scopes.PickRoot();
        scopes.Folder.ShouldBe(Root);
    }

    // ---------------------------------------------------------------- picks

    [Fact]
    public void A_later_pick_overtakes_an_earlier_one()
    {
        var picks = new FindPicks();
        FindPick slow = picks.Begin("a", focusEditor: false);
        FindPick next = picks.Begin("b", focusEditor: false);

        picks.IsNewest(slow).ShouldBeFalse();
        picks.IsNewest(next).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_double_click_keeps_its_keyboard_whichever_half_arrives_last(bool first, bool second)
    {
        var picks = new FindPicks();
        picks.Begin("a", first);

        picks.Begin("a", second).FocusEditor.ShouldBeTrue();
    }

    [Fact]
    public void Looking_again_after_going_there_does_not_take_the_keyboard()
    {
        var picks = new FindPicks();
        picks.Begin("a", focusEditor: true).Shown(Guid.NewGuid());

        picks.Begin("a", focusEditor: false).FocusEditor.ShouldBeFalse();
        picks.Begin("b", focusEditor: false).FocusEditor.ShouldBeFalse();
    }

    // -------------------------------------------------------------- summary

    [Theory]
    [InlineData(0, 0, "No matches.")]
    [InlineData(1, 1, "1 match in 0.md.")]
    [InlineData(7, 3, "7 matches in 3 documents.")]
    public void The_tabs_summary(int matches, int documents, string expected) =>
        FindSummary.Tabs(Results(matches, documents)).ShouldBe(expected);

    [Theory]
    [InlineData(0, 0, 0, "There are no markdown files to search in docs.")]
    [InlineData(0, 0, 1, "No matches in 1 file in docs.")]
    [InlineData(214, 31, 1412, "214 matches in 31 of 1,412 files in docs.")]
    public void The_folder_summary(int matches, int documents, int files, string expected)
    {
        using var culture = new Culture("en-US");

        FindSummary.Folder(Results(matches, documents), new FindCoverage("docs", files)).ShouldBe(expected);
    }

    [Fact]
    public void What_was_left_out_is_said()
    {
        var coverage = new FindCoverage("docs", 5, 1, 2, 3, 1, 1, IsIncomplete: true);

        FindSummary.Folder(Results(1, 1), coverage).ShouldBe(
            "1 match in 1 of 5 files in docs. 1 file could not be read. 2 folders could not be read. "
            + "3 online-only items were not searched. 1 very large file was not searched. "
            + "1 linked folder was not followed. Not every folder was searched.");
    }

    [Fact]
    public void A_search_cut_short_gives_no_total()
    {
        FindResults cut = Results(5000, 31) with { Truncated = true };

        FindSummary.Folder(cut, new FindCoverage("docs", 40)).ShouldBe(
            "The first 5000 matches in 31 files. Narrow the search to see the rest.");
        FindSummary.Tabs(cut).ShouldBe(
            "The first 5000 matches in 31 documents. Narrow the search to see the rest.");
    }

    private static FindScopes In(bool folder) =>
        new(AppSettings.Default with { FindInFolder = folder, FolderRoot = Root });

    private static FindResults Results(int matches, int documents) => new()
    {
        Query = new FindQuery { Term = "x" },
        TotalMatches = matches,
        Documents = [.. Enumerable.Range(0, documents)
            .Select(i => new FindDocumentMatches(Guid.NewGuid(), $"{i}.md", $"{i}.md", []))],
    };

    private sealed class Culture : IDisposable
    {
        private readonly System.Globalization.CultureInfo _before = System.Globalization.CultureInfo.CurrentCulture;

        public Culture(string name) =>
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(name);

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _before;
    }
}
