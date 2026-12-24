// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Themes.Tests;

/// <summary>Which themes are in force, from the two ids the settings hold.</summary>
public sealed class ThemeChoiceTests
{
    [Theory]
    [InlineData(null, null, "default", "default")]
    [InlineData("ocean", null, "ocean", "ocean")]
    [InlineData("ocean", "forest", "ocean", "forest")]
    [InlineData("ocean", "gone", "ocean", "ocean")]
    [InlineData("gone", "forest", "default", "forest")]
    [InlineData("gone", "gone", "default", "default")]
    public void A_theme_that_is_not_there_gives_way(string? screen, string? export, string onScreen, string exported)
    {
        ThemeChoice chosen = ThemeChoice.Resolve(ThemeCatalog.Load(), screen, export);

        chosen.Screen.Id.ShouldBe(onScreen);
        chosen.Export.Id.ShouldBe(exported);
    }

    [Fact]
    public void The_users_themes_are_listed_apart_from_the_ones_that_ship()
    {
        ThemeCatalog shipped = ThemeCatalog.Load();
        ColorTheme ocean = shipped.Find("ocean");
        ThemeCatalog catalog = shipped.WithUserThemes([ocean with { Id = "zinc", Name = "Zinc" }, ocean with { Id = "amber", Name = "Amber" }]);

        catalog.UserThemes.Select(theme => theme.Id).ShouldBe(["amber", "zinc"]);
        catalog.BuiltInThemes.Select(theme => theme.Id).ShouldBe(shipped.Themes.Select(theme => theme.Id));
        shipped.UserThemes.ShouldBeEmpty();
    }
}
