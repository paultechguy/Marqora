// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Encodings.Web;
using System.Text.Json;
using PaulTechGuy.MQ.Cli.Settings;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Cli.Verbs;

/// <summary>
/// themes list (CLI-TH-05): every color theme's id, name and description, in the gallery's order -
/// Default first, then by name - read from the same catalog the gallery and the exports use, so it
/// can never offer a theme an export would refuse. A theme file added to the app is a row here with
/// no change to the CLI. The user's own themes are among them, marked, and one that cannot be used
/// is a warning saying why.
///
/// With --json, one array of objects rather than a line per theme: the list is one answer, not one
/// per input.
/// </summary>
internal static class ThemesListVerb
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Task<ExitCode> RunAsync(RunContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        (ThemeCatalog catalog, IReadOnlyList<RefusedTheme> refused) = context.Themes.All();
        IReadOnlyList<ColorTheme> themes = catalog.Themes;

        foreach (RefusedTheme theme in refused)
        {
            context.Reporter.Warning(null, $"This theme can't be used: {RunThemes.Describe(theme)}");
        }

        if (context.Results.IsJson)
        {
            context.Results.Raw(JsonSerializer.Serialize(
                themes.Select(theme => new
                {
                    id = theme.Id,
                    name = theme.Name,
                    description = theme.Description,
                    source = catalog.IsUserTheme(theme.Id) ? "user" : "builtin",
                }),
                Options));

            return Task.FromResult(ExitCode.Success);
        }

        int idWidth = themes.Max(theme => theme.Id.Length);
        int nameWidth = themes.Max(theme => theme.Name.Length);

        foreach (ColorTheme theme in themes)
        {
            context.Results.Line($"{theme.Id.PadRight(idWidth)}  {theme.Name.PadRight(nameWidth)}  {theme.Description}{(catalog.IsUserTheme(theme.Id) ? " (your theme)" : string.Empty)}".TrimEnd());
        }

        return Task.FromResult(ExitCode.Success);
    }
}
