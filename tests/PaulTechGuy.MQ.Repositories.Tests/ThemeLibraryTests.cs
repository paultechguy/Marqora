// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Themes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Repositories.Tests;

/// <summary>The user's themes folder: what is used, what is refused, and putting a theme there.</summary>
public sealed class ThemeLibraryTests : IDisposable
{
    private static readonly ThemeCatalog BuiltIn = ThemeCatalog.Load();
    private static readonly ColorTheme Ocean = BuiltIn.Find("ocean");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "marqora-themes", Guid.NewGuid().ToString("n"));
    private readonly AppPaths _paths;
    private readonly ThemeLibrary _library;
    private readonly ThemeInstaller _installer;
    private readonly ThemeDraftStore _drafts;

    public ThemeLibraryTests()
    {
        _paths = new AppPaths(_root, _root);
        _paths.EnsureCreated();
        _library = new ThemeLibrary(_paths, NullLogger<ThemeLibrary>.Instance);
        _installer = new ThemeInstaller(BuiltIn, _paths.ThemesDirectory, NullLogger.Instance);
        _drafts = new ThemeDraftStore(_paths.ThemeDraftsDirectory, NullLogger.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _drafts.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp folder is not worth failing a test run over.
        }
    }

    private string FileOf(string id) => Path.Combine(_paths.ThemesDirectory, id + ".json");

    private void Put(string id, string name, Func<ColorTheme, ColorTheme>? edit = null)
    {
        ColorTheme theme = Ocean with { Id = id, Name = name };

        File.WriteAllText(FileOf(id), ThemeWriter.Write(edit?.Invoke(theme) ?? theme));
    }

    private string[] UserIds() => [.. _library.Current.Themes.Select(theme => theme.Id).Where(_library.Current.IsUserTheme)];

    // ------------------------------------------------------------------ loading

    [Fact]
    public void A_file_that_passes_is_a_theme_among_the_rest_by_name()
    {
        Put("mine", "Lagoon");

        _library.Reload().ShouldBeTrue();

        UserIds().ShouldBe(["mine"]);
        _library.Current.Themes[0].Id.ShouldBe(ThemeCatalog.DefaultId);
        _library.Current.Themes.Skip(1).Select(theme => theme.Name).ShouldBeInOrder();
        _library.Current.Find("mine").Light.TryGet("text-color-red", out _).ShouldBeTrue();
        _library.Current.IsUserTheme("ocean").ShouldBeFalse();
        _library.Refused.ShouldBeEmpty();
    }

    [Fact]
    public void Nothing_is_raised_when_nothing_changed()
    {
        Put("mine", "Lagoon");
        _library.Reload();

        int raised = 0;
        _library.Changed += (_, _) => raised++;
        File.SetLastWriteTimeUtc(FileOf("mine"), DateTime.UtcNow);

        _library.Reload().ShouldBeFalse();
        raised.ShouldBe(0);
        _library.Revision.ShouldBe(1);
    }

    [Fact]
    public void An_edited_theme_is_a_new_revision()
    {
        Put("mine", "Lagoon");
        _library.Reload();
        Put("mine", "Lagoon", theme => theme.WithColor(PaletteMode.Light, "rule", "#123456"));

        _library.Reload().ShouldBeTrue();

        _library.Revision.ShouldBe(2);
        _library.Current.Find("mine").Light["rule"].ShouldBe("#123456");
    }

    [Fact]
    public void A_theme_that_fails_a_rule_is_refused_with_the_reason()
    {
        Put("mine", "Lagoon", theme => theme.WithColor(PaletteMode.Light, "link", "#7ab8dc"));

        _library.Reload().ShouldBeFalse();

        RefusedTheme refused = _library.Refused.ShouldHaveSingleItem();
        refused.Id.ShouldBe("mine");
        refused.KeptEarlier.ShouldBeFalse();
        refused.Findings.ShouldHaveSingleItem().Slot.ShouldBe("link");
        UserIds().ShouldBeEmpty();
    }

    [Fact]
    public void No_folder_is_no_themes() =>
        new ThemeLibrary(BuiltIn, Path.Combine(_root, "nowhere"), NullLogger.Instance).Reload().ShouldBeFalse();

    [Fact]
    public void A_built_in_theme_cannot_be_replaced_by_a_file()
    {
        Put("ocean", "Ocean", theme => theme.WithColor(PaletteMode.Light, "rule", "#123456"));
        Put("other", "Forest");

        _library.Reload().ShouldBeFalse();

        _library.Refused.Count.ShouldBe(2);
        _library.Refused.ShouldAllBe(refused => refused.Findings[0].Rule == ThemeRule.Duplicate);
        _library.Current.Find("ocean").Light["rule"].ShouldBe(Ocean.Light["rule"]);
    }

    [Fact]
    public void Of_two_files_with_one_name_the_older_is_used()
    {
        Put("b-first", "Lagoon");
        Put("a-second", "LAGOON");
        File.SetCreationTimeUtc(FileOf("b-first"), DateTime.UtcNow.AddDays(-1));

        _library.Reload();

        UserIds().ShouldBe(["b-first"]);
        _library.Refused.ShouldHaveSingleItem().Id.ShouldBe("a-second");
    }

    [Fact]
    public void Of_two_files_with_one_name_the_one_in_use_stays_whatever_their_ages()
    {
        Put("mine", "Lagoon");
        _library.Reload();
        Put("older", "Lagoon");
        File.SetCreationTimeUtc(FileOf("older"), DateTime.UtcNow.AddYears(-1));

        _library.Reload().ShouldBeFalse();

        UserIds().ShouldBe(["mine"]);
    }

    // ------------------------------------------------------------------ damaged, locked and gone

    [Fact]
    public void A_theme_damaged_while_running_keeps_its_earlier_colors()
    {
        Put("mine", "Lagoon");
        _library.Reload();
        File.WriteAllText(FileOf("mine"), "{ \"schema\": 1, ");

        _library.Reload().ShouldBeFalse();

        UserIds().ShouldBe(["mine"]);
        _library.Refused.ShouldHaveSingleItem().KeptEarlier.ShouldBeTrue();
    }

    [Fact]
    public void A_theme_locked_while_running_keeps_its_earlier_colors()
    {
        Put("mine", "Lagoon");
        _library.Reload();

        using (new FileStream(FileOf("mine"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _library.Reload().ShouldBeFalse();
            UserIds().ShouldBe(["mine"]);
        }

        _library.Reload();
        _library.Refused.ShouldBeEmpty();
    }

    [Fact]
    public void A_deleted_theme_is_gone()
    {
        Put("mine", "Lagoon");
        _library.Reload();
        File.Delete(FileOf("mine"));

        _library.Reload().ShouldBeTrue();

        UserIds().ShouldBeEmpty();
        _library.Current.Find("mine").Id.ShouldBe(ThemeCatalog.DefaultId);
    }

    [Fact]
    public async Task A_theme_saved_by_deleting_and_writing_again_never_goes()
    {
        Put("mine", "Lagoon");
        _library.Reload();
        string json = File.ReadAllText(FileOf("mine"));
        File.Delete(FileOf("mine"));

        Task<bool> reload = Task.Run(_library.Reload, Ct);
        await Task.Delay(30, Ct);
        File.WriteAllText(FileOf("mine"), json);

        (await reload).ShouldBeFalse();
        UserIds().ShouldBe(["mine"]);
    }

    // ------------------------------------------------------------------ installing

    [Fact]
    public async Task A_new_theme_is_installed_under_an_id_made_from_its_name()
    {
        ThemeInstallResult result = await _installer.InstallAsync(ThemeDraft.From(Ocean with { Name = "My Company" }), cancellationToken: Ct);

        result.Theme!.Id.ShouldBe("my-company");
        Directory.GetFiles(_paths.ThemesDirectory).ShouldBe([FileOf("my-company")]);
        _library.Reload();
        UserIds().ShouldBe(["my-company"]);
    }

    [Fact]
    public async Task A_theme_that_fails_is_not_written()
    {
        ThemeDraft draft = ThemeDraft.From(Ocean with { Name = "My Company" }).WithChosen(PaletteMode.Light, "link", "#7ab8dc");

        ThemeInstallResult result = await _installer.InstallAsync(draft, cancellationToken: Ct);

        result.Theme.ShouldBeNull();
        result.Findings.ShouldHaveSingleItem().Slot.ShouldBe("link");
        Directory.GetFiles(_paths.ThemesDirectory).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_name_already_in_use_is_refused()
    {
        (await _installer.InstallAsync(ThemeDraft.From(Ocean), cancellationToken: Ct))
            .Findings.ShouldHaveSingleItem().Message.ShouldBe("There is already a theme named \"Ocean\". Choose another name.");
    }

    [Fact]
    public async Task Replacing_a_theme_keeps_its_id_through_a_new_name()
    {
        Put("mine", "Lagoon");
        ColorTheme installed = ThemeRules.CheckFile(File.ReadAllText(FileOf("mine")), "mine").Theme!;
        ThemeDraft draft = ThemeDraft.From(installed, replaces: "mine");
        draft = draft with { Current = draft.Current with { Name = "Bay" } };

        (await _installer.InstallAsync(draft, cancellationToken: Ct)).Theme!.Id.ShouldBe("mine");

        _library.Reload();
        _library.Current.Find("mine").Name.ShouldBe("Bay");
    }

    [Fact]
    public async Task A_theme_changed_since_the_draft_began_is_not_replaced_without_being_asked()
    {
        Put("mine", "Lagoon");
        ColorTheme installed = ThemeRules.CheckFile(File.ReadAllText(FileOf("mine")), "mine").Theme!;
        ThemeDraft draft = ThemeDraft.From(installed, replaces: "mine").WithChosen(PaletteMode.Light, "rule", "#123456");
        Put("mine", "Lagoon", theme => theme.WithColor(PaletteMode.Dark, "rule", "#654321"));

        ThemeInstallResult first = await _installer.InstallAsync(draft, cancellationToken: Ct);

        first.ChangedSince.ShouldBeTrue();
        first.Theme.ShouldBeNull();
        File.ReadAllText(FileOf("mine")).ShouldContain("#654321");

        (await _installer.InstallAsync(draft, replaceChanged: true, Ct)).Theme.ShouldNotBeNull();
        File.ReadAllText(FileOf("mine")).ShouldNotContain("#654321");
    }

    // ------------------------------------------------------------------ drafts

    [Fact]
    public async Task A_draft_comes_back_as_it_was_left()
    {
        ThemeDraft draft = ThemeDraft.From(Ocean with { Name = "Café" }, replaces: "cafe")
            .WithChosen(PaletteMode.Light, "link", "#7ab8dc")
            .WithChosen(PaletteMode.Dark, "rule", "#123456");

        await _drafts.SaveAsync(draft, Ct);
        await _drafts.SaveAsync(draft, Ct);

        ThemeDraft back = _drafts.List().Drafts.ShouldHaveSingleItem();

        back.DraftId.ShouldBe(draft.DraftId);
        back.Replaces.ShouldBe("cafe");
        back.Chosen.ShouldBe(draft.Chosen, ignoreOrder: true);
        ThemeWriter.Write(back.Current).ShouldBe(ThemeWriter.Write(draft.Current));
        ThemeWriter.Write(back.Start).ShouldBe(ThemeWriter.Write(draft.Start));

        await _drafts.RemoveAsync(back);
        _drafts.List().Drafts.ShouldBeEmpty();
    }

    [Fact]
    public void A_file_that_is_no_draft_is_listed_as_one_that_could_not_be_read()
    {
        File.WriteAllText(Path.Combine(_paths.ThemeDraftsDirectory, "bad.json"), "[]");

        ThemeDraftList list = _drafts.List();

        list.Drafts.ShouldBeEmpty();
        list.Unreadable.ShouldHaveSingleItem().ShouldEndWith("bad.json");
    }

    [Fact]
    public void Resetting_a_color_forgets_that_it_was_chosen()
    {
        ThemeDraft draft = ThemeDraft.From(Ocean).WithChosen(PaletteMode.Light, "link", "#123456").WithReset(PaletteMode.Light, "link");

        draft.Chosen.ShouldBeEmpty();
        draft.Current.Light["link"].ShouldBe(Ocean.Light["link"]);
    }
}
