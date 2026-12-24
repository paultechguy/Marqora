// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>The nearest color that passes, and fixing a whole theme with it.</summary>
public sealed class ThemeSuggestionsTests
{
    private static readonly ThemeCatalog Catalog = ThemeCatalog.Load();
    private static readonly HashSet<(PaletteMode, string)> NothingChosen = [];

    /// <summary>Colors a person might try: faded, too strong, brand-bright, and the two extremes.</summary>
    private static readonly string[] Damage = ["#000000", "#ffffff", "#808080", "#0066ff", "#ffcc00", "#c8102e", "#7ab8dc", "#33aa55"];

    public static TheoryData<string> ThemeIds() => [.. Catalog.Themes.Select(theme => theme.Id)];

    private static IEnumerable<(PaletteMode Mode, ThemeSlot Slot)> Slots(ColorTheme theme) =>
        from mode in new[] { PaletteMode.Light, PaletteMode.Dark }
        from slot in ThemeSlots.RequiredFor(theme.UsesStockDiagrams)
        select (mode, slot);

    private static bool Fails(ColorTheme theme, PaletteMode mode, string slot) =>
        ThemeRules.Check(theme).Any(finding => finding.Mode == mode && finding.Slot == slot);

    /// <summary>Every failing color gets a suggestion that passes, but for a highlight with no hue to keep.</summary>
    [Theory]
    [MemberData(nameof(ThemeIds))]
    public void Every_failing_color_gets_a_suggestion_that_passes(string id)
    {
        ColorTheme theme = Catalog.Find(id);
        List<string> wrong = [];
        int suggested = 0;

        foreach ((PaletteMode mode, ThemeSlot slot) in Slots(theme))
        {
            foreach (string hex in Damage)
            {
                ColorTheme damaged = theme.WithColor(mode, slot.Id, hex);
                bool fails = !ThemeRules.Passes(slot, hex, damaged.PaletteFor(mode), mode);
                string? suggestion = ThemeSuggestions.For(damaged, mode, slot.Id);

                if (!fails || (slot.Id == "mark-fill" && Contrast.Spread(hex) < ThemeRules.HighlightSpread))
                {
                    if (suggestion is not null)
                    {
                        wrong.Add($"{mode} {slot.Id} {hex}: {suggestion} was not wanted");
                    }

                    continue;
                }

                suggested++;

                if (suggestion is null || !ThemeRules.Passes(slot, suggestion, damaged.PaletteFor(mode), mode))
                {
                    wrong.Add($"{mode} {slot.Id} {hex}: {suggestion ?? "nothing"}");
                }
            }
        }

        wrong.ShouldBeEmpty();
        suggested.ShouldBeGreaterThan(100);
    }

    [Fact]
    public void A_suggestion_keeps_the_hue_and_goes_no_further_than_it_must()
    {
        ColorTheme theme = Catalog.Find("ocean").WithColor(PaletteMode.Light, "link", "#7ab8dc");
        string suggestion = ThemeSuggestions.For(theme, PaletteMode.Light, "link")!;

        Contrast.Ratio(suggestion, "#ffffff").ShouldBeInRange(4.5, 4.6);

        OkLab from = OkLab.FromHex("#7ab8dc");
        OkLab to = OkLab.FromHex(suggestion);

        Math.Abs(Math.Atan2(from.B, from.A) - Math.Atan2(to.B, to.A)).ShouldBeLessThan(0.1);
    }

    [Fact]
    public void A_gray_highlight_has_no_suggestion() =>
        ThemeSuggestions.For(Catalog.Find("ocean").WithColor(PaletteMode.Light, "mark-fill", "#dddddd"), PaletteMode.Light, "mark-fill")
            .ShouldBeNull();

    [Theory]
    [MemberData(nameof(ThemeIds))]
    public void Fixing_a_theme_that_passes_changes_nothing(string id) =>
        ThemeSuggestions.FixAll(Catalog.Find(id), NothingChosen).Changes.ShouldBeEmpty();

    [Fact]
    public void Fix_all_moves_the_code_and_keeps_the_dark_block_it_was_given()
    {
        ColorTheme theme = Catalog.Find("ocean").WithColor(PaletteMode.Light, "code-block-fill", "#1e2a33");

        ThemeRules.Check(theme).ShouldNotBeEmpty();

        ThemeFix fix = ThemeSuggestions.FixAll(theme, new HashSet<(PaletteMode, string)> { (PaletteMode.Light, "code-block-fill") });

        fix.Remaining.ShouldBeEmpty();
        fix.Theme.Light["code-block-fill"].ShouldBe("#1e2a33");
        fix.Changes.ShouldAllBe(change => change.Mode == PaletteMode.Light && change.From != change.To);
    }

    [Fact]
    public void Fix_all_leaves_a_color_the_author_chose_and_says_it_still_fails()
    {
        ColorTheme theme = Catalog.Find("ocean")
            .WithColor(PaletteMode.Light, "table-header-fill", "#0066ff")
            .WithColor(PaletteMode.Light, "link", "#7ab8dc");

        ThemeFix fix = ThemeSuggestions.FixAll(theme, new HashSet<(PaletteMode, string)> { (PaletteMode.Light, "table-header-fill") });

        fix.Theme.Light["table-header-fill"].ShouldBe("#0066ff");
        fix.Remaining.ShouldAllBe(finding => finding.Slot == "table-header-fill");
        fix.Remaining.ShouldNotBeEmpty();
        fix.Changes.ShouldContain(change => change.Slot == "link");
        Fails(fix.Theme, PaletteMode.Light, "link").ShouldBeFalse();
        ThemeSuggestions.For(fix.Theme, PaletteMode.Light, "table-header-fill").ShouldNotBeNull();
    }

    /// <summary>The changes are what an Undo puts back, so they have to account for every difference.</summary>
    [Fact]
    public void The_changes_put_back_give_the_theme_there_was()
    {
        ColorTheme theme = Catalog.Find("forest");

        foreach ((PaletteMode mode, ThemeSlot slot) in Slots(theme).Where(entry => entry.Slot.Contrast is not null))
        {
            theme = theme.WithColor(mode, slot.Id, "#8899aa");
        }

        ThemeFix fix = ThemeSuggestions.FixAll(theme, NothingChosen);
        ColorTheme undone = fix.Changes.Aggregate(fix.Theme, (current, change) => current.WithColor(change.Mode, change.Slot, change.From));

        fix.Changes.ShouldNotBeEmpty();
        ThemeWriter.Write(undone).ShouldBe(ThemeWriter.Write(theme));
    }
}
