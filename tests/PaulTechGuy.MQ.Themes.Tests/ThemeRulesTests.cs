// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>
/// The rules a theme passes before it is used. Each test takes Ocean, which passes them all,
/// and spoils one thing.
/// </summary>
public sealed class ThemeRulesTests
{
    private static string Ocean(Action<JsonObject>? edit = null)
    {
        JsonObject theme = JsonNode.Parse(ThemeCatalog.EmbeddedSources().Single(s => s.Id == "ocean").Json)!.AsObject();

        edit?.Invoke(theme);

        return theme.ToJsonString();
    }

    private static ThemeFinding Only(Action<JsonObject> edit)
    {
        ThemeCheck check = ThemeRules.CheckFile(Ocean(edit), "ocean");

        check.Passed.ShouldBeFalse();

        return check.Findings.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(PaletteMode.Light)]
    [InlineData(PaletteMode.Dark)]
    public void The_neutrals_are_the_ones_the_stylesheet_draws(PaletteMode mode)
    {
        (string page, string bodyText) = Repository.Neutrals(mode);

        ThemeNeutrals.Page(mode).ShouldBe(page);
        ThemeNeutrals.BodyText(mode).ShouldBe(bodyText);
    }

    [Fact]
    public void Faint_text_says_what_it_reached_and_which_way_to_go()
    {
        ThemeFinding finding = Only(t => t["light"]!["link"] = "#7ab8dc");

        finding.Rule.ShouldBe(ThemeRule.Contrast);
        finding.Mode.ShouldBe(PaletteMode.Light);
        finding.Slot.ShouldBe("link");
        finding.Ratio!.Value.ShouldBeLessThan(4.5);
        finding.Needed.ShouldBe(4.5);
        finding.Message.ShouldBe("Link text (Light) is too faint: 2.1:1 against the page, and it needs 4.5:1. Choose a darker color.");
    }

    [Fact]
    public void Faint_text_on_a_dark_page_is_told_to_go_lighter() =>
        Only(t => t["dark"]!["link"] = "#2a4a5c").Message.ShouldEndWith("Choose a lighter color.");

    /// <summary>From either end, the way to go is the one that can get there.</summary>
    [Theory]
    [InlineData("light", "#010101")]
    [InlineData("light", "#fefefe")]
    [InlineData("dark", "#010101")]
    [InlineData("dark", "#fefefe")]
    public void No_message_points_at_a_dead_end(string mode, string hex)
    {
        foreach (ThemeSlot slot in ThemeSlots.RequiredFor(stockDiagrams: false))
        {
            ThemeCheck check = ThemeRules.CheckFile(Ocean(t => t[mode]![slot.Id] = hex), "ocean");

            foreach (ThemeFinding finding in check.Findings.Where(f => f.Slot == slot.Id && f.Rule == ThemeRule.Contrast))
            {
                finding.Message.ShouldEndWith(hex == "#010101" ? "Choose a lighter color." : "Choose a darker color.", customMessage: slot.Id);
            }
        }
    }

    [Fact]
    public void A_strong_background_is_reported_once_for_the_color_that_reads_worst_on_it()
    {
        ThemeCheck check = ThemeRules.CheckFile(Ocean(t => t["light"]!["table-header-fill"] = "#0066ff"), "ocean");
        ThemeFinding finding = check.Findings.Where(f => f.Slot == "table-header-fill").ShouldHaveSingleItem();

        finding.Ratio!.Value.ShouldBe(1.31, tolerance: 0.01);
        finding.Message.ShouldStartWith("Table header background (Light) makes text on it hard to read: ");
        finding.Message.ShouldEndWith("Choose a lighter color.");
    }

    [Fact]
    public void Diagram_text_answers_to_the_page_as_well_as_to_its_node() =>
        Only(t =>
        {
            t["light"]!["diagram-primary"] = "#103040";
            t["light"]!["diagram-primary-text"] = "#e8f0f4";
        }).Message.ShouldStartWith("Diagram text (Light) is too faint: 1.1:1 against the page");

    [Theory]
    [InlineData("#000000", "light", "Level 1 heading text (Light) is pure black. Themes can't use pure black or pure white for text. Choose a slightly lighter color, such as #1a1a1a.")]
    [InlineData("#FFFFFF", "dark", "Level 1 heading text (Dark) is pure white. Themes can't use pure black or pure white for text. Choose a slightly darker color, such as #f0f0f0.")]
    public void Pure_black_or_white_text_is_refused_with_an_example_that_passes(string hex, string mode, string message)
    {
        ThemeFinding finding = Only(t => t[mode]!["heading-1"] = hex);

        finding.Rule.ShouldBe(ThemeRule.BlackOrWhite);
        finding.Message.ShouldBe(message);
    }

    [Fact]
    public void A_background_may_be_pure_white() =>
        ThemeRules.CheckFile(Ocean(t => t["light"]!["quote-fill"] = "#ffffff"), "ocean").Passed.ShouldBeTrue();

    [Fact]
    public void A_gray_highlight_is_refused()
    {
        ThemeFinding finding = Only(t => t["light"]!["mark-fill"] = "#dddddd");

        finding.Rule.ShouldBe(ThemeRule.GrayHighlight);
        finding.Message.ShouldBe("Highlight (Light) is gray. A highlight needs a visible color so that it stands out from the page. Choose one with more color, such as a yellow or a blue.");
    }

    [Fact]
    public void A_missing_color_is_reported_once()
    {
        ThemeFinding finding = Only(t => t["dark"]!.AsObject().Remove("rule"));

        finding.Rule.ShouldBe(ThemeRule.Missing);
        finding.Message.ShouldBe("Horizontal rule (Dark) is missing. Choose a color for it.");
    }

    [Fact]
    public void A_color_that_is_not_hex_is_not_also_missing() =>
        Only(t => t["light"]!["rule"] = "teal").Message.ShouldContain("which is not #rrggbb");

    [Fact]
    public void A_color_written_twice_is_refused()
    {
        string json = Ocean().Replace("\"rule\":", "\"rule\":\"#123456\",\"rule\":", StringComparison.Ordinal);

        ThemeRules.CheckFile(json, "ocean").Findings
            .Select(f => f.Message).ShouldBe(["\"rule\" is there more than once.", "\"rule\" is there more than once."]);
    }

    [Fact]
    public void A_file_that_is_far_too_large_is_not_read() =>
        ThemeRules.CheckFile(new string(' ', ThemeRules.MaxBytes + 1), "ocean").Findings.ShouldHaveSingleItem().Message.ShouldContain("too large");

    [Theory]
    [InlineData("\"name\":\"Ocean\"")]
    [InlineData("\"rule\":")]
    public void Text_that_is_half_a_character_is_refused_rather_than_thrown(string part)
    {
        string broken = part.StartsWith("\"name", StringComparison.Ordinal) ? "\"name\":\"\\ud800\"" : "\"\\ud800\":";

        ThemeCheck check = ThemeRules.CheckFile(Ocean().Replace(part, broken, StringComparison.Ordinal), "ocean");

        check.Passed.ShouldBeFalse();
        check.Findings.ShouldNotBeEmpty();
    }

    // ------------------------------------------------------------------ newer and older files

    [Fact]
    public void A_color_nobody_has_heard_of_is_a_typo_in_a_file_of_this_revision() =>
        Only(t => t["light"]!["heading-7"] = "#123456").Rule.ShouldBe(ThemeRule.Color);

    [Fact]
    public void A_color_nobody_has_heard_of_is_let_pass_in_a_newer_file() =>
        ThemeRules.CheckFile(
            Ocean(t =>
            {
                t["slots"] = ThemeSlots.Revision + 1;
                t["light"]!["heading-7"] = "#123456";
            }),
            "ocean").Passed.ShouldBeTrue();

    [Fact]
    public void A_revision_that_is_no_number_is_refused() =>
        Only(t => t["slots"] = "two").Message.ShouldContain("whole number");

    // ------------------------------------------------------------------ id, name, description

    [Fact]
    public void The_id_must_match_the_file_name_only_where_the_file_name_means_something()
    {
        ThemeRules.CheckFile(Ocean(), "lake").Findings.ShouldHaveSingleItem().Message.ShouldContain("must match the file name");
        ThemeRules.CheckFile(Ocean()).Passed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("name", "  ")]
    [InlineData("name", "A name far too long to be shown in any menu")]
    [InlineData("name", "Oce\u200Ban")]
    [InlineData("name", "Oce\nan")]
    [InlineData("description", "")]
    public void A_name_or_description_nobody_could_use_is_refused(string property, string value) =>
        ThemeRules.CheckFile(Ocean(t => t[property] = value), "ocean").Passed.ShouldBeFalse();

    [Fact]
    public void Extra_spaces_in_a_name_are_dropped() =>
        ThemeRules.CheckFile(Ocean(t => t["name"] = "  My   Company "), "ocean").Theme!.Name.ShouldBe("My Company");

    [Theory]
    [InlineData("ocean", true)]
    [InlineData("my-company-2", true)]
    [InlineData("Ocean", false)]
    [InlineData("my--company", false)]
    [InlineData("-ocean", false)]
    [InlineData("../ocean", false)]
    [InlineData("ocean\n", false)]
    [InlineData("con", false)]
    [InlineData("lpt1", false)]
    [InlineData("", false)]
    public void An_id_is_something_a_file_can_be_named(string id, bool usable) =>
        ThemeNames.IsId(id).ShouldBe(usable);

    [Theory]
    [InlineData("My Company", "my-company")]
    [InlineData("Café  Crème!", "cafe-creme")]
    [InlineData("日本", "theme")]
    [InlineData("Con", "con-theme")]
    [InlineData("Ocean", "ocean-2")]
    public void A_name_becomes_an_id(string name, string id)
    {
        ThemeNames.IdFor(name, taken => taken == "ocean").ShouldBe(id);
        ThemeNames.IsId(id).ShouldBeTrue();
    }

    [Fact]
    public void A_long_name_that_is_taken_still_makes_an_id_that_fits()
    {
        string name = new('a', 90);
        string first = ThemeNames.IdFor(name, _ => false);
        string second = ThemeNames.IdFor(name, id => id == first);

        second.ShouldNotBe(first);
        ThemeNames.IsId(second).ShouldBeTrue();
    }

    [Theory]
    [InlineData("OCEAN", "mine", true)]
    [InlineData("Mine", "ocean", true)]
    [InlineData("Mine", "mine", false)]
    public void Another_themes_name_or_id_is_refused_whatever_its_case(string name, string id, bool duplicate)
    {
        ColorTheme ocean = ThemeCatalog.Load().Find("ocean");

        ThemeRules.CheckAgainst(ocean with { Id = id, Name = name }, [ocean]).Any().ShouldBe(duplicate);
    }

    // ------------------------------------------------------------------ writing

    [Fact]
    public void A_theme_written_out_reads_back_the_same()
    {
        foreach (ColorTheme theme in ThemeCatalog.Load().Themes)
        {
            ColorTheme written = theme with { Name = "Café 日本 \"quoted\"" };
            string json = ThemeWriter.Write(written);
            ThemeCheck check = ThemeRules.CheckFile(json, theme.Id);

            check.Findings.ShouldBeEmpty();
            check.Theme!.Name.ShouldBe(written.Name);
            check.Theme.UsesStockDiagrams.ShouldBe(theme.UsesStockDiagrams);
            check.Theme.Light.Colors.ShouldBe(theme.Light.Colors, ignoreOrder: true);
            check.Theme.Dark.Colors.ShouldBe(theme.Dark.Colors, ignoreOrder: true);
            json.ShouldContain("日本");
        }
    }

    [Fact]
    public void Changing_one_color_changes_one_line()
    {
        ColorTheme ocean = ThemeCatalog.Load().Find("ocean");
        string[] before = ThemeWriter.Write(ocean).Split('\n');
        string[] after = ThemeWriter.Write(ocean.WithColor(PaletteMode.Dark, "link", "#99ccee")).Split('\n');

        before.Zip(after).Count(lines => lines.First != lines.Second).ShouldBe(1);
        after.Length.ShouldBe(before.Length);
    }

    /// <summary>
    /// The slot list, frozen at its revision. A theme a user has made names these and no others,
    /// so changing the list without raising the revision breaks that theme with no way to tell.
    /// </summary>
    [Fact]
    public void The_slot_list_belongs_to_its_revision()
    {
        ThemeSlots.Revision.ShouldBe(1);
        ThemeSlots.RequiredFor(stockDiagrams: false).Count().ShouldBe(68, "A slot was added or removed: see ThemeSlots.Revision.");
        ThemeSlots.RequiredFor(stockDiagrams: true).Count().ShouldBe(60, "A slot was added or removed: see ThemeSlots.Revision.");
    }
}
