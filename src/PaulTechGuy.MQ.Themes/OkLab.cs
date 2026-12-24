// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// A color in OKLab, where equal distances look like equal differences and lightness can be
/// changed without the hue drifting. What "the nearest color that passes" is measured in.
/// </summary>
internal readonly record struct OkLab(double L, double A, double B)
{
    public static OkLab FromHex(string hex)
    {
        double r = Linear(Channel(hex, 1));
        double g = Linear(Channel(hex, 3));
        double b = Linear(Channel(hex, 5));

        double l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
        double m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
        double s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));

        return new OkLab(
            (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s),
            (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
            (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s));
    }

    public double DistanceTo(OkLab other) =>
        Math.Sqrt(((L - other.L) * (L - other.L)) + ((A - other.A) * (A - other.A)) + ((B - other.B) * (B - other.B)));

    /// <summary>
    /// This hue at another lightness, as <c>#rrggbb</c>. The strength of the color is kept
    /// where the screen can show it, and reduced only as far as it must be where it cannot.
    /// </summary>
    public string HexAt(double lightness)
    {
        if (new OkLab(lightness, A, B).TryHex(out string hex))
        {
            return hex;
        }

        double kept = 0;
        double lost = 1;

        for (int i = 0; i < 16; i++)
        {
            double middle = (kept + lost) / 2;

            if (new OkLab(lightness, A * middle, B * middle).TryHex(out _))
            {
                kept = middle;
            }
            else
            {
                lost = middle;
            }
        }

        new OkLab(lightness, A * kept, B * kept).TryHex(out hex);

        return hex;
    }

    /// <summary>The nearest hex, and whether the color was one a screen can show.</summary>
    private bool TryHex(out string hex)
    {
        double l = Cube(L + (0.3963377774 * A) + (0.2158037573 * B));
        double m = Cube(L - (0.1055613458 * A) - (0.0638541728 * B));
        double s = Cube(L - (0.0894841775 * A) - (1.2914855480 * B));

        double r = (4.0767416621 * l) - (3.3077115913 * m) + (0.2309699292 * s);
        double g = (-1.2684380046 * l) + (2.6097574011 * m) - (0.3413193965 * s);
        double b = (-0.0041960863 * l) - (0.7034186147 * m) + (1.7076147010 * s);

        hex = string.Create(CultureInfo.InvariantCulture, $"#{Encoded(r):x2}{Encoded(g):x2}{Encoded(b):x2}");

        return Shown(r) && Shown(g) && Shown(b);
    }

    private static bool Shown(double linear) => linear is >= -0.0001 and <= 1.0001;

    private static double Cube(double value) => value * value * value;

    private static int Channel(string hex, int at) =>
        int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static double Linear(int channel)
    {
        double value = channel / 255.0;

        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static int Encoded(double linear)
    {
        double value = Math.Clamp(linear, 0, 1);

        return (int)Math.Round(255 * (value <= 0.0031308 ? value * 12.92 : (1.055 * Math.Pow(value, 1 / 2.4)) - 0.055));
    }
}
