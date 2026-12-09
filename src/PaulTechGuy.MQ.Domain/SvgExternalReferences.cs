// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Takes every outside reference out of an SVG before an image window draws it.
///
/// An SVG is a document, and it can name a picture, a font or a stylesheet by web address. A
/// browser fetches those as it opens the file, which is how a tracking pixel works. Marqora is
/// offline by default, and its own image window draws an SVG through Windows rather than a
/// browser; this makes sure that nothing it is handed could reach the network, whatever the
/// renderer underneath would have done with it (docs/ImagePopout-Plan.md, R5).
///
/// What is removed: an <c>href</c>, <c>xlink:href</c> or <c>src</c> naming anything other than
/// a fragment in the same document or a <c>data:</c> address; any <c>url(...)</c> naming the
/// same; and every <c>@import</c>. What the drawing loses is what it could only have had by
/// going out, so a self-contained SVG - nearly all of them - is unchanged.
/// </summary>
public static partial class SvgExternalReferences
{
    public static string Strip(string svg)
    {
        ArgumentNullException.ThrowIfNull(svg);

        string result = ReferenceAttribute().Replace(svg, match =>
            IsLocal(match.Groups["value"].Value) ? match.Value : string.Empty);

        result = CssUrl().Replace(result, match =>
            IsLocal(match.Groups["value"].Value) ? match.Value : "none");

        return CssImport().Replace(result, string.Empty);
    }

    /// <summary>A fragment within the document, or bytes carried inline: neither leaves the file.</summary>
    private static bool IsLocal(string value)
    {
        string trimmed = value.Trim().Trim('"', '\'').Trim();

        return trimmed.Length == 0
            || trimmed.StartsWith('#')
            || trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>href, xlink:href or src, with the value in either kind of quote.</summary>
    [GeneratedRegex(
        """\s(?:xlink:)?(?:href|src)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceAttribute();

    [GeneratedRegex(
        """url\(\s*(?<value>"[^"]*"|'[^']*'|[^)]*)\s*\)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssUrl();

    [GeneratedRegex(
        """@import\s+[^;]*;?""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssImport();
}
