// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What kind of remark a review comment is, from the one that asks nothing of the author to the
/// one that must not be missed.
///
/// Called a type rather than a kind because <see cref="ReviewAnchorKind"/> already has that word,
/// and so does the resume block's <c>"kind": "diagram"</c>. The order is the menu's order and the
/// digit of the Ctrl+1 to Ctrl+5 shortcut, and it ranks how much attention a comment asks for -
/// not severity, since Needs reply is a request rather than a grade. docs/ReviewCommentTypes-Plan.md
/// has the design.
/// </summary>
public enum ReviewCommentType
{
    /// <summary>The default: a remark, with no particular signal.</summary>
    Info,

    Suggestion,

    NeedsReply,

    Important,

    Critical,
}

/// <summary>
/// Everything about a <see cref="ReviewCommentType"/> that is not the enum: its label, the token
/// a page and the shell know it by, and its colors - the only place any of them is written.
///
/// The token is a stable string rather than the enum's name or number, so renaming a member can
/// never change what a shared page says. Adding a type changes what a page can say, and must
/// raise <see cref="ReviewState.CurrentSchemaVersion"/>: an earlier build reads an unknown token
/// as Info, and only the newer-schema guard stops it writing that loss over the page.
///
/// The colors are drawn on the page color, never on a comment's teal wash: a number sits on a
/// small plate of the page color, and a dot is ringed in it. The wash reaches 40% while a comment
/// is lit, and no palette that reads as five distinct colors passes on that. Each shade reaches
/// 4.5:1 on its page - #ffffff light, #1f1f1f dark - so it holds as text; the tests check every
/// surface the plan lists.
/// </summary>
public static class ReviewCommentTypes
{
    /// <summary>The five, in menu order: least attention asked for first.</summary>
    public static IReadOnlyList<ReviewCommentType> All { get; } =
    [
        ReviewCommentType.Info,
        ReviewCommentType.Suggestion,
        ReviewCommentType.NeedsReply,
        ReviewCommentType.Important,
        ReviewCommentType.Critical,
    ];

    /// <summary>The five with the most urgent first, as the shared page's summary and filter list them.</summary>
    public static IReadOnlyList<ReviewCommentType> MostUrgentFirst { get; } = [.. All.Reverse()];

    /// <summary>The name a reader sees, in sentence case.</summary>
    public static string Label(ReviewCommentType type) => type switch
    {
        ReviewCommentType.Info => "Info",
        ReviewCommentType.Suggestion => "Suggestion",
        ReviewCommentType.NeedsReply => "Needs reply",
        ReviewCommentType.Important => "Important",
        ReviewCommentType.Critical => "Critical",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>
    /// The type as a page, the resume block and the shell name it: lower case, hyphenated, and
    /// safe in an attribute, a CSS selector and an id without escaping.
    /// </summary>
    public static string Token(ReviewCommentType type) => type switch
    {
        ReviewCommentType.Info => "info",
        ReviewCommentType.Suggestion => "suggestion",
        ReviewCommentType.NeedsReply => "needs-reply",
        ReviewCommentType.Important => "important",
        ReviewCommentType.Critical => "critical",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>The type a token names. Ordinal and case-sensitive: a token is written by Marqora, never typed.</summary>
    public static bool TryParse(string? token, out ReviewCommentType type)
    {
        foreach (ReviewCommentType each in All)
        {
            if (string.Equals(Token(each), token, StringComparison.Ordinal))
            {
                type = each;
                return true;
            }
        }

        type = ReviewCommentType.Info;
        return false;
    }

    /// <summary>The type a token names, or Info for one this build does not know - a later Marqora's sixth type, say.</summary>
    public static ReviewCommentType Parse(string? token) =>
        TryParse(token, out ReviewCommentType type) ? type : ReviewCommentType.Info;

    /// <summary>The shade on a light page: the shared page always, and the preview in light mode.</summary>
    public static string LightHex(ReviewCommentType type) => type switch
    {
        ReviewCommentType.Info => "#57606a",
        ReviewCommentType.Suggestion => "#25609f",
        ReviewCommentType.NeedsReply => "#6a3fb5",
        ReviewCommentType.Important => "#8f4700",
        ReviewCommentType.Critical => "#a8232a",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>
    /// The shade on a dark page. Needs reply is a saturated purple rather than a pale lavender,
    /// which sat too close to Info's gray.
    /// </summary>
    public static string DarkHex(ReviewCommentType type) => type switch
    {
        ReviewCommentType.Info => "#c9d1d9",
        ReviewCommentType.Suggestion => "#8dbcf0",
        ReviewCommentType.NeedsReply => "#c29cff",
        ReviewCommentType.Important => "#f2ab68",
        ReviewCommentType.Critical => "#ffa3a3",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>The shade for a theme. The effective theme, never the requested one.</summary>
    public static string HexFor(ReviewCommentType type, AppTheme theme) =>
        theme == AppTheme.Dark ? DarkHex(type) : LightHex(type);

    /// <summary>
    /// The light wash behind a type's label pill and filter chip on the shared page: the type at
    /// 12% over white, opaque. The page is light whatever the app shows, so there is no dark one.
    /// </summary>
    public static string PillWash(ReviewCommentType type) => Blend(LightHex(type), "#ffffff", 0.12);

    /// <summary>
    /// A color laid over another at a strength, as one opaque <c>#rrggbb</c>: the shared page's
    /// light wash of a type behind its label, written already blended because Word's shading and
    /// the rich-text clipboard have no alpha, and the same sum the contrast tests use for the
    /// teal washes a comment sits on.
    /// </summary>
    /// <param name="color">The color laid on, <c>#rrggbb</c>.</param>
    /// <param name="over">What it is laid over, <c>#rrggbb</c>.</param>
    /// <param name="amount">How much of <paramref name="color"/> shows, from 0 to 1.</param>
    public static string Blend(string color, string over, double amount)
    {
        ArgumentNullException.ThrowIfNull(color);
        ArgumentNullException.ThrowIfNull(over);
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(amount, 1);

        return string.Create(CultureInfo.InvariantCulture, $"#{Mix(1):x2}{Mix(3):x2}{Mix(5):x2}");

        int Mix(int at)
        {
            int top = int.Parse(color.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int under = int.Parse(over.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            return (int)Math.Round((top * amount) + (under * (1 - amount)), MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>
    /// The status line's tally of the types that are not Info, most urgent first: "2 Critical ·
    /// 3 Important". Empty when every comment is Info, which is most reviews, so they read as
    /// they always have. Info is left out because it is the remainder of the total beside it.
    /// </summary>
    public static string Tally(IEnumerable<ReviewCommentType> types)
    {
        ArgumentNullException.ThrowIfNull(types);

        var counts = types.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());

        return string.Join(
            " · ",
            MostUrgentFirst
                .Where(t => t != ReviewCommentType.Info && counts.ContainsKey(t))
                .Select(t => string.Create(CultureInfo.InvariantCulture, $"{counts[t]} {Label(t)}")));
    }
}
