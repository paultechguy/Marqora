// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// The size an SVG asks to be drawn at, which is what "real size" means for a drawing that has
/// no pixels of its own: the root element's width and height, or failing those its viewBox, or
/// failing that the 300 × 150 a browser falls back to.
/// </summary>
public static partial class SvgDeclaredSize
{
    public const double FallbackWidth = 300;

    public const double FallbackHeight = 150;

    /// <returns>Width and height in CSS pixels, each at least 1.</returns>
    public static (double Width, double Height) Read(string svg)
    {
        ArgumentNullException.ThrowIfNull(svg);

        Match root = RootElement().Match(svg);

        if (!root.Success)
        {
            return (FallbackWidth, FallbackHeight);
        }

        string attributes = root.Groups["attributes"].Value;

        double? width = Length(Attribute(attributes, "width"));
        double? height = Length(Attribute(attributes, "height"));
        (double Width, double Height)? box = ViewBox(Attribute(attributes, "viewBox"));

        if (width is { } w && height is { } h)
        {
            return (w, h);
        }

        // One side given: the other follows the viewBox's proportions, as a browser draws it.
        if (box is { } b)
        {
            if (width is { } onlyWidth)
            {
                return (onlyWidth, Math.Max(1, onlyWidth * b.Height / b.Width));
            }

            if (height is { } onlyHeight)
            {
                return (Math.Max(1, onlyHeight * b.Width / b.Height), onlyHeight);
            }

            return b;
        }

        return (width ?? FallbackWidth, height ?? FallbackHeight);
    }

    private static string? Attribute(string attributes, string name)
    {
        Match match = Regex.Match(
            attributes,
            $"""(?:^|\s){name}\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)')""",
            RegexOptions.CultureInvariant);

        return match.Success ? match.Groups["v"].Value : null;
    }

    /// <summary>A length in px, or a unit that converts to it; a percentage says nothing about size.</summary>
    private static double? Length(string? value)
    {
        if (value is null)
        {
            return null;
        }

        Match match = LengthPattern().Match(value.Trim());

        if (!match.Success
            || !double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
            || n <= 0)
        {
            return null;
        }

        double? px = match.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "" or "px" => n,
            "pt" => n * 96 / 72,
            "pc" => n * 16,
            "in" => n * 96,
            "cm" => n * 96 / 2.54,
            "mm" => n * 96 / 25.4,
            _ => null,
        };

        return px is { } size ? Math.Max(1, size) : null;
    }

    private static (double Width, double Height)? ViewBox(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string[] parts = value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 4
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
            && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)
            && w > 0
            && h > 0)
        {
            return (w, h);
        }

        return null;
    }

    [GeneratedRegex("""<svg\b(?<attributes>[^>]*)>""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootElement();

    [GeneratedRegex("""^(?<n>[+]?\d*\.?\d+(?:[eE][+-]?\d+)?)\s*(?<unit>[a-zA-Z%]*)$""", RegexOptions.CultureInvariant)]
    private static partial Regex LengthPattern();
}
