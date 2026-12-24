// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using PaulTechGuy.MQ.Abstractions.Rendering;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Themes;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Exporting.Tests.Shell;

/// <summary>
/// The theme manager's sample shows every color a theme has. A color it left out could be
/// chosen, checked and installed without anybody having seen it.
/// </summary>
[Collection(nameof(ShellRunsAlone))]
public sealed partial class ThemeSampleTests(ShellFixture shell)
{
    [Fact]
    public async Task The_sample_uses_every_slot()
    {
        // Each diagram color is one of a kind, to be looked for in the drawings.
        ThemeSlot[] diagrams = [.. ThemeSlots.RequiredFor(stockDiagrams: false).Where(slot => slot.Group == ThemeSlots.DiagramsGroup)];
        ColorTheme marked = shell.Themes.Find("ocean") with { Id = "marked", Name = "Marked" };

        for (int i = 0; i < diagrams.Length; i++)
        {
            marked = marked.WithColor(PaletteMode.Light, diagrams[i].Id, Marker(i));
        }

        string html = await RenderAsync(marked);

        // The stylesheets say where each other color is used, so a slot added there is looked
        // for here with nothing to keep in step.
        (string Selector, string Body)[] rules = [.. Rules("app.css"), .. Rules("syntax.css")];

        string[] unseen =
        [
            .. diagrams.Where((_, i) => !html.Contains(Marker(i), StringComparison.OrdinalIgnoreCase)).Select(slot => slot.Id),
            .. ThemeSlots.RequiredFor(stockDiagrams: true)
                .Where(slot => !rules.Any(rule => rule.Body.Contains($"var(--mq-theme-{slot.Id})", StringComparison.Ordinal) && IsIn(html, rule.Selector)))
                .Select(slot => slot.Id),
        ];

        unseen.ShouldBeEmpty();

        static string Marker(int i) => $"#c1d2e{i:x}";
    }

    private async Task<string> RenderAsync(ColorTheme theme)
    {
        ThemeCatalog shipped = shell.Themes;

        try
        {
            shell.Themes = shipped.WithUserThemes([theme]);

            string sample = await File.ReadAllTextAsync(Path.Combine(WebShell, "theme-sample.md"), TestContext.Current.CancellationToken);

            return (await shell.RunAsync(host => host.RenderAsync(new RenderRequest(sample, null, HeadingNumbering.Off, theme.Id)))).Value!.Html;
        }
        finally
        {
            shell.Themes = shipped;
        }
    }

    /// <summary>True when the page has every tag and class one of the selectors names. Where they sit is left to the eye.</summary>
    private static bool IsIn(string html, string selectors) => selectors.Split(',').Any(selector =>
    {
        string plain = Qualifiers().Replace(selector, string.Empty).Replace(".mq-preview", string.Empty, StringComparison.Ordinal);
        string[] classes = [.. Classes().Matches(plain).Select(match => match.Groups[1].Value)];
        string[] tags = [.. Tags().Matches(Classes().Replace(plain, string.Empty)).Select(match => match.Value)];

        return classes.Length + tags.Length > 0
            && classes.All(name => Regex.IsMatch(html, $"class=\"[^\"]*(?<![\\w-]){Regex.Escape(name)}(?![\\w-])"))
            && tags.All(tag => Regex.IsMatch(html, $"<{tag}[ >]"));
    });

    private static IEnumerable<(string Selector, string Body)> Rules(string file) =>
        Rule().Matches(Comments().Replace(File.ReadAllText(Path.Combine(WebShell, file)), string.Empty))
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value));

    private static string WebShell
    {
        get
        {
            DirectoryInfo? folder = new(AppContext.BaseDirectory);

            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PaulTechGuy.MQ.slnx")))
            {
                folder = folder.Parent;
            }

            return Path.Combine(folder.ShouldNotBeNull().FullName, "webshell");
        }
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex Rule();

    /// <summary>Pseudo-classes with their arguments, pseudo-elements, and attribute tests.</summary>
    [GeneratedRegex(@"::?[a-z-]+(\((?:[^()]|\([^()]*\))*\))?|\[[^\]]*\]")]
    private static partial Regex Qualifiers();

    [GeneratedRegex(@"\.([\w-]+)")]
    private static partial Regex Classes();

    [GeneratedRegex(@"[a-z][a-z0-9]*")]
    private static partial Regex Tags();
}
