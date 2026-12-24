// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>
/// Every theme that ships: complete, readable and legible, in both modes. A new theme file is
/// picked up by these without being listed anywhere - which is the point of them.
/// </summary>
public sealed class ShippedThemeTests
{
    public static TheoryData<string> ThemeIds()
    {
        TheoryData<string> ids = [];

        foreach (ThemeSource source in ThemeCatalog.EmbeddedSources())
        {
            ids.Add(source.Id);
        }

        return ids;
    }

    /// <summary>Every slot named once per mode, every value six hex digits, and nothing extra.</summary>
    [Theory]
    [MemberData(nameof(ThemeIds))]
    public void A_shipped_theme_reads_without_a_single_problem(string id)
    {
        ThemeSource source = ThemeCatalog.EmbeddedSources().Single(s => s.Id == id);

        ThemeReadResult result = ThemeReader.Read(source.Json, source.Id);

        result.Theme.ShouldNotBeNull();
        result.Problems.ShouldBeEmpty();
    }

    /// <summary>
    /// The rules a user's own theme has to pass, run over the ones that ship. They used to be
    /// written out here; they moved to <see cref="ThemeRules"/> so there is one copy of them.
    /// Every failure is reported at once, so a theme can be fixed in one pass.
    /// </summary>
    [Theory]
    [MemberData(nameof(ThemeIds))]
    public void A_shipped_theme_passes_every_rule(string id)
    {
        ThemeSource source = ThemeCatalog.EmbeddedSources().Single(s => s.Id == id);

        ThemeCheck check = ThemeRules.CheckFile(source.Json, source.Id);

        check.Findings.Select(finding => finding.Message).ShouldBeEmpty();
        check.Passed.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(ThemeIds))]
    public void A_shipped_theme_is_unlike_every_other(string id)
    {
        ThemeCatalog catalog = ThemeCatalog.Load();

        ThemeRules.CheckAgainst(catalog.Find(id), catalog.Themes.Where(theme => theme.Id != id)).ShouldBeEmpty();
    }

    [Fact]
    public void The_catalog_reads_the_shipped_themes_without_a_problem() =>
        ThemeCatalog.Load().Problems.ShouldBeEmpty();

    [Fact]
    public void Default_comes_first_and_the_rest_follow_by_name()
    {
        IReadOnlyList<ColorTheme> themes = ThemeCatalog.Load().Themes;

        themes[0].Id.ShouldBe(ThemeCatalog.DefaultId);
        themes.Skip(1).Select(t => t.Name)
            .ShouldBe(themes.Skip(1).Select(t => t.Name).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Default keeps mermaid's own themes. Its diagrams are today's diagrams; mermaid's stock
    /// palettes compute too much to be restated through the base theme's few variables.
    /// </summary>
    [Fact]
    public void Default_keeps_stock_diagrams() =>
        ThemeCatalog.Load().Default.UsesStockDiagrams.ShouldBeTrue();

    /// <summary>
    /// Default, frozen. It is today's preview flattened to opaque hex, with the nine colors that
    /// fell short of AA darkened on purpose, and a stray edit to it changes every unthemed
    /// document Marqora shows. Changing it deliberately means updating the hash below - the
    /// failure message carries the new one. The shared document colors are left out: they are
    /// not Default's, and SharedColorsTests holds them to their own file.
    /// </summary>
    [Fact]
    public void Default_has_not_changed_by_accident()
    {
        ColorTheme theme = ThemeCatalog.Load().Default;
        StringBuilder text = new();

        foreach (PaletteMode mode in new[] { PaletteMode.Light, PaletteMode.Dark })
        {
            foreach (ThemeSlot slot in ThemeSlots.All.Where(s => !s.Shared))
            {
                if (theme.PaletteFor(mode).TryGet(slot.Id, out string hex))
                {
                    text.Append(mode).Append('.').Append(slot.Id).Append('=').Append(hex).Append('\n');
                }
            }
        }

        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));

        hash.ShouldBe(
            "4d4ef5c55237cf70e808d62e5fff1832bd8a50a064d8be0ade3d46ce8a4a098b",
            customMessage: "Default's colors changed. If that was meant, put the new hash in this test.");
    }
}
