// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// A task list's checkbox as a picture, for the places that cannot draw the preview's box from
/// the stylesheet: the Word export and Copy as Rich Text.
///
/// The same box the preview draws in app.css: an unticked box is a rounded square outline in
/// the theme's task-box color, and a ticked one is filled with task-check and has the tick cut
/// out, transparent, so whatever is behind it shows through. No font has that box as one
/// character - the nearest glyphs are an outline with a tick in it, or a filled tick on a
/// shaded run that is taller than it is wide - and a picture is the one form every Word reader
/// draws the same.
///
/// The geometry is app.css's, in a 16-unit square: a border of a tenth of the box, corners of
/// 0.18 of it, and the tick from the stylesheet's mask, drawn at 88% about the center. Change
/// one and change the other.
///
/// A PNG only, with no SVG beside it as the diagrams have: the tick is a cut-out, which in SVG
/// is a mask, and Word's SVG renderer does not draw masks reliably. At 96 pixels the bitmap is
/// still sharp when a body-size box is printed at 600 dpi.
/// </summary>
public static class TaskBoxPicture
{
    /// <summary>The bitmap's side in pixels.</summary>
    public const int PixelSize = 96;

    /// <summary>How far below the baseline the preview sets the box, as a fraction of its size.</summary>
    public const double BaselineDrop = 0.12;

    private const double Units = 16;
    private const double Border = 1.6;
    private const double Radius = 2.88;
    private const double TickScale = 0.88;
    private const double TickWidth = 2.2 * TickScale;
    private const int Samples = 4;

    private static readonly (double X, double Y)[] Tick = [(3.5, 8.5), (6.5, 11.5), (12.5, 4.5)];

    /// <summary>The words a screen reader says in place of the box.</summary>
    public static string AltText(bool ticked) => ticked ? "Done" : "Not done";

    /// <summary>The box as a PNG, in the given <c>#rrggbb</c> color.</summary>
    public static byte[] Png(bool ticked, string hex)
    {
        (byte red, byte green, byte blue) = Rgb(hex);
        int size = PixelSize;
        byte[] rows = new byte[size * ((size * 4) + 1)];
        double scale = Units / size;

        for (int y = 0; y < size; y++)
        {
            int row = y * ((size * 4) + 1);
            rows[row] = 0; // No filter.

            for (int x = 0; x < size; x++)
            {
                int covered = 0;

                for (int sy = 0; sy < Samples; sy++)
                {
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        double ux = (x + ((sx + 0.5) / Samples)) * scale;
                        double uy = (y + ((sy + 0.5) / Samples)) * scale;

                        if (Covers(ticked, ux, uy))
                        {
                            covered++;
                        }
                    }
                }

                int at = row + 1 + (x * 4);
                rows[at] = red;
                rows[at + 1] = green;
                rows[at + 2] = blue;
                rows[at + 3] = (byte)Math.Round(255.0 * covered / (Samples * Samples));
            }
        }

        return Encode(size, rows);
    }

    /// <summary>Whether a point of the 16-unit square is painted.</summary>
    private static bool Covers(bool ticked, double x, double y)
    {
        if (!InRoundedSquare(x, y, 0, Radius))
        {
            return false;
        }

        if (!ticked)
        {
            return !InRoundedSquare(x, y, Border, Radius - Border);
        }

        return DistanceToTick(x, y) > TickWidth / 2;
    }

    /// <summary>Inside the square inset by <paramref name="inset"/> on every side, with rounded corners.</summary>
    private static bool InRoundedSquare(double x, double y, double inset, double radius)
    {
        double half = (Units / 2) - inset;
        double dx = Math.Abs(x - (Units / 2));
        double dy = Math.Abs(y - (Units / 2));

        if (dx > half || dy > half)
        {
            return false;
        }

        double r = Math.Max(radius, 0);
        double cx = Math.Max(dx - (half - r), 0);
        double cy = Math.Max(dy - (half - r), 0);

        return (cx * cx) + (cy * cy) <= r * r;
    }

    private static double DistanceToTick(double x, double y)
    {
        double nearest = double.MaxValue;

        for (int i = 0; i < Tick.Length - 1; i++)
        {
            nearest = Math.Min(nearest, DistanceToSegment(
                x, y,
                Scaled(Tick[i].X), Scaled(Tick[i].Y),
                Scaled(Tick[i + 1].X), Scaled(Tick[i + 1].Y)));
        }

        return nearest;
    }

    private static double DistanceToSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        double vx = bx - ax;
        double vy = by - ay;
        double t = Math.Clamp((((px - ax) * vx) + ((py - ay) * vy)) / ((vx * vx) + (vy * vy)), 0, 1);
        double dx = px - (ax + (t * vx));
        double dy = py - (ay + (t * vy));

        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    /// <summary>A point of the tick as the stylesheet's mask draws it: at 88% about the center.</summary>
    private static double Scaled(double value) => (Units / 2) + ((value - (Units / 2)) * TickScale);

    private static (byte Red, byte Green, byte Blue) Rgb(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);

        string digits = hex.TrimStart('#');

        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value))
        {
            throw new ArgumentException($"Not a #rrggbb color: {hex}", nameof(hex));
        }

        return ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    /// <summary>An RGBA PNG: the signature, a header, the rows deflated in one chunk, and the end.</summary>
    private static byte[] Encode(int size, byte[] rows)
    {
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), size);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        header[8] = 8; // Bits per channel.
        header[9] = 6; // RGBA.
        Chunk(png, "IHDR", header);

        using (var deflated = new MemoryStream())
        {
            using (var zlib = new ZLibStream(deflated, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rows);
            }

            Chunk(png, "IDAT", deflated.ToArray());
        }

        Chunk(png, "IEND", []);

        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        png.Write(length);

        byte[] typeAndData = [.. Encoding.ASCII.GetBytes(type), .. data];
        png.Write(typeAndData);

        byte[] crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeAndData));
        png.Write(crc);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];

        for (uint n = 0; n < 256; n++)
        {
            uint c = n;

            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFFu;

        foreach (byte b in data)
        {
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        }

        return c ^ 0xFFFFFFFFu;
    }
}
