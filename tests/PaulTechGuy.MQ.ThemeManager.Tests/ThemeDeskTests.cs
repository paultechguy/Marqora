// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.ThemeManager.Tests;

/// <summary>What the manager's commands do, over real folders.</summary>
public sealed class ThemeDeskTests : IDisposable
{
    private static readonly ThemeCatalog BuiltIn = ThemeCatalog.Load();
    private static readonly ColorTheme Ocean = BuiltIn.Find("ocean");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "marqora-theme-manager", Guid.NewGuid().ToString("n"));
    private readonly AppPaths _paths;
    private readonly ThemeDraftStore _store;
    private readonly ThemeDesk _desk;

    public ThemeDeskTests()
    {
        _paths = new AppPaths(_root, _root);
        _paths.EnsureCreated();
        _store = new ThemeDraftStore(_paths.ThemeDraftsDirectory, NullLogger.Instance);
        _desk = NewDesk();
        _desk.Refresh();
    }

    public void Dispose()
    {
        _desk.Dispose();
        _store.Dispose();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp folder is not worth failing a test run over.
        }
    }

    private ThemeDesk NewDesk() => new(
        BuiltIn,
        new ThemeLibrary(BuiltIn, _paths.ThemesDirectory, NullLogger.Instance),
        _store,
        new ThemeInstaller(BuiltIn, _paths.ThemesDirectory, NullLogger.Instance));

    private string FileOf(string id) => Path.Combine(_paths.ThemesDirectory, id + ".json");

    private ThemeEntry Entry(ThemeEntryKind kind, string name) => _desk.Entries.Single(entry => entry.Kind == kind && entry.Name == name);

    private ThemeEntry[] Of(ThemeEntryKind kind) => [.. _desk.Entries.Where(entry => entry.Kind == kind)];

    private async Task<ThemeEntry> InstalledAsync(string name = "My Company")
    {
        ThemeDraft draft = await _desk.NewFromAsync(Ocean, name, "Ours.");
        (await _desk.InstallAsync(draft)).Theme.ShouldNotBeNull();

        return Entry(ThemeEntryKind.Yours, name);
    }

    [Fact]
    public async Task A_new_theme_goes_from_draft_to_installed()
    {
        ThemeDraft draft = await _desk.NewFromAsync(Ocean, "  My   Company ", "Ours.");

        Entry(ThemeEntryKind.Draft, "My Company").Note.ShouldBe("Ready to install");
        File.Exists(FileOf("my-company")).ShouldBeFalse();

        (await _desk.InstallAsync(draft)).Theme!.Id.ShouldBe("my-company");

        Of(ThemeEntryKind.Draft).ShouldBeEmpty();
        Entry(ThemeEntryKind.Yours, "My Company").Problems.ShouldBeEmpty();
        ThemeRules.CheckFile(File.ReadAllText(FileOf("my-company")), "my-company").Passed.ShouldBeTrue();
    }

    [Fact]
    public async Task Editing_leaves_the_installed_theme_alone_until_the_draft_is_installed()
    {
        ThemeEntry installed = await InstalledAsync();
        string before = File.ReadAllText(installed.Path!);

        ThemeDraft draft = await _desk.EditAsync(installed);
        draft = await _desk.ChangeAsync(draft.WithChosen(PaletteMode.Light, "link", "#0b5cad"));

        File.ReadAllText(installed.Path!).ShouldBe(before);
        (await _desk.EditAsync(installed)).DraftId.ShouldBe(draft.DraftId, "one draft for a theme, however often Edit is chosen");

        (await _desk.InstallAsync(draft)).Theme!.Light["link"].ShouldBe("#0b5cad");
        Of(ThemeEntryKind.Yours).Length.ShouldBe(1);
    }

    [Fact]
    public async Task A_draft_with_a_failing_color_is_counted_and_not_installed()
    {
        ThemeDraft draft = await _desk.NewFromAsync(Ocean, "Faint", "Too faint.");
        draft = await _desk.ChangeAsync(draft.WithChosen(PaletteMode.Light, "link", "#dddddd"));

        ThemeEntry entry = Entry(ThemeEntryKind.Draft, "Faint");

        entry.Note.ShouldBe("1 thing to fix");
        ColorRow.Failing(entry.Problems, PaletteMode.Light).ShouldBe(1);
        ColorRow.Failing(entry.Problems, PaletteMode.Dark).ShouldBe(0);
        ColorRow.For(draft.Current, PaletteMode.Light, entry.Problems).Single(row => row.Slot.Id == "link").Result.ShouldBe("1.3:1, needs 4.5:1");

        ThemeInstallResult result = await _desk.InstallAsync(draft);

        result.Theme.ShouldBeNull();
        result.Findings.ShouldNotBeEmpty();
        File.Exists(FileOf("faint")).ShouldBeFalse();
        Of(ThemeEntryKind.Draft).Length.ShouldBe(1);
    }

    [Fact]
    public async Task Renaming_an_installed_theme_drafts_it_and_keeps_its_id()
    {
        ThemeDraft draft = await _desk.RenameAsync(await InstalledAsync(), "Head Office", "Renamed.");

        (await _desk.InstallAsync(draft)).Theme!.Id.ShouldBe("my-company");

        Of(ThemeEntryKind.Yours).Single().Name.ShouldBe("Head Office");
    }

    [Theory]
    [InlineData("Ocean", "already a theme named")]
    [InlineData("my company", "already a theme named")]
    [InlineData("   ", "needs a name")]
    public async Task A_name_is_checked_before_anything_is_made(string name, string expected)
    {
        await InstalledAsync();

        _desk.CheckText(name, "Something.", null).ShouldContain(finding => finding.Message.Contains(expected, StringComparison.Ordinal));
        _desk.CheckText("My Company", "Something.", "my-company").ShouldBeEmpty("a theme does not clash with itself");
    }

    [Fact]
    public async Task An_import_knows_the_installed_theme_it_updates()
    {
        await InstalledAsync();

        string file = Path.Combine(_root, "from-a-colleague.json");
        await ThemeDesk.ExportAsync(Entry(ThemeEntryKind.Yours, "My Company").Theme!.WithColor(PaletteMode.Dark, "link", "#9fd0ff"), file);

        ThemeImport import = await _desk.ReadImportAsync(file);
        import.Installed!.Id.ShouldBe("my-company");

        ThemeDraft asNew = await _desk.ImportAsNewAsync(import.Theme!);
        asNew.Current.Name.ShouldBe("My Company 2");
        asNew.Current.Id.ShouldBe("my-company-2");

        ThemeDraft update = await _desk.ImportAsUpdateAsync(import.Theme!, import.Installed);
        (await _desk.InstallAsync(update)).Theme!.Dark["link"].ShouldBe("#9fd0ff");

        await _desk.EditAsync(Entry(ThemeEntryKind.Yours, "My Company"));
        await Should.ThrowAsync<InvalidOperationException>(() => _desk.ImportAsUpdateAsync(import.Theme!, import.Installed));
    }

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("""{ "schema": 9, "id": "x", "name": "X", "light": {}, "dark": {} }""", "schema")]
    public async Task A_file_that_is_no_theme_is_refused_with_the_reason(string content, string expected)
    {
        string file = Path.Combine(_root, "bad.json");
        File.WriteAllText(file, content);

        ThemeImport import = await _desk.ReadImportAsync(file);

        import.Theme.ShouldBeNull();
        import.Problems.ShouldContain(finding => finding.Message.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_import_with_a_color_missing_can_be_finished_in_the_manager()
    {
        string file = Path.Combine(_root, "partial.json");
        File.WriteAllText(file, ThemeWriter.Write(Ocean with { Id = "partial", Name = "Partial" }).Replace("\"link\":", "\"link\": \"blue\", \"ignored\":", StringComparison.Ordinal));

        (await _desk.ReadImportAsync(file)).Theme.ShouldBeNull("it names a color Marqora does not have");

        string[] lines = File.ReadAllLines(file);
        File.WriteAllLines(file, lines.Where(line => !line.Contains("ignored", StringComparison.Ordinal)));

        ThemeDraft draft = await _desk.ImportAsNewAsync((await _desk.ReadImportAsync(file)).Theme!);
        IReadOnlyList<ColorRow> rows = ColorRow.For(draft.Current, PaletteMode.Light, _desk.Check(draft));

        rows.Single(row => row.Slot.Id == "link").Result.ShouldBe("No color");

        draft = draft.WithChosen(PaletteMode.Light, "link", "#0b5cad").WithChosen(PaletteMode.Dark, "link", "#9fd0ff");
        (await _desk.InstallAsync(await _desk.ChangeAsync(draft))).Theme.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_damaged_file_is_listed_by_its_file_name()
    {
        File.WriteAllText(FileOf("broken"), "not json");
        File.WriteAllText(Path.Combine(_paths.ThemeDraftsDirectory, "old.json"), "{}");

        await Task.Run(_desk.Refresh, TestContext.Current.CancellationToken);

        Entry(ThemeEntryKind.Yours, "broken.json").Note.ShouldBe("Can't be opened");
        Entry(ThemeEntryKind.Draft, "old.json").CanEdit.ShouldBeFalse();
    }

    [Fact]
    public async Task Changes_made_faster_than_the_disk_end_with_the_last_one()
    {
        ThemeDraft draft = await _desk.NewFromAsync(Ocean, "Dragged", "A drag in the picker.");
        List<Task> writes = [];

        for (int step = 0; step < 60; step++)
        {
            draft = draft.WithChosen(PaletteMode.Light, "link", $"#0b{step:x2}ad");
            writes.Add(_desk.ChangeAsync(draft));
        }

        await Task.WhenAll(writes);

        using ThemeDesk later = NewDesk();
        later.Refresh();

        later.Entries.Single(entry => entry.Kind == ThemeEntryKind.Draft).Theme!.Light["link"].ShouldBe("#0b3bad");
    }

    [Fact]
    public async Task Deleting_goes_through_the_recycle_bin_and_never_for_a_built_in_theme()
    {
        var bin = new Bin();

        (await _desk.DeleteAsync(await InstalledAsync(), bin)).ShouldBeNull();

        bin.Deleted.ShouldBe([FileOf("my-company")]);
        Of(ThemeEntryKind.Yours).ShouldBeEmpty();
        await Should.ThrowAsync<InvalidOperationException>(() => _desk.DeleteAsync(Entry(ThemeEntryKind.BuiltIn, "Ocean"), bin));
    }

    [Theory]
    [InlineData("#0B5CAD", "#0b5cad")]
    [InlineData(" 0b5cad ", "#0b5cad")]
    [InlineData("#abc", "#aabbcc")]
    [InlineData("#0b5cad80", null)]
    [InlineData("blue", null)]
    [InlineData("", null)]
    public void A_typed_color_is_read_forgivingly(string text, string? hex) => ColorRow.ReadHex(text).ShouldBe(hex);

    [Theory]
    [InlineData("link", "link,link-underline")]
    [InlineData("  LINK ", "link,link-underline")]
    [InlineData("nothing like this", "")]
    public void The_filter_finds_colors_by_name(string filter, string slots)
    {
        ColorTheme ocean = BuiltIn.Find("ocean");

        string.Join(',', ColorRow.For(ocean, PaletteMode.Light, []).Where(row => row.Matches(filter)).Select(row => row.Slot.Id)).ShouldBe(slots);
    }

    [Fact]
    public void The_filter_finds_a_whole_group_by_its_heading()
    {
        ColorTheme ocean = BuiltIn.Find("ocean");
        ColorRow[] rows = [.. ColorRow.For(ocean, PaletteMode.Light, [])];

        rows.Where(row => row.Slot.Group == ThemeSlots.DiagramsGroup).ShouldAllBe(row => row.Matches("diagrams"));
        rows.ShouldAllBe(row => row.Matches(string.Empty));
    }

    private sealed class Bin : IRecycleBin
    {
        public List<string> Deleted { get; } = [];

        public RecycleForecast Forecast(string path) => new(true, 1, 0);

        public Task<RecycleResult> RecycleAsync(string path, CancellationToken cancellationToken = default)
        {
            Deleted.Add(path);
            File.Delete(path);

            return Task.FromResult(new RecycleResult(true, false, null));
        }
    }
}
