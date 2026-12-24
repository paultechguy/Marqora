// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Cli.Settings;

/// <summary>
/// The color themes one run can use: the app's own, and the user's from the app's themes folder.
///
/// The folder is read at most once, and only when it matters - a theme is named that does not
/// ship, or the themes are being listed. A run in a built-in theme, or in none, gives the same
/// file on every machine and never looks. Each of the user's themes passes the same checks here
/// as in the app.
/// </summary>
internal sealed class RunThemes(CliEnvironment environment)
{
    /// <summary>How many of a refused theme's problems are listed; one bad file can have a hundred.</summary>
    private const int MostReasons = 10;

    private ThemeLibrary? _library;
    private bool _read;

    private ThemeLibrary Library =>
        _library ??= new ThemeLibrary(environment.Themes(), environment.AppPaths().ThemesDirectory, NullLogger.Instance);

    /// <summary>The themes as far as this run has had to look: with the user's own once one was needed.</summary>
    public ThemeCatalog Catalog => Library.Current;

    /// <summary>Every theme, the user's own included, and the files among those that cannot be used.</summary>
    public (ThemeCatalog Catalog, IReadOnlyList<RefusedTheme> Refused) All()
    {
        ReadFolder();

        return (Library.Current, Library.Refused);
    }

    /// <summary>The theme the run's outputs wear; see <see cref="ThemeResolver"/>.</summary>
    /// <exception cref="UsageException">The theme named does not exist, or is one of the user's that cannot be used.</exception>
    public ResolvedTheme Resolve(string? option, SettingsSource settings)
    {
        if (ThemeResolver.Named(option, settings) is { } choice && ThemeResolver.Match(choice.Name, Catalog) is null)
        {
            ReadFolder();

            if (ThemeResolver.Match(choice.Name, Catalog) is null
                && Library.Refused.FirstOrDefault(refused => IsNamed(refused, choice.Name)) is { } found)
            {
                throw new UsageException($"{choice.Where} names a color theme that can't be used: {Describe(found)}");
            }
        }

        return ThemeResolver.Resolve(option, settings, Catalog);
    }

    /// <summary>A refused file and why, for a message.</summary>
    public static string Describe(RefusedTheme refused)
    {
        string reasons = string.Join(" ", refused.Findings.Take(MostReasons).Select(finding => finding.Message));
        int more = refused.Findings.Count - MostReasons;

        return $"{refused.Path}. {reasons}{(more > 0 ? $" And {more} more." : string.Empty)}";
    }

    private void ReadFolder()
    {
        if (!_read)
        {
            _read = true;
            Library.Reload();
        }
    }

    private static bool IsNamed(RefusedTheme refused, string name) =>
        ThemeResolver.Same(refused.Id, name) || (refused.Theme is { } theme && ThemeResolver.Same(theme.Name, name));
}
