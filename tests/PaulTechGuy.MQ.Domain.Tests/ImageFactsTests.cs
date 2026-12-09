// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// What an image window's title and info panel say about a picture, read from its bytes: only
/// what the file records, never a default (docs/ImagePopout-Plan.md, R1).
/// </summary>
public sealed class ImageFactsTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public ImageFactsTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    public void Dispose() => CultureInfo.CurrentCulture = _culture;

    // ------------------------------------------------------------------ PNG

    [Fact]
    public void A_png_that_records_no_resolution_has_no_dpi()
    {
        ImageFacts facts = ImageFactsReader.Read(Png(40, 20, depth: 8, colorType: 2));

        facts.Format.ShouldBe("PNG");
        facts.Width.ShouldBe(40);
        facts.Height.ShouldBe(20);
        facts.Dpi.ShouldBeNull();
        facts.DpiText.ShouldBeNull();
        facts.ColorDepth.ShouldBe("24-bit color");
        facts.HasTransparency.ShouldBe(false);
        facts.Frames.ShouldBeNull();
    }

    [Fact]
    public void A_png_resolution_in_meters_is_its_dpi() =>
        ImageFactsReader.Read(Png(4, 4, 8, 2, Chunk("pHYs", Phys(5669, 5669, unit: 1)))).DpiText.ShouldBe("144 DPI");

    [Fact]
    public void A_png_that_records_only_a_pixel_shape_has_no_dpi() =>
        ImageFactsReader.Read(Png(4, 4, 8, 2, Chunk("pHYs", Phys(1, 1, unit: 0)))).Dpi.ShouldBeNull();

    [Fact]
    public void Two_different_resolutions_are_both_given() =>
        ImageFactsReader.Read(Png(4, 4, 8, 2, Chunk("pHYs", Phys(2835, 5669, unit: 1)))).DpiText.ShouldBe("72 × 144 DPI");

    [Fact]
    public void A_png_with_alpha_is_32_bit_and_see_through()
    {
        ImageFacts facts = ImageFactsReader.Read(Png(4, 4, depth: 8, colorType: 6));

        facts.ColorDepth.ShouldBe("32-bit color");
        facts.HasTransparency.ShouldBe(true);
    }

    [Fact]
    public void An_indexed_png_with_a_transparency_chunk_is_see_through()
    {
        ImageFacts facts = ImageFactsReader.Read(Png(4, 4, 8, 3, Chunk("tRNS", [0])));

        facts.ColorDepth.ShouldBe("8-bit indexed color");
        facts.HasTransparency.ShouldBe(true);
    }

    [Fact]
    public void An_animated_png_counts_its_frames() =>
        ImageFactsReader.Read(Png(4, 4, 8, 6, Chunk("acTL", BigEndian32(12, 0)))).Frames.ShouldBe(12);

    // ------------------------------------------------------------------ JPEG

    [Fact]
    public void A_jpeg_in_dots_per_inch()
    {
        ImageFacts facts = ImageFactsReader.Read(Jpeg(Jfif(unit: 1, 300, 300)));

        facts.Format.ShouldBe("JPEG");
        facts.Width.ShouldBe(64);
        facts.Height.ShouldBe(48);
        facts.DpiText.ShouldBe("300 DPI");
        facts.ColorDepth.ShouldBe("24-bit color");
        facts.HasTransparency.ShouldBe(false);
    }

    [Fact]
    public void A_jpeg_in_dots_per_centimeter() =>
        ImageFactsReader.Read(Jpeg(Jfif(unit: 2, 118, 118))).DpiText.ShouldBe("299.7 DPI");

    [Fact]
    public void A_jpeg_that_records_no_resolution_has_no_dpi() =>
        ImageFactsReader.Read(Jpeg(Jfif(unit: 0, 1, 1))).Dpi.ShouldBeNull();

    [Fact]
    public void Exif_gives_the_resolution_when_jfif_does_not()
    {
        byte[] exif = Exif(
            [Rational(0x011A, 72, 1), Rational(0x011B, 72, 1), Short(0x0128, 2)],
            [],
            []);

        ImageFactsReader.Read(Jpeg(Jfif(unit: 0, 1, 1), App1(exif))).DpiText.ShouldBe("72 DPI");
    }

    [Fact]
    public void A_photo_says_what_took_it_when_and_where()
    {
        byte[] exif = Exif(
            [Ascii(0x010F, "Apple"), Ascii(0x0110, "iPhone 15"), Short(0x0112, 6)],
            [
                Ascii(0x9003, "2024:06:01 14:03:22"),
                Rational(0x829A, 1, 125),
                Rational(0x829D, 28, 10),
                Short(0x8827, 200),
                Rational(0x920A, 43, 10),
                Ascii(0xA434, "iPhone 15 back camera"),
            ],
            [
                Ascii(1, "N"),
                Rationals(2, (47, 1), (36, 1), (2232, 100)),
                Ascii(3, "W"),
                Rationals(4, (122, 1), (19, 1), (5556, 100)),
            ]);

        ImageFacts facts = ImageFactsReader.Read(Jpeg(App1(exif)));

        Dictionary<string, string> photo = facts.Photo.ToDictionary(f => f.Label, f => f.Value);

        photo["Camera"].ShouldBe("Apple iPhone 15");
        photo["Lens"].ShouldBe("iPhone 15 back camera");
        photo["Date taken"].ShouldContain("2024");
        photo["Exposure"].ShouldBe("1/125 s, f/2.8, ISO 200");
        photo["Focal length"].ShouldBe("4.3 mm");
        photo["Rotation"].ShouldBe("Turned 90° right");
        photo["Location"].ShouldBe("47.606200° N, 122.332100° W");

        facts.Photo.Select(f => f.Label).ShouldBe(
            ["Camera", "Lens", "Date taken", "Exposure", "Focal length", "Rotation", "Location"]);
    }

    [Fact]
    public void A_maker_named_in_the_model_is_not_said_twice()
    {
        byte[] exif = Exif([Ascii(0x010F, "Canon"), Ascii(0x0110, "Canon EOS R5")], [], []);

        ImageFactsReader.Read(Jpeg(App1(exif))).Photo.Single(f => f.Label == "Camera").Value.ShouldBe("Canon EOS R5");
    }

    [Fact]
    public void A_quarter_turned_photo_is_shown_on_its_side()
    {
        ImageFacts facts = ImageFactsReader.Read(Jpeg(App1(Exif([Short(0x0112, 6)], [], []))));

        facts.Width.ShouldBe(64);
        facts.ShownWidth.ShouldBe(48);
        facts.ShownHeight.ShouldBe(64);
    }

    [Fact]
    public void A_big_endian_block_reads_the_same()
    {
        byte[] exif = Exif([Ascii(0x0110, "Model X"), Short(0x0112, 3)], [], [], littleEndian: false);

        ExifFacts facts = ExifReader.Read(exif).ShouldNotBeNull();

        facts.Orientation.ShouldBe(3);
        facts.Photo.Single(f => f.Label == "Camera").Value.ShouldBe("Model X");
    }

    // ------------------------------------------------------------------ the rest

    [Fact]
    public void An_animated_gif_counts_its_frames_and_its_transparency()
    {
        ImageFacts facts = ImageFactsReader.Read(Gif(frames: 3, transparent: true));

        facts.Format.ShouldBe("GIF");
        facts.Frames.ShouldBe(3);
        facts.HasTransparency.ShouldBe(true);
        facts.Dpi.ShouldBeNull();
    }

    [Fact]
    public void A_still_gif_has_no_frame_count() =>
        ImageFactsReader.Read(Gif(frames: 1, transparent: false)).Frames.ShouldBeNull();

    [Fact]
    public void A_bitmap_records_its_resolution_in_pixels_per_meter()
    {
        ImageFacts facts = ImageFactsReader.Read(Bmp(pixelsPerMeter: 3780, bits: 24));

        facts.DpiText.ShouldBe("96 DPI");
        facts.ColorDepth.ShouldBe("24-bit color");
    }

    [Fact]
    public void A_bitmap_that_records_none_has_no_dpi() =>
        ImageFactsReader.Read(Bmp(pixelsPerMeter: 0, bits: 8)).Dpi.ShouldBeNull();

    [Fact]
    public void An_animated_webp_counts_its_frames()
    {
        ImageFacts facts = ImageFactsReader.Read(Webp(frames: 4, alpha: true));

        facts.Format.ShouldBe("WebP");
        facts.Width.ShouldBe(30);
        facts.Height.ShouldBe(20);
        facts.Frames.ShouldBe(4);
        facts.HasTransparency.ShouldBe(true);
    }

    [Fact]
    public void An_svg_is_named_and_nothing_more()
    {
        ImageFacts facts = ImageFactsReader.Read("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8);

        facts.Format.ShouldBe("SVG");
        facts.Width.ShouldBeNull();
    }

    [Fact]
    public void Damaged_files_say_what_they_can_and_never_throw()
    {
        byte[] png = Png(4, 4, 8, 2, Chunk("pHYs", Phys(5669, 5669, 1)));

        for (int cut = 0; cut < png.Length; cut++)
        {
            Should.NotThrow(() => ImageFactsReader.Read(png.AsSpan(0, cut)));
        }

        byte[] jpeg = Jpeg(Jfif(1, 300, 300), App1(Exif([Ascii(0x0110, "X")], [Short(0x8827, 1)], [])));

        for (int cut = 0; cut < jpeg.Length; cut++)
        {
            Should.NotThrow(() => ImageFactsReader.Read(jpeg.AsSpan(0, cut)));
        }

        ImageFactsReader.Read([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17]).ShouldBe(ImageFacts.Unknown);
    }

    // ------------------------------------------------------------------ builders

    private static byte[] Png(int width, int height, byte depth, byte colorType, params byte[][] chunks)
    {
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = depth;
        ihdr[9] = colorType;

        IEnumerable<byte> all = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }
            .Concat(Chunk("IHDR", ihdr));

        foreach (byte[] chunk in chunks)
        {
            all = all.Concat(chunk);
        }

        return [.. all.Concat(Chunk("IEND", []))];
    }

    /// <summary>A chunk with a zero CRC: nothing here checks it.</summary>
    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] Phys(uint x, uint y, byte unit) => [.. BigEndian32(x, y), unit];

    private static byte[] BigEndian32(params uint[] values)
    {
        var bytes = new byte[4 * values.Length];

        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4 * i), values[i]);
        }

        return bytes;
    }

    /// <summary>SOI, the segments given, a three-component 64 × 48 frame header, EOI.</summary>
    private static byte[] Jpeg(params byte[][] segments)
    {
        byte[] sof = [0xFF, 0xC0, 0, 17, 8, 0, 48, 0, 64, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];

        IEnumerable<byte> all = new byte[] { 0xFF, 0xD8 };

        foreach (byte[] segment in segments)
        {
            all = all.Concat(segment);
        }

        return [.. all.Concat(sof).Concat(new byte[] { 0xFF, 0xD9 })];
    }

    private static byte[] Segment(byte marker, byte[] data)
    {
        var segment = new byte[4 + data.Length];
        segment[0] = 0xFF;
        segment[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(data.Length + 2));
        data.CopyTo(segment, 4);
        return segment;
    }

    private static byte[] Jfif(byte unit, ushort x, ushort y)
    {
        var data = new byte[14];
        "JFIF\0"u8.CopyTo(data);
        data[5] = 1;
        data[6] = 2;
        data[7] = unit;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), x);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), y);
        return Segment(0xE0, data);
    }

    private static byte[] App1(byte[] tiff) => Segment(0xE1, [.. "Exif\0\0"u8.ToArray(), .. tiff]);

    private sealed record Field(ushort Tag, ushort Type, uint Count, byte[] Data);

    private static Field Ascii(ushort tag, string text)
    {
        byte[] data = [.. Encoding.ASCII.GetBytes(text), 0];
        return new Field(tag, 2, (uint)data.Length, data);
    }

    private static Field Short(ushort tag, ushort value) => new(tag, 3, 1, [(byte)value, (byte)(value >> 8)]);

    private static Field Rational(ushort tag, uint numerator, uint denominator) =>
        Rationals(tag, (numerator, denominator));

    private static Field Rationals(ushort tag, params (uint N, uint D)[] values)
    {
        var data = new byte[8 * values.Length];

        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8 * i), values[i].N);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((8 * i) + 4), values[i].D);
        }

        return new Field(tag, 5, (uint)values.Length, data);
    }

    /// <summary>
    /// A TIFF block: IFD0, then the EXIF and GPS directories it points to when they have fields.
    /// Built little-endian and, for the big-endian case, rewritten field by field.
    /// </summary>
    private static byte[] Exif(Field[] ifd0, Field[] exif, Field[] gps, bool littleEndian = true)
    {
        var first = ifd0.ToList();

        if (exif.Length > 0)
        {
            first.Add(new Field(0x8769, 4, 1, new byte[4]));
        }

        if (gps.Length > 0)
        {
            first.Add(new Field(0x8825, 4, 1, new byte[4]));
        }

        List<Field>[] directories = [first, [.. exif], [.. gps]];

        // Where each directory starts, then its out-of-line data after it.
        var starts = new int[3];
        int at = 8;

        for (int d = 0; d < 3; d++)
        {
            if (directories[d].Count == 0)
            {
                continue;
            }

            starts[d] = at;
            at += 2 + (12 * directories[d].Count) + 4;
            at += directories[d].Where(f => f.Data.Length > 4).Sum(f => f.Data.Length + (f.Data.Length & 1));
        }

        var block = new byte[at];
        var w = new Writer(block, littleEndian);

        block[0] = block[1] = (byte)(littleEndian ? 'I' : 'M');
        w.U16(2, 42);
        w.U32(4, 8);

        for (int d = 0; d < 3; d++)
        {
            List<Field> fields = directories[d];

            if (fields.Count == 0)
            {
                continue;
            }

            int start = starts[d];
            int data = start + 2 + (12 * fields.Count) + 4;

            w.U16(start, (ushort)fields.Count);

            for (int i = 0; i < fields.Count; i++)
            {
                Field f = fields[i];
                int entry = start + 2 + (12 * i);

                w.U16(entry, f.Tag);
                w.U16(entry + 2, f.Type);
                w.U32(entry + 4, f.Count);

                if (f.Tag == 0x8769 && d == 0)
                {
                    w.U32(entry + 8, (uint)starts[1]);
                }
                else if (f.Tag == 0x8825 && d == 0)
                {
                    w.U32(entry + 8, (uint)starts[2]);
                }
                else if (f.Data.Length <= 4)
                {
                    w.Value(entry + 8, f);
                }
                else
                {
                    w.U32(entry + 8, (uint)data);
                    w.Value(data, f);
                    data += f.Data.Length + (f.Data.Length & 1);
                }
            }
        }

        return block;
    }

    /// <summary>Writes in the block's byte order. Field data is held little-endian and turned round here.</summary>
    private sealed class Writer(byte[] block, bool little)
    {
        public void U16(int at, ushort value)
        {
            if (little)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(block.AsSpan(at), value);
            }
        }

        public void U32(int at, uint value)
        {
            if (little)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(at), value);
            }
        }

        public void Value(int at, Field f)
        {
            switch (f.Type)
            {
                case 3:
                    U16(at, BinaryPrimitives.ReadUInt16LittleEndian(f.Data));
                    break;
                case 4:
                    U32(at, BinaryPrimitives.ReadUInt32LittleEndian(f.Data));
                    break;
                case 5:
                    for (int i = 0; i < f.Data.Length; i += 4)
                    {
                        U32(at + i, BinaryPrimitives.ReadUInt32LittleEndian(f.Data.AsSpan(i)));
                    }

                    break;
                default:
                    f.Data.CopyTo(block, at);
                    break;
            }
        }
    }

    private static byte[] Gif(int frames, bool transparent)
    {
        var bytes = new List<byte>();
        bytes.AddRange("GIF89a"u8.ToArray());
        bytes.AddRange([10, 0, 10, 0, 0, 0, 0]);

        for (int i = 0; i < frames; i++)
        {
            bytes.AddRange([0x21, 0xF9, 4, (byte)(transparent ? 1 : 0), 0, 0, 0, 0]);
            bytes.AddRange([0x2C, 0, 0, 0, 0, 10, 0, 10, 0, 0]);
            bytes.AddRange([2, 2, 0x4C, 0x01, 0]);
        }

        bytes.Add(0x3B);

        return [.. bytes];
    }

    private static byte[] Bmp(int pixelsPerMeter, ushort bits)
    {
        var bytes = new byte[54];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 16);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), bits);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(38), pixelsPerMeter);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(42), pixelsPerMeter);
        return bytes;
    }

    private static byte[] Webp(int frames, bool alpha)
    {
        var body = new List<byte>();

        // VP8X: flags, three reserved bytes, canvas width and height less one, 24-bit each.
        byte flags = (byte)((alpha ? 0x10 : 0) | (frames > 1 ? 0x02 : 0));
        body.AddRange(WebpChunk("VP8X", [flags, 0, 0, 0, 29, 0, 0, 19, 0, 0]));
        body.AddRange(WebpChunk("ANIM", [0, 0, 0, 0, 0, 0]));

        for (int i = 0; i < frames; i++)
        {
            body.AddRange(WebpChunk("ANMF", new byte[16]));
        }

        var riff = new List<byte>();
        riff.AddRange("RIFF"u8.ToArray());
        riff.AddRange(BitConverter.GetBytes((uint)(body.Count + 4)));
        riff.AddRange("WEBP"u8.ToArray());
        riff.AddRange(body);

        return [.. riff];
    }

    private static byte[] WebpChunk(string type, byte[] data)
    {
        var chunk = new List<byte>();
        chunk.AddRange(Encoding.ASCII.GetBytes(type));
        chunk.AddRange(BitConverter.GetBytes((uint)data.Length));
        chunk.AddRange(data);

        if ((data.Length & 1) == 1)
        {
            chunk.Add(0);
        }

        return [.. chunk];
    }
}
