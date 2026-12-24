// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.ThemeManager;

public enum ThemeEntryKind
{
    Draft,
    Yours,
    BuiltIn,
}

/// <summary>One line of the theme list.</summary>
/// <param name="Theme">Its colors, or null for a file too damaged to have any.</param>
/// <param name="Path">The file, or null for a built-in theme, which has none of its own.</param>
/// <param name="Draft">The draft, for one that is being worked on.</param>
/// <param name="Problems">Why Marqora does not use it. For a draft, what is left to fix.</param>
public sealed record ThemeEntry(
    ThemeEntryKind Kind,
    string Name,
    ColorTheme? Theme,
    string? Path,
    ThemeDraft? Draft,
    IReadOnlyList<ThemeFinding> Problems)
{
    /// <summary>What says two entries are the same one, before and after the list is read again.</summary>
    public string Key => $"{Kind}:{Draft?.DraftId ?? Path ?? Theme?.Id}";

    public bool CanEdit => Kind == ThemeEntryKind.Yours && Theme is not null;

    public bool IsYours => Kind != ThemeEntryKind.BuiltIn;

    /// <summary>The line under the name.</summary>
    public string Note => (Kind, Problems.Count, Theme) switch
    {
        (_, _, null) => "Can't be opened",
        (ThemeEntryKind.Draft, 0, _) => "Ready to install",
        (ThemeEntryKind.Draft, 1, _) => "1 thing to fix",
        (ThemeEntryKind.Draft, var count, _) => $"{count} things to fix",
        (ThemeEntryKind.Yours, > 0, _) => "Needs attention",
        _ => string.Empty,
    };
}

/// <summary>What reading a file to import found.</summary>
/// <param name="Theme">The theme, or null when the file cannot be brought in.</param>
/// <param name="Problems">Why not. Empty when it can: a color that fails a check is fixed in the draft.</param>
/// <param name="Installed">The user's theme it looks like a new version of, by id or by name.</param>
public sealed record ThemeImport(ColorTheme? Theme, IReadOnlyList<ThemeFinding> Problems, ColorTheme? Installed);
