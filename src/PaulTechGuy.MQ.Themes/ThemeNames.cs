// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Themes;

/// <summary>What a theme may be called, and the id - its file name - that a name becomes.</summary>
public static partial class ThemeNames
{
    public const int MaxId = 64;
    public const int MaxName = 40;
    public const int MaxDescription = 200;

    /// <summary>The id given to a name with no letter or digit an id can hold, such as "日本".</summary>
    private const string PlainId = "theme";

    /// <summary>
    /// A name as it is kept: no space at either end, and one space wherever there were several.
    /// Two names that look the same in a menu are then the same name.
    /// </summary>
    public static string Clean(string? text) => Spaces().Replace(text ?? string.Empty, " ").Trim(' ');

    /// <summary>True when the text holds a character nobody can see, such as a line break or a zero-width space.</summary>
    public static bool HasInvisible(string text) =>
        text.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator);

    /// <summary>
    /// True for lowercase letters, digits and single hyphens, no longer than <see cref="MaxId"/>,
    /// that Windows will take as a file name. It keeps a few names for devices, with or without
    /// an extension.
    /// </summary>
    public static bool IsId(string id) => id.Length <= MaxId && Id().IsMatch(id) && !Device().IsMatch(id);

    /// <summary>
    /// An id for this name: accents dropped, everything that is not a letter or a digit made a
    /// hyphen, and a number added when <paramref name="isTaken"/> says the plain one is in use.
    /// </summary>
    public static string IdFor(string name, Func<string, bool> isTaken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(isTaken);

        string plain = string.Concat(name.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        string id = Shortened(NotIdCharacters().Replace(plain.ToLowerInvariant(), "-").Trim('-'), MaxId);

        if (id.Length == 0)
        {
            id = PlainId;
        }
        else if (Device().IsMatch(id))
        {
            id = $"{id}-{PlainId}";
        }

        string candidate = id;

        for (int number = 2; isTaken(candidate); number++)
        {
            string suffix = string.Create(CultureInfo.InvariantCulture, $"-{number}");

            candidate = Shortened(id, MaxId - suffix.Length) + suffix;
        }

        return candidate;
    }

    private static string Shortened(string id, int length) => id.Length <= length ? id : id[..length].TrimEnd('-');

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*\\z")]
    private static partial Regex Id();

    [GeneratedRegex("^(con|prn|aux|nul|com[0-9]|lpt[0-9])\\z")]
    private static partial Regex Device();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotIdCharacters();

    [GeneratedRegex(@"\p{Zs}+")]
    private static partial Regex Spaces();
}
