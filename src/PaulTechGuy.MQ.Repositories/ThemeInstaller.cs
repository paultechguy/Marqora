// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Repositories;

/// <summary>What became of an install.</summary>
/// <param name="Theme">The theme as installed, or null when it was not.</param>
/// <param name="Findings">Why it was refused. Empty when it was not refused.</param>
/// <param name="ChangedSince">
/// True when nothing was written because the installed theme is no longer the one the draft
/// began from. Installing again with <c>replaceChanged</c> goes ahead.
/// </param>
public sealed record ThemeInstallResult(ColorTheme? Theme, IReadOnlyList<ThemeFinding> Findings, bool ChangedSince = false);

/// <summary>
/// Puts a finished draft into the themes folder. Checked before it is written and again as it
/// was written, and swapped in whole: whatever goes wrong, the theme that was there is still
/// there and the draft is too.
/// </summary>
public sealed class ThemeInstaller(ThemeCatalog builtIn, string folder, ILogger logger)
{
    public string PathFor(string id) => Path.Combine(folder, id + ".json");

    /// <summary>
    /// The id a new theme with this name would have: its name's, with a number when that is in
    /// use, even by a file that is itself refused.
    /// </summary>
    public string IdFor(string name) => ThemeNames.IdFor(name, id => builtIn.Contains(id) || File.Exists(PathFor(id)));

    /// <exception cref="IOException">The folder could not be written to.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder could not be written to.</exception>
    public async Task<ThemeInstallResult> InstallAsync(ThemeDraft draft, bool replaceChanged = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        ColorTheme theme = draft.Current with { Id = draft.Replaces ?? IdFor(draft.Current.Name) };
        string json = ThemeWriter.Write(theme);
        string path = PathFor(theme.Id);

        // Read afresh, not from whatever list the window is showing.
        ThemeLibrary installed = new(builtIn, folder, logger);
        installed.Reload();

        ThemeCheck check = ThemeRules.CheckFile(json, theme.Id);

        if (!check.Passed)
        {
            return new ThemeInstallResult(null, check.Findings);
        }

        IReadOnlyList<ThemeFinding> clashes = ThemeRules.CheckAgainst(check.Theme!, installed.Current.Themes.Where(other => other.Id != draft.Replaces));

        if (clashes.Count > 0)
        {
            return new ThemeInstallResult(null, clashes);
        }

        if (!replaceChanged && File.Exists(path) && !IsAsItWas(path, draft.Start))
        {
            return new ThemeInstallResult(null, [], ChangedSince: true);
        }

        Directory.CreateDirectory(folder);

        // Not named .json, so nothing watching the folder takes it for a theme.
        string temporary = $"{path}.{Guid.NewGuid():n}.new";

        try
        {
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);

            string written = await File.ReadAllTextAsync(temporary, cancellationToken).ConfigureAwait(false);

            if (written != json)
            {
                throw new IOException("The theme was not written correctly.");
            }

            await FileSwap.ReplaceAsync(temporary, path, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temporary);
        }

        return new ThemeInstallResult(check.Theme, []);
    }

    /// <summary>True when the installed theme is still the one the draft began from.</summary>
    private static bool IsAsItWas(string path, ColorTheme start)
    {
        ColorTheme? now = ThemeLibrary.ReadAndCheck(path).Theme;

        return now is not null && ThemeWriter.Write(now with { Id = start.Id }) == ThemeWriter.Write(start);
    }
}
