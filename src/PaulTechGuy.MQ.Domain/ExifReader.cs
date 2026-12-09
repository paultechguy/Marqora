// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PaulTechGuy.MQ.Domain;

/// <summary>What a picture's EXIF block says, as far as an image window shows it.</summary>
/// <param name="Resolution">The recorded resolution in dots per inch, X then Y; null when the block records none.</param>
/// <param name="Orientation">The EXIF orientation, 1 to 8; null when not recorded.</param>
/// <param name="Photo">The photo details in the order the info panel lists them.</param>
public sealed record ExifFacts(
    (double X, double Y)? Resolution,
    int? Orientation,
    IReadOnlyList<ImageFact> Photo);

/// <summary>One labeled line of the info panel.</summary>
public sealed record ImageFact(string Label, string Value);

/// <summary>
/// Reads an EXIF block - a small TIFF structure - for the image window's title and info panel.
///
/// Only what the panel shows is read: the resolution, the orientation, the camera and lens, when
/// the picture was taken, its exposure and where. Everything is bounds-checked against the block
/// it was given, and a malformed block yields whatever was read before it went wrong rather than
/// an exception: a picture with damaged metadata is still a picture.
/// </summary>
public static class ExifReader
{
    private const ushort Make = 0x010F;
    private const ushort Model = 0x0110;
    private const ushort OrientationTag = 0x0112;
    private const ushort XResolution = 0x011A;
    private const ushort YResolution = 0x011B;
    private const ushort ResolutionUnit = 0x0128;
    private const ushort ExifPointer = 0x8769;
    private const ushort GpsPointer = 0x8825;

    private const ushort ExposureTime = 0x829A;
    private const ushort FNumber = 0x829D;
    private const ushort Iso = 0x8827;
    private const ushort DateTimeOriginal = 0x9003;
    private const ushort FocalLength = 0x920A;
    private const ushort LensModel = 0xA434;

    private const ushort GpsLatitudeRef = 1;
    private const ushort GpsLatitude = 2;
    private const ushort GpsLongitudeRef = 3;
    private const ushort GpsLongitude = 4;

    /// <param name="block">
    /// The TIFF structure, starting at its byte-order mark. A leading <c>Exif\0\0</c>, which a
    /// JPEG's APP1 segment and some WebP files carry, is skipped.
    /// </param>
    public static ExifFacts? Read(ReadOnlySpan<byte> block)
    {
        if (block.Length >= 6 && block[..6].SequenceEqual("Exif\0\0"u8))
        {
            block = block[6..];
        }

        if (block.Length < 8)
        {
            return null;
        }

        bool little;

        if (block[0] == (byte)'I' && block[1] == (byte)'I')
        {
            little = true;
        }
        else if (block[0] == (byte)'M' && block[1] == (byte)'M')
        {
            little = false;
        }
        else
        {
            return null;
        }

        var tiff = new Tiff(block.ToArray(), little);

        if (tiff.UInt16(2) != 42)
        {
            return null;
        }

        Dictionary<ushort, Entry> ifd0 = tiff.Directory(tiff.UInt32(4));
        Dictionary<ushort, Entry> exif = ifd0.TryGetValue(ExifPointer, out Entry e) ? tiff.Directory(e.Value) : [];
        Dictionary<ushort, Entry> gps = ifd0.TryGetValue(GpsPointer, out Entry g) ? tiff.Directory(g.Value) : [];

        var photo = new List<ImageFact>();

        string? make = tiff.Text(ifd0, Make);
        string? model = tiff.Text(ifd0, Model);

        // "Canon Canon EOS R5" reads badly, and many makers repeat themselves in the model.
        string? camera = model is null ? make
            : make is null || model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model
            : $"{make} {model}";

        Add(photo, "Camera", camera);
        Add(photo, "Lens", tiff.Text(exif, LensModel));
        Add(photo, "Date taken", Taken(tiff.Text(exif, DateTimeOriginal)));
        Add(photo, "Exposure", Exposure(tiff, exif));
        Add(photo, "Focal length", tiff.Rational(exif, FocalLength) is { } focal
            ? string.Create(CultureInfo.CurrentCulture, $"{focal:0.#} mm")
            : null);

        int? orientation = tiff.Short(ifd0, OrientationTag) is { } o and >= 1 and <= 8 ? o : null;
        Add(photo, "Rotation", orientation is { } turn and not 1 ? Rotation(turn) : null);

        Add(photo, "Location", Location(tiff, gps));

        return new ExifFacts(Resolution(tiff, ifd0), orientation, photo);
    }

    private static void Add(List<ImageFact> facts, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            facts.Add(new ImageFact(label, value.Trim()));
        }
    }

    /// <summary>In dots per inch, whichever unit it was written in; null for "no unit", which records only a shape.</summary>
    private static (double, double)? Resolution(Tiff tiff, Dictionary<ushort, Entry> ifd0)
    {
        if (tiff.Rational(ifd0, XResolution) is not { } x || tiff.Rational(ifd0, YResolution) is not { } y
            || x <= 0 || y <= 0)
        {
            return null;
        }

        return (tiff.Short(ifd0, ResolutionUnit) ?? 2) switch
        {
            2 => (x, y),
            3 => (x * 2.54, y * 2.54),
            _ => null,
        };
    }

    /// <summary>"2024:06:01 14:03:22" as the reader's own date and time.</summary>
    private static string? Taken(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return DateTime.TryParseExact(
            value.Trim('\0', ' '),
            "yyyy:MM:dd HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime taken)
                ? taken.ToString("f", CultureInfo.CurrentCulture)
                : value;
    }

    /// <summary>"1/125 s, f/2.8, ISO 200", from whichever of the three are there.</summary>
    private static string? Exposure(Tiff tiff, Dictionary<ushort, Entry> exif)
    {
        var parts = new List<string>();

        if (tiff.RationalParts(exif, ExposureTime) is { } time && time.Numerator > 0 && time.Denominator > 0)
        {
            double seconds = (double)time.Numerator / time.Denominator;

            parts.Add(seconds >= 1
                ? string.Create(CultureInfo.CurrentCulture, $"{seconds:0.#} s")
                : string.Create(CultureInfo.CurrentCulture, $"1/{Math.Round(1 / seconds):0} s"));
        }

        if (tiff.Rational(exif, FNumber) is { } f and > 0)
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"f/{f:0.#}"));
        }

        if (tiff.Short(exif, Iso) is { } iso and > 0)
        {
            parts.Add(string.Create(CultureInfo.CurrentCulture, $"ISO {iso}"));
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string Rotation(int orientation) => orientation switch
    {
        2 => "Mirrored",
        3 => "Turned 180°",
        4 => "Mirrored, turned 180°",
        5 => "Mirrored, turned 90° left",
        6 => "Turned 90° right",
        7 => "Mirrored, turned 90° right",
        8 => "Turned 90° left",
        _ => "None",
    };

    /// <summary>Plain decimal coordinates, never a link: opening a map would be a web request nobody asked for.</summary>
    private static string? Location(Tiff tiff, Dictionary<ushort, Entry> gps)
    {
        if (Degrees(tiff, gps, GpsLatitude) is not { } latitude
            || Degrees(tiff, gps, GpsLongitude) is not { } longitude)
        {
            return null;
        }

        string north = tiff.Text(gps, GpsLatitudeRef) is { } n && n.StartsWith('S') ? "S" : "N";
        string east = tiff.Text(gps, GpsLongitudeRef) is { } w && w.StartsWith('W') ? "W" : "E";

        return string.Create(CultureInfo.InvariantCulture, $"{latitude:0.000000}° {north}, {longitude:0.000000}° {east}");
    }

    /// <summary>Degrees, minutes and seconds, three rationals, as one decimal number.</summary>
    private static double? Degrees(Tiff tiff, Dictionary<ushort, Entry> gps, ushort tag)
    {
        if (!gps.TryGetValue(tag, out Entry entry) || entry.Type != 5 || entry.Count < 3)
        {
            return null;
        }

        double? d = tiff.RationalAt(entry.Value);
        double? m = tiff.RationalAt(entry.Value + 8);
        double? s = tiff.RationalAt(entry.Value + 16);

        return d is null ? null : d + ((m ?? 0) / 60) + ((s ?? 0) / 3600);
    }

    /// <summary>One directory entry; <see cref="Value"/> is the value itself when it fits in four bytes, else where it is.</summary>
    private readonly record struct Entry(ushort Type, uint Count, uint Value, int ValueAt);

    /// <summary>The structure as bytes and a byte order, with every read checked against its end.</summary>
    private sealed class Tiff(byte[] bytes, bool little)
    {
        /// <summary>A directory bigger than this is damage, not a picture's metadata.</summary>
        private const int MaximumEntries = 1000;

        public ushort UInt16(long at) =>
            at >= 0 && at + 2 <= bytes.Length
                ? little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan((int)at))
                : (ushort)0;

        public uint UInt32(long at) =>
            at >= 0 && at + 4 <= bytes.Length
                ? little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan((int)at))
                : 0u;

        public Dictionary<ushort, Entry> Directory(uint offset)
        {
            var entries = new Dictionary<ushort, Entry>();

            if (offset < 8 || offset + 2 > bytes.Length)
            {
                return entries;
            }

            int count = UInt16(offset);

            if (count > MaximumEntries)
            {
                return entries;
            }

            for (int i = 0; i < count; i++)
            {
                long at = offset + 2 + (12L * i);

                if (at + 12 > bytes.Length)
                {
                    break;
                }

                ushort tag = UInt16(at);
                ushort type = UInt16(at + 2);
                uint n = UInt32(at + 4);

                // A short held in the value field sits in its first two bytes, whichever the order.
                uint value = type == 3 && n == 1 ? UInt16(at + 8) : UInt32(at + 8);

                entries.TryAdd(tag, new Entry(type, n, value, (int)(at + 8)));
            }

            return entries;
        }

        public int? Short(Dictionary<ushort, Entry> directory, ushort tag) =>
            directory.TryGetValue(tag, out Entry entry) && entry.Count >= 1
                ? entry.Type switch
                {
                    3 => entry.Count == 1 ? (int)entry.Value : UInt16(entry.Value),
                    4 => (int)Math.Min(int.MaxValue, entry.Value),
                    _ => null,
                }
                : null;

        public string? Text(Dictionary<ushort, Entry> directory, ushort tag)
        {
            if (!directory.TryGetValue(tag, out Entry entry) || entry.Type != 2 || entry.Count == 0 || entry.Count > 4096)
            {
                return null;
            }

            long at = entry.Count <= 4 ? entry.ValueAt : entry.Value;

            if (at < 0 || at + entry.Count > bytes.Length)
            {
                return null;
            }

            string text = Encoding.UTF8.GetString(bytes, (int)at, (int)entry.Count).TrimEnd('\0', ' ');

            return text.Length == 0 ? null : text;
        }

        public (uint Numerator, uint Denominator)? RationalParts(Dictionary<ushort, Entry> directory, ushort tag) =>
            directory.TryGetValue(tag, out Entry entry) && entry.Type is 5 or 10 && entry.Value + 8 <= bytes.Length
                ? (UInt32(entry.Value), UInt32(entry.Value + 4))
                : null;

        public double? Rational(Dictionary<ushort, Entry> directory, ushort tag) =>
            directory.TryGetValue(tag, out Entry entry) && entry.Type is 5 or 10 ? RationalAt(entry.Value) : null;

        public double? RationalAt(long at)
        {
            if (at < 0 || at + 8 > bytes.Length)
            {
                return null;
            }

            uint denominator = UInt32(at + 4);

            return denominator == 0 ? null : (double)UInt32(at) / denominator;
        }
    }
}
