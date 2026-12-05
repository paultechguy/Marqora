// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>
/// Reading a theme file, and the catalog's forgiveness for one that is not quite right. Each
/// test starts from a copy of Default and spoils one thing.
/// </summary>
public sealed class ThemeReaderTests
{
    private static string DefaultJson() =>
        ThemeCatalog.EmbeddedSources().Single(s => s.Id == ThemeCatalog.DefaultId).Json;

    /// <summary>Default, re-identified as a theme of its own with its own diagram colors, then edited.</summary>
    private static string Variant(string id, Action<JsonObject>? edit = null)
    {
        JsonObject theme = JsonNode.Parse(DefaultJson())!.AsObject();

        theme["id"] = id;
        theme["name"] = id;
        theme.Remove("diagrams");

        foreach (string mode in new[] { "light", "dark" })
        {
            JsonObject palette = theme[mode]!.AsObject();

            foreach (ThemeSlot slot in ThemeSlots.All.Where(s => s.Group == ThemeSlots.DiagramsGroup))
            {
                palette[slot.Id] = "#123456";
            }
        }

        edit?.Invoke(theme);

        return theme.ToJsonString();
    }

    private static ThemeReadResult Read(string json, string id = "probe") => ThemeReader.Read(json, id);

    [Fact]
    public void A_complete_theme_reads_cleanly() =>
        Read(Variant("probe")).Problems.ShouldBeEmpty();

    [Fact]
    public void Capitals_are_accepted_and_kept_lowercase()
    {
        ThemeReadResult result = Read(Variant("probe", t => t["light"]!["link"] = "#2F7680"));

        result.Problems.ShouldBeEmpty();
        result.Theme!.Light["link"].ShouldBe("#2f7680");
    }

    [Fact]
    public void A_missing_slot_is_reported_and_the_theme_is_still_built()
    {
        ThemeReadResult result = Read(Variant("probe", t => t["dark"]!.AsObject().Remove("rule")));

        result.Problems.ShouldHaveSingleItem().ShouldContain("probe.dark: \"rule\" is missing");
        result.Theme.ShouldNotBeNull();
    }

    [Fact]
    public void A_slot_nobody_has_heard_of_is_reported() =>
        Read(Variant("probe", t => t["light"]!["heading-7"] = "#000000"))
            .Problems.ShouldHaveSingleItem().ShouldContain("\"heading-7\" is not a slot");

    [Theory]
    [InlineData("#abc")]
    [InlineData("rgba(0, 0, 0, 0.5)")]
    [InlineData("#12345g")]
    [InlineData("teal")]
    public void A_color_that_is_not_six_hex_digits_is_reported(string value) =>
        Read(Variant("probe", t => t["light"]!["link"] = value))
            .Problems.ShouldContain(p => p.Contains("which is not #rrggbb", StringComparison.Ordinal));

    [Fact]
    public void An_id_that_disagrees_with_the_file_name_is_reported() =>
        Read(Variant("other"), id: "probe")
            .Problems.ShouldHaveSingleItem().ShouldContain("must match the file name");

    [Fact]
    public void A_file_that_is_not_json_is_no_theme()
    {
        ThemeReadResult result = Read("{ \"id\": ");

        result.Theme.ShouldBeNull();
        result.Problems.ShouldHaveSingleItem().ShouldContain("not valid JSON");
    }

    [Fact]
    public void A_file_without_a_name_is_no_theme() =>
        Read(Variant("probe", t => t.Remove("name"))).Theme.ShouldBeNull();

    [Fact]
    public void A_stock_diagram_theme_that_also_names_diagram_colors_is_reported() =>
        Read(Variant("probe", t => t["diagrams"] = "stock"))
            .Problems.ShouldContain(p => p.Contains("keeps stock diagrams", StringComparison.Ordinal));

    /// <summary>
    /// A theme may not restate a shared document color: red has to be the same red in every
    /// theme, so the value lives in text-colors.json alone.
    /// </summary>
    [Fact]
    public void A_theme_naming_a_shared_color_is_reported_and_the_color_is_not_taken()
    {
        ThemeReadResult result = Read(Variant("probe", t => t["light"]!["text-color-red"] = "#ff0000"));

        result.Problems.ShouldHaveSingleItem().ShouldContain("\"text-color-red\" is a shared document color");
        result.Theme!.Light.TryGet("text-color-red", out _).ShouldBeFalse();
    }

    [Fact]
    public void A_shared_colors_file_naming_a_theme_slot_is_reported()
    {
        JsonObject file = JsonNode.Parse(ThemeCatalog.EmbeddedSharedColors())!.AsObject();
        file["dark"]!["link"] = "#123456";

        SharedColorsReadResult result = ThemeReader.ReadShared(file.ToJsonString());

        result.Problems.ShouldHaveSingleItem().ShouldContain("text-colors.dark: \"link\" is a theme's slot");
        result.Dark.TryGet("link", out _).ShouldBeFalse();
    }

    [Fact]
    public void A_shared_colors_file_missing_a_color_is_reported_and_keeps_the_rest()
    {
        JsonObject file = JsonNode.Parse(ThemeCatalog.EmbeddedSharedColors())!.AsObject();
        file["light"]!.AsObject().Remove("text-fill-yellow");

        SharedColorsReadResult result = ThemeReader.ReadShared(file.ToJsonString());

        result.Problems.ShouldHaveSingleItem().ShouldContain("\"text-fill-yellow\" is missing");
        result.Light.TryGet("text-color-red", out _).ShouldBeTrue();
    }

    [Fact]
    public void A_shared_colors_file_that_is_not_json_gives_empty_palettes()
    {
        SharedColorsReadResult result = ThemeReader.ReadShared("{ \"light\": ");

        result.Problems.ShouldHaveSingleItem().ShouldContain("not valid JSON");
        result.Light.Colors.ShouldBeEmpty();
        result.Dark.Colors.ShouldBeEmpty();
    }

    [Fact]
    public void Diagrams_may_only_be_stock() =>
        Read(Variant("probe", t => t["diagrams"] = "themed"))
            .Problems.ShouldContain(p => p.Contains("may only be", StringComparison.Ordinal));

    // ------------------------------------------------------------------ catalog

    private static ThemeCatalog Catalog(params ThemeSource[] extra) =>
        ThemeCatalog.FromSources([new ThemeSource(ThemeCatalog.DefaultId, DefaultJson()), .. extra]);

    [Fact]
    public void An_unknown_or_absent_id_finds_Default()
    {
        ThemeCatalog catalog = Catalog();

        catalog.Find("no-such-theme").Id.ShouldBe(ThemeCatalog.DefaultId);
        catalog.Find(null).Id.ShouldBe(ThemeCatalog.DefaultId);
        catalog.Contains("no-such-theme").ShouldBeFalse();
    }

    /// <summary>
    /// The shared colors reach every theme, Default included and a theme Default had to fill a
    /// gap in as well - the fill rebuilds a palette, which is the step that would drop them.
    /// </summary>
    [Fact]
    public void Every_theme_carries_the_shared_colors_Default_and_a_gap_filled_one_alike()
    {
        ThemeCatalog catalog = Catalog(new ThemeSource("probe", Variant("probe", t => t["light"]!.AsObject().Remove("link"))));

        foreach (ColorTheme theme in new[] { catalog.Default, catalog.Find("probe") })
        {
            foreach (ThemeSlot slot in ThemeSlots.SharedSlots)
            {
                theme.Light.TryGet(slot.Id, out _).ShouldBeTrue($"{theme.Id} light {slot.Id}");
                theme.Dark.TryGet(slot.Id, out _).ShouldBeTrue($"{theme.Id} dark {slot.Id}");
            }
        }
    }

    [Fact]
    public void A_problem_in_the_shared_colors_is_logged_by_the_catalog()
    {
        ThemeCatalog catalog = ThemeCatalog.FromSources(
            [new ThemeSource(ThemeCatalog.DefaultId, DefaultJson())],
            "{ \"schema\": 1, \"light\": {}, \"dark\": {} }");

        catalog.Problems.ShouldContain(p => p.Contains("\"text-color-red\" is missing", StringComparison.Ordinal));
        catalog.Default.Light.TryGet("heading-1", out _).ShouldBeTrue();
    }

    [Fact]
    public void A_missing_slot_takes_Default_color_and_is_logged()
    {
        ThemeCatalog catalog = Catalog(new ThemeSource("probe", Variant("probe", t => t["light"]!.AsObject().Remove("link"))));

        catalog.Find("probe").Light["link"].ShouldBe(catalog.Default.Light["link"]);
        catalog.Problems.ShouldHaveSingleItem().ShouldContain("\"link\" is missing");
    }

    /// <summary>Default has no diagram colors to lend, so the theme keeps mermaid's own instead.</summary>
    [Fact]
    public void A_theme_missing_a_diagram_color_keeps_stock_diagrams()
    {
        ThemeCatalog catalog = Catalog(new ThemeSource("probe", Variant("probe", t => t["dark"]!.AsObject().Remove("diagram-line"))));

        ColorTheme theme = catalog.Find("probe");

        theme.UsesStockDiagrams.ShouldBeTrue();
        theme.Light.TryGet("diagram-primary", out _).ShouldBeFalse();
    }

    [Fact]
    public void A_themed_theme_keeps_its_diagram_colors()
    {
        ColorTheme theme = Catalog(new ThemeSource("probe", Variant("probe"))).Find("probe");

        theme.UsesStockDiagrams.ShouldBeFalse();
        theme.Dark["diagram-primary"].ShouldBe("#123456");
    }

    [Fact]
    public void An_unreadable_theme_is_left_out_and_logged()
    {
        ThemeCatalog catalog = Catalog(new ThemeSource("broken", "not json"));

        catalog.Themes.ShouldHaveSingleItem();
        catalog.Problems.ShouldHaveSingleItem().ShouldStartWith("broken:");
    }

    [Fact]
    public void A_second_theme_with_the_same_id_is_ignored()
    {
        ThemeCatalog catalog = Catalog(
            new ThemeSource("probe", Variant("probe")),
            new ThemeSource("probe", Variant("probe", t => t["name"] = "Impostor")));

        catalog.Find("probe").Name.ShouldBe("probe");
        catalog.Problems.ShouldHaveSingleItem().ShouldContain("second theme");
    }

    [Fact]
    public void The_rest_are_ordered_by_name_after_Default()
    {
        ThemeCatalog catalog = Catalog(
            new ThemeSource("zebra", Variant("zebra")),
            new ThemeSource("apple", Variant("apple")));

        catalog.Themes.Select(t => t.Id).ShouldBe([ThemeCatalog.DefaultId, "apple", "zebra"]);
    }

    [Fact]
    public void Without_Default_there_is_no_catalog() =>
        Should.Throw<InvalidOperationException>(() =>
            ThemeCatalog.FromSources([new ThemeSource("probe", Variant("probe"))]));
}
