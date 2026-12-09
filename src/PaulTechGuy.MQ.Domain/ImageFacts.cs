// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What a picture's bytes say about it, for an image window's title and info panel
/// (docs/ImagePopout-Plan.md, section 4.5). Every member is null when the file does not record
/// it, and that is the point: nothing here is a default dressed up as a fact.
/// </summary>
/// <param name="Format">PNG, JPEG, GIF, BMP, WebP, AVIF or SVG; null for bytes that are none of these.</param>
/// <param name="Width">The stored pixel width; for the size a viewer shows, see <see cref="ShownWidth"/>.</param>
/// <param name="Dpi">The resolution the file records, in dots per inch, X then Y. Never a default (R1).</param>
/// <param name="ColorDepth">"24-bit color", "8-bit grayscale" and the like.</param>
/// <param name="HasTransparency">Whether the format says the picture can be see-through.</param>
/// <param name="Frames">How many frames an animation has; null for a still picture.</param>
/// <param name="Orientation">EXIF orientation 1 to 8, when recorded.</param>
/// <param name="Photo">Camera, lens, date taken, exposure, rotation, location, as recorded.</param>
public sealed record ImageFacts(
    string? Format,
    int? Width,
    int? Height,
    (double X, double Y)? Dpi,
    string? ColorDepth,
    bool? HasTransparency,
    int? Frames,
    int? Orientation,
    IReadOnlyList<ImageFact> Photo)
{
    /// <summary>Nothing known: what an unreadable file gets.</summary>
    public static ImageFacts Unknown { get; } = new(null, null, null, null, null, null, null, null, []);

    /// <summary>Orientations 5 to 8 turn the picture a quarter, so the width shown is the height stored.</summary>
    private bool IsQuarterTurned => Orientation is >= 5 and <= 8;

    public int? ShownWidth => IsQuarterTurned ? Height : Width;

    public int? ShownHeight => IsQuarterTurned ? Width : Height;

    /// <summary>"144 DPI", or "72 × 144 DPI" for the rare picture whose two differ; null when none is recorded.</summary>
    public string? DpiText =>
        Dpi is not { } dpi
            ? null
            : Math.Abs(dpi.X - dpi.Y) < 0.5
                ? string.Create(CultureInfo.CurrentCulture, $"{dpi.X:0.#} DPI")
                : string.Create(CultureInfo.CurrentCulture, $"{dpi.X:0.#} × {dpi.Y:0.#} DPI");
}

/// <summary>
/// Reads <see cref="ImageFacts"/> from a picture's bytes, without decoding it.
///
/// Read here, from each format's own fields, rather than asked of Windows' decoder, for one
/// reason above the rest: the decoder reports 96 DPI for a PNG and 72 for a JPEG that record no
/// resolution at all, and a title saying "96 DPI" about a file that says nothing would be
/// stating a fact the file does not hold (R1). Every read is bounded by the bytes given; a
/// damaged header yields what was read before the damage.
/// </summary>
public static class ImageFactsReader
{
    private const double InchesPerMeter = 0.0254;

    public static ImageFacts Read(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return ImageFileTypes.ExtensionFor(bytes) switch
            {
                ".png" => Png(bytes),
                ".jpg" => Jpeg(bytes),
                ".gif" => Gif(bytes),
                ".bmp" => Bmp(bytes),
                ".webp" => Webp(bytes),
                ".avif" => Sized("AVIF", bytes),
                ".svg" => ImageFacts.Unknown with { Format = "SVG" },
                _ => ImageFacts.Unknown,
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            // A length field that promised more than was there. What follows is not trusted.
            return ImageFacts.Unknown with { Format = Name(ImageFileTypes.ExtensionFor(bytes)) };
        }
    }

    private static string? Name(string? extension) => extension switch
    {
        ".png" => "PNG",
        ".jpg" => "JPEG",
        ".gif" => "GIF",
        ".bmp" => "BMP",
        ".webp" => "WebP",
        ".avif" => "AVIF",
        ".svg" => "SVG",
        _ => null,
    };

    private static ImageFacts Sized(string format, ReadOnlySpan<byte> bytes) =>
        ImageDimensions.Read(bytes) is { } size
            ? ImageFacts.Unknown with { Format = format, Width = (int)size.Width, Height = (int)size.Height }
            : ImageFacts.Unknown with { Format = format };

    // ------------------------------------------------------------------ PNG

    /// <summary>
    /// IHDR for the size, depth and color type; pHYs for the resolution, only when its unit is the
    /// meter (unit 0 records a pixel shape, not a size); tRNS for transparency in a picture whose
    /// color type has none; acTL for an animation's frames; eXIf for photo details.
    /// </summary>
    private static ImageFacts Png(ReadOnlySpan<byte> bytes)
    {
        ImageFacts facts = Sized("PNG", bytes);

        if (bytes.Length < 33)
        {
            return facts;
        }

        int depth = bytes[24];
        int colorType = bytes[25];

        (int channels, string kind, bool alpha) = colorType switch
        {
            0 => (1, "grayscale", false),
            2 => (3, "color", false),
            3 => (1, "indexed color", false),
            4 => (2, "grayscale", true),
            6 => (4, "color", true),
            _ => (0, string.Empty, false),
        };

        (double, double)? dpi = null;
        bool transparent = alpha;
        int? frames = null;
        ExifFacts? exif = null;

        int at = 8;

        while (at + 12 <= bytes.Length)
        {
            int length = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]));
            ReadOnlySpan<byte> type = bytes.Slice(at + 4, 4);

            if (length < 0 || at + 12L + length > bytes.Length)
            {
                break;
            }

            ReadOnlySpan<byte> data = bytes.Slice(at + 8, length);

            if (type.SequenceEqual("pHYs"u8) && length >= 9 && data[8] == 1)
            {
                double x = BinaryPrimitives.ReadUInt32BigEndian(data) * InchesPerMeter;
                double y = BinaryPrimitives.ReadUInt32BigEndian(data[4..]) * InchesPerMeter;

                if (x > 0 && y > 0)
                {
                    dpi = (x, y);
                }
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                transparent = true;
            }
            else if (type.SequenceEqual("acTL"u8) && length >= 4)
            {
                int count = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(data));
                frames = count > 1 ? count : null;
            }
            else if (type.SequenceEqual("eXIf"u8))
            {
                exif = ExifReader.Read(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                break;
            }

            at += 12 + length;
        }

        string? colorDepth = channels == 0
            ? null
            : colorType == 3
                ? string.Create(CultureInfo.InvariantCulture, $"{depth}-bit {kind}")
                : string.Create(CultureInfo.InvariantCulture, $"{depth * channels}-bit {kind}");

        return facts with
        {
            Dpi = dpi ?? exif?.Resolution,
            ColorDepth = colorDepth,
            HasTransparency = transparent,
            Frames = frames,
            Orientation = exif?.Orientation,
            Photo = exif?.Photo ?? [],
        };
    }

    // ------------------------------------------------------------------ JPEG

    /// <summary>
    /// APP0 (JFIF) for a resolution in dots per inch or per centimeter - unit 0 records only a
    /// pixel shape - and APP1 (EXIF) for photo details and, when JFIF said nothing, the
    /// resolution. The frame header gives the components, which is the color depth.
    /// </summary>
    private static ImageFacts Jpeg(ReadOnlySpan<byte> bytes)
    {
        ImageFacts facts = Sized("JPEG", bytes);

        (double, double)? jfif = null;
        ExifFacts? exif = null;
        string? colorDepth = null;

        int at = 2;

        while (at + 4 <= bytes.Length)
        {
            if (bytes[at] != 0xFF)
            {
                break;
            }

            byte marker = bytes[at + 1];

            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                at += 2;
                continue;
            }

            // Start of scan, or end of image: everything worth reading came before it.
            if (marker is 0xDA or 0xD9)
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(at + 2)..]);

            if (length < 2 || at + 2 + length > bytes.Length)
            {
                break;
            }

            ReadOnlySpan<byte> data = bytes.Slice(at + 4, length - 2);

            if (marker == 0xE0 && data.Length >= 12 && data[..5].SequenceEqual("JFIF\0"u8))
            {
                int unit = data[7];
                int x = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
                int y = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);

                if (x > 0 && y > 0)
                {
                    jfif = unit switch
                    {
                        1 => (x, y),
                        2 => (x * 2.54, y * 2.54),
                        _ => null,
                    };
                }
            }
            else if (marker == 0xE1 && exif is null && data.Length >= 6 && data[..6].SequenceEqual("Exif\0\0"u8))
            {
                exif = ExifReader.Read(data);
            }
            else if (marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7)
                or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF))
            {
                if (data.Length >= 6)
                {
                    int precision = data[0];

                    colorDepth = data[5] switch
                    {
                        1 => string.Create(CultureInfo.InvariantCulture, $"{precision}-bit grayscale"),
                        3 => string.Create(CultureInfo.InvariantCulture, $"{precision * 3}-bit color"),
                        4 => string.Create(CultureInfo.InvariantCulture, $"{precision * 4}-bit CMYK"),
                        _ => null,
                    };
                }
            }

            at += 2 + length;
        }

        return facts with
        {
            Dpi = jfif ?? exif?.Resolution,
            ColorDepth = colorDepth,
            HasTransparency = false,
            Orientation = exif?.Orientation,
            Photo = exif?.Photo ?? [],
        };
    }

    // ------------------------------------------------------------------ GIF

    /// <summary>
    /// GIF records no resolution. Its frames are counted by walking the blocks, and a graphic
    /// control extension with its transparency flag set makes the picture see-through.
    /// </summary>
    private static ImageFacts Gif(ReadOnlySpan<byte> bytes)
    {
        ImageFacts facts = Sized("GIF", bytes) with { ColorDepth = "8-bit indexed color" };

        if (bytes.Length < 13)
        {
            return facts;
        }

        int at = 13;

        if ((bytes[10] & 0x80) != 0)
        {
            at += 3 * (1 << ((bytes[10] & 0x07) + 1));
        }

        int frames = 0;
        bool transparent = false;

        while (at < bytes.Length)
        {
            byte block = bytes[at];

            if (block == 0x3B)
            {
                break;
            }

            if (block == 0x21 && at + 1 < bytes.Length)
            {
                // A graphic control extension: four bytes of data, the first carrying the flag.
                if (bytes[at + 1] == 0xF9 && at + 3 < bytes.Length && (bytes[at + 3] & 0x01) != 0)
                {
                    transparent = true;
                }

                at = SkipSubBlocks(bytes, at + 2);
            }
            else if (block == 0x2C && at + 10 <= bytes.Length)
            {
                frames++;

                byte packed = bytes[at + 9];
                at += 10;

                if ((packed & 0x80) != 0)
                {
                    at += 3 * (1 << ((packed & 0x07) + 1));
                }

                // The LZW minimum code size, then the picture's data.
                at = SkipSubBlocks(bytes, at + 1);
            }
            else
            {
                break;
            }
        }

        return facts with
        {
            HasTransparency = transparent,
            Frames = frames > 1 ? frames : null,
        };
    }

    /// <summary>Past a run of length-prefixed sub-blocks and the zero that ends them.</summary>
    private static int SkipSubBlocks(ReadOnlySpan<byte> bytes, int at)
    {
        while (at < bytes.Length)
        {
            int size = bytes[at];
            at += 1 + size;

            if (size == 0)
            {
                break;
            }
        }

        return at;
    }

    // ------------------------------------------------------------------ BMP

    /// <summary>
    /// The info header's pixels per meter, zero meaning "not recorded", and its bits per pixel.
    /// A 32-bit bitmap may carry alpha or merely padding, so its transparency is left unknown.
    /// </summary>
    private static ImageFacts Bmp(ReadOnlySpan<byte> bytes)
    {
        ImageFacts facts = Sized("BMP", bytes);

        if (bytes.Length < 46)
        {
            return facts;
        }

        int bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]);
        int x = BinaryPrimitives.ReadInt32LittleEndian(bytes[38..]);
        int y = BinaryPrimitives.ReadInt32LittleEndian(bytes[42..]);

        return facts with
        {
            Dpi = x > 0 && y > 0 ? (x * InchesPerMeter, y * InchesPerMeter) : null,
            ColorDepth = bits switch
            {
                <= 8 and > 0 => string.Create(CultureInfo.InvariantCulture, $"{bits}-bit indexed color"),
                > 8 => string.Create(CultureInfo.InvariantCulture, $"{bits}-bit color"),
                _ => null,
            },
            HasTransparency = bits == 32 ? null : false,
        };
    }

    // ------------------------------------------------------------------ WebP

    /// <summary>
    /// WebP records no resolution of its own. Its extended header flags alpha and animation,
    /// each animation frame is a chunk of its own, and an EXIF chunk carries photo details.
    /// </summary>
    private static ImageFacts Webp(ReadOnlySpan<byte> bytes)
    {
        ImageFacts facts = Sized("WebP", bytes);

        bool? transparent = null;
        int frames = 0;
        ExifFacts? exif = null;

        int at = 12;

        while (at + 8 <= bytes.Length)
        {
            ReadOnlySpan<byte> type = bytes.Slice(at, 4);
            int length = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]));

            if (length < 0 || at + 8L + length > bytes.Length)
            {
                break;
            }

            ReadOnlySpan<byte> data = bytes.Slice(at + 8, length);

            if (type.SequenceEqual("VP8X"u8) && length >= 1)
            {
                transparent = (data[0] & 0x10) != 0;
            }
            else if (type.SequenceEqual("VP8 "u8))
            {
                transparent ??= false;
            }
            else if (type.SequenceEqual("VP8L"u8) && length >= 5)
            {
                // The lossless header's alpha hint, the top bit of the fourth packed byte.
                transparent ??= (data[4] & 0x10) != 0;
            }
            else if (type.SequenceEqual("ANMF"u8))
            {
                frames++;
            }
            else if (type.SequenceEqual("EXIF"u8))
            {
                exif = ExifReader.Read(data);
            }

            // Chunks are padded to an even length.
            at += 8 + length + (length & 1);
        }

        return facts with
        {
            Dpi = exif?.Resolution,
            ColorDepth = transparent == true ? "32-bit color" : "24-bit color",
            HasTransparency = transparent,
            Frames = frames > 1 ? frames : null,
            Orientation = exif?.Orientation,
            Photo = exif?.Photo ?? [],
        };
    }
}
