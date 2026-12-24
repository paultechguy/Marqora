// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Repositories;

/// <summary>
/// A file in the themes folder that is not being used as it stands, and why.
/// </summary>
/// <param name="Path">The file.</param>
/// <param name="Theme">What could be read of it, or null when it is not a theme at all.</param>
/// <param name="Findings">What is wrong. Never empty.</param>
/// <param name="KeptEarlier">
/// True when the theme was good earlier in this run, and those colors are still in use.
/// </param>
public sealed record RefusedTheme(string Path, ColorTheme? Theme, IReadOnlyList<ThemeFinding> Findings, bool KeptEarlier)
{
    /// <summary>The id the file's name gives it.</summary>
    public string Id => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>What the folder held when it was last read, ready to be put in force.</summary>
public sealed class ThemeUpdate
{
    internal ThemeUpdate(IReadOnlyList<ColorTheme> user) => User = user;

    internal IReadOnlyList<ColorTheme> User { get; }
}

/// <summary>
/// The color themes there are: the ones that ship, and the user's own from the themes folder.
///
/// Every file is held to <see cref="ThemeRules"/> each time it is read. Nothing records that a
/// theme was approved, because anything that could be written beside a theme could be written by
/// hand, and the check itself costs a few milliseconds.
///
/// A theme that was good and whose file is now damaged, half saved or locked keeps the colors it
/// had until the program closes, so an editor saving a file does not flash the document to
/// Default and back. Only a file that has gone takes its theme with it.
///
/// <see cref="Current"/> and <see cref="Refused"/> may be read on any thread.
/// <see cref="Prepare"/> reads files and may wait a moment for one, so it is not for the UI
/// thread. It changes nothing: <see cref="Apply"/> does, when the caller is ready for it, which
/// is how the app keeps an export in one set of colors from beginning to end.
/// </summary>
public sealed class ThemeLibrary
{
    private const string Pattern = "*.json";
    private const int Attempts = 3;

    /// <summary>
    /// How long to wait before a second look at a file that is locked or has just gone. Some
    /// editors save by deleting the file and renaming another into its place.
    /// </summary>
    private static readonly TimeSpan SecondLook = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly ThemeCatalog _builtIn;
    private readonly ILogger _logger;
    private volatile Snapshot _snapshot;

    public ThemeLibrary(IAppPaths paths, ILogger<ThemeLibrary> logger)
        : this(ThemeCatalog.Load(), paths?.ThemesDirectory ?? throw new ArgumentNullException(nameof(paths)), logger)
    {
    }

    public ThemeLibrary(ThemeCatalog builtIn, string folder, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(builtIn);

        _builtIn = builtIn;
        _logger = logger;
        _snapshot = new Snapshot(builtIn, [], [], 0);
        Folder = folder;

        foreach (string problem in builtIn.Problems)
        {
            logger.LogWarning("Color theme: {Problem}", problem);
        }
    }

    /// <summary>One state of the library, replaced whole so a reader never sees half of a reload.</summary>
    private sealed record Snapshot(
        ThemeCatalog Catalog,
        IReadOnlyList<ColorTheme> User,
        IReadOnlyList<RefusedTheme> Refused,
        int Revision);

    public string Folder { get; }

    /// <summary>The themes now. Only the ones that ship until <see cref="Reload"/> is first called.</summary>
    public ThemeCatalog Current => _snapshot.Catalog;

    /// <summary>The files not in use as they stand.</summary>
    public IReadOnlyList<RefusedTheme> Refused => _snapshot.Refused;

    /// <summary>Goes up by one each time the themes change.</summary>
    public int Revision => _snapshot.Revision;

    /// <summary>Raised by <see cref="Apply"/>, on its thread, when the themes are not what they were.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Reads the folder and puts what it holds in force. Returns true, having raised
    /// <see cref="Changed"/>, when the themes changed.
    /// </summary>
    public bool Reload()
    {
        if (Prepare() is not { } update)
        {
            return false;
        }

        Apply(update);

        return true;
    }

    /// <summary>
    /// Reads the folder. Null when the themes are the ones already in force, or when the folder
    /// could not be looked at.
    /// </summary>
    public ThemeUpdate? Prepare()
    {
        lock (_gate)
        {
            Snapshot before = _snapshot;

            if (List(before.User) is not { } files)
            {
                return null;
            }

            (List<ColorTheme> user, List<RefusedTheme> refused) = Read(files, before.User);

            LogRefused(refused, before.Refused);

            _snapshot = before with { Refused = refused };

            return Same(user, before.User) ? null : new ThemeUpdate(user);
        }
    }

    /// <summary>Puts an update in force and raises <see cref="Changed"/>.</summary>
    public void Apply(ThemeUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        lock (_gate)
        {
            _snapshot = new Snapshot(_builtIn.WithUserThemes(update.User), update.User, _snapshot.Refused, _snapshot.Revision + 1);
        }

        _logger.LogInformation("Color themes: {Count} of the user's own.", update.User.Count);

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The theme files there are, or null when the folder could not be looked at.</summary>
    private FileInfo[]? List(IReadOnlyList<ColorTheme> loaded)
    {
        try
        {
            FileInfo[] files = Look();

            if (loaded.Any(theme => !files.Any(file => IsFileOf(file, theme))))
            {
                Thread.Sleep(SecondLook);
                files = Look();
            }

            return files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The themes folder {Folder} could not be read.", Folder);

            return null;
        }

        FileInfo[] Look()
        {
            DirectoryInfo folder = new(Folder);

            // No folder is no themes: the command line never makes one.
            return folder.Exists
                ? [.. folder.EnumerateFiles(Pattern).Where(file => file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase))]
                : [];
        }
    }

    private (List<ColorTheme> User, List<RefusedTheme> Refused) Read(FileInfo[] files, IReadOnlyList<ColorTheme> loaded)
    {
        List<ColorTheme> user = [];
        List<RefusedTheme> refused = [];

        var checks = files
            .Select(file => (File: file, Check: Check(file), Earlier: loaded.FirstOrDefault(theme => IsFileOf(file, theme))))
            .ToList();

        // Two files cannot share an id, but they can share a name. The one already in use under
        // that name keeps it, then the older file, so a copy never pushes out the original.
        foreach ((FileInfo file, ThemeCheck check, ColorTheme? earlier) in checks
            .OrderBy(entry => entry.Earlier is null ? 2 : entry.Earlier.Name == entry.Check.Theme?.Name ? 0 : 1)
            .ThenBy(entry => entry.File.CreationTimeUtc)
            .ThenBy(entry => entry.File.Name, StringComparer.OrdinalIgnoreCase))
        {
            IReadOnlyList<ThemeFinding> findings = check.Passed ? Clashes(check.Theme!, user) : check.Findings;

            if (findings.Count == 0)
            {
                user.Add(check.Theme!);
                continue;
            }

            bool keep = earlier is not null && Clashes(earlier, user).Count == 0;

            if (keep)
            {
                user.Add(earlier!);
            }

            refused.Add(new RefusedTheme(file.FullName, check.Theme, findings, keep));
        }

        return (user, refused);
    }

    private IReadOnlyList<ThemeFinding> Clashes(ColorTheme theme, IEnumerable<ColorTheme> accepted) =>
        ThemeRules.CheckAgainst(theme, _builtIn.Themes.Concat(accepted));

    private static ThemeCheck Check(FileInfo file)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return ReadAndCheck(file.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == Attempts)
                {
                    return new ThemeCheck(null, [new ThemeFinding(ThemeRule.File, $"The file could not be read. {ex.Message}")]);
                }

                Thread.Sleep(SecondLook);
            }
        }
    }

    /// <summary>Checks one file in the themes folder, sharing it with whoever else has it open.</summary>
    internal static ThemeCheck ReadAndCheck(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        if (stream.Length > ThemeRules.MaxBytes)
        {
            return new ThemeCheck(null, [ThemeRules.TooLarge]);
        }

        using StreamReader reader = new(stream);

        return ThemeRules.CheckFile(reader.ReadToEnd(), Path.GetFileNameWithoutExtension(path));
    }

    private static bool IsFileOf(FileInfo file, ColorTheme theme) =>
        string.Equals(Path.GetFileNameWithoutExtension(file.Name), theme.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the two hold the same themes, whatever order the files were read in.</summary>
    private static bool Same(List<ColorTheme> now, IReadOnlyList<ColorTheme> before) =>
        now.Count == before.Count
        && now.Select(ThemeWriter.Write).Order(StringComparer.Ordinal)
            .SequenceEqual(before.Select(ThemeWriter.Write).Order(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>Logs what is newly refused, once, rather than on every reload while it stays so.</summary>
    private void LogRefused(List<RefusedTheme> now, IReadOnlyList<RefusedTheme> before)
    {
        foreach (RefusedTheme refused in now)
        {
            string reasons = string.Join(" ", refused.Findings.Select(finding => finding.Message));

            if (before.Any(earlier => earlier.Path == refused.Path
                && earlier.Findings.Select(finding => finding.Message).SequenceEqual(refused.Findings.Select(finding => finding.Message))))
            {
                continue;
            }

            _logger.LogWarning(
                "Color theme {File} {Outcome}: {Reasons}",
                Path.GetFileName(refused.Path),
                refused.KeptEarlier ? "has a problem, so its earlier colors stay in use" : "was not used",
                reasons);
        }
    }
}
