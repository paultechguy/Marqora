// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// The rule for the Document name box in Export to Word, Export to PDF and Print: the name the
/// title page, the running header and the file's Title property carry.
///
/// One rule in one place, so the three dialogs cannot accept different names, and so it can be
/// tested without a window. The name never becomes a file name, so the characters Windows
/// forbids there (\ / : * ? " &lt; &gt; |) are allowed: "Q3: Plan / Budget" is a reasonable title.
/// What is refused is what would not print as text - tabs, line breaks, control and invisible
/// formatting characters - and emoji, which the title page's font may not have.
/// </summary>
public static class DocumentTitle
{
    /// <summary>
    /// Long enough for any real title, short enough that a running header still fits on one
    /// line of a portrait page at the header's size.
    /// </summary>
    public const int MaxLength = 80;

    /// <summary>The name as it will be used: the typed text with spaces trimmed from both ends.</summary>
    public static string Clean(string? typed) => (typed ?? string.Empty).Trim();

    /// <summary>
    /// What is wrong with <paramref name="typed"/>, said the way the dialog shows it, or null
    /// when it can be used. Judged after <see cref="Clean"/>, so spaces at either end are not
    /// a problem - they are simply dropped.
    /// </summary>
    public static string? Problem(string? typed)
    {
        string name = Clean(typed);

        if (name.Length == 0)
        {
            return "Enter a document name.";
        }

        if (name.Length > MaxLength)
        {
            return $"Use {MaxLength} characters or fewer ({name.Length} now).";
        }

        foreach (Rune rune in name.EnumerateRunes())
        {
            if (Refused(rune) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>True when <paramref name="typed"/> can be used; <see cref="Problem"/> says why not.</summary>
    public static bool IsValid(string? typed) => Problem(typed) is null;

    private static string? Refused(Rune rune)
    {
        if (rune.Value is '\t' or '\r' or '\n')
        {
            return "Tabs and line breaks can't be used in a document name.";
        }

        // Beyond the Basic Multilingual Plane is where emoji live, along with scripts no
        // title-page font carries. Variation selectors are what turn a plain symbol into its
        // emoji form.
        if (rune.Value > 0xFFFF || rune.Value is >= 0xFE00 and <= 0xFE0F)
        {
            return "Emoji can't be used in a document name.";
        }

        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator =>
                $"The name contains a hidden or unprintable character (U+{rune.Value:X4}).",
            _ => null,
        };
    }
}
