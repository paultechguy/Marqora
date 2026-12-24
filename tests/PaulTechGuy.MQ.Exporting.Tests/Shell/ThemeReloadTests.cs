// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Themes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Exporting.Tests.Shell;

/// <summary>
/// One of the user's own themes, edited between two exports from one renderer, as the app keeps
/// one for its whole session. The id is the same both times, which is what used to be taken to
/// mean the colors were.
/// </summary>
[Collection(nameof(ShellRunsAlone))]
public sealed class ThemeReloadTests(ShellFixture shell)
{
    private const string Before = "#e3eef7";
    private const string After = "#f7e8d2";

    [Fact]
    public async Task An_edited_theme_draws_the_next_document_in_its_new_colors()
    {
        ThemeCatalog shipped = shell.Themes;

        try
        {
            shell.Themes = With(shipped, Before);
            string first = await RenderAsync();

            shell.Themes = With(shipped, After);
            string second = await RenderAsync();

            first.ShouldContain(Before);
            second.ShouldContain(After);
            second.ShouldNotContain(Before);
        }
        finally
        {
            shell.Themes = shipped;
        }
    }

    private static ThemeCatalog With(ThemeCatalog shipped, string nodes) =>
        shipped.WithUserThemes([shipped.Find("ocean").WithColor(PaletteMode.Light, "diagram-primary", nodes) with { Id = "mine", Name = "Mine" }]);

    private async Task<string> RenderAsync()
    {
        var request = new Abstractions.Rendering.RenderRequest(BridgeSuite.Document, null, Domain.HeadingNumbering.Off, "mine");

        return (await shell.RunAsync(host => host.RenderAsync(request))).Value!.Html;
    }
}
