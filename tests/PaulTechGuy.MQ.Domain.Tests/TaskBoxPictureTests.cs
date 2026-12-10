// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.IO.Compression;
using PaulTechGuy.MQ.Domain;
using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// The task box picture, read back pixel by pixel: the places that must be paint, the places
/// that must be transparent, and the color the paint is.
/// </summary>
public sealed class TaskBoxPictureTests
{
    private const string Ocean = "#1f7fb5";

    [Fact]
    public void It_is_a_square_png_of_the_stated_size()
    {
        byte[] png = TaskBoxPicture.Png(true, Ocean);

        ImageDimensions.Read(png).ShouldBe(((uint)TaskBoxPicture.PixelSize, (uint)TaskBoxPicture.PixelSize));
    }

    [Fact]
    public void A_ticked_box_is_filled_with_the_color_and_the_tick_is_cut_out()
    {
        Pixels box = Pixels.Of(TaskBoxPicture.Png(true, Ocean));

        // Inside the fill, clear of the tick: the color, fully opaque.
        box.At(0.5, 0.15).ShouldBe((0x1f, 0x7f, 0xb5, 255));

        // On the tick's corner, the bottom of the V: transparent, so the page shows through.
        box.Alpha(6.5 / 16 + 0.012, 11.5 / 16 - 0.03).ShouldBeLessThan(20);

        // The rounded corner leaves the very corner pixel empty.
        box.Alpha(0, 0).ShouldBe(0);
    }

    [Fact]
    public void An_unticked_box_is_an_outline_and_nothing_inside()
    {
        Pixels box = Pixels.Of(TaskBoxPicture.Png(false, Ocean));

        box.Alpha(0.5, 0.5).ShouldBe(0);
        box.Alpha(0.5, 0.02).ShouldBe(255);
        box.Alpha(0.02, 0.5).ShouldBe(255);
    }

    [Fact]
    public void A_color_that_is_not_rrggbb_is_refused() =>
        Should.Throw<ArgumentException>(() => TaskBoxPicture.Png(true, "rgb(0,0,0)"));

    [Fact]
    public void The_clipboard_placeholder_becomes_the_picture_at_its_size()
    {
        string html = TaskBoxPictures.Substitute(
            "<p><img data-mq-task-box=\"ticked\" data-mq-task-color=\"#1f7fb5\" width=\"17\" height=\"17\" alt=\"Done\" style=\"margin:0\"> Ship it</p>");

        string expected = "data:image/png;base64," + Convert.ToBase64String(TaskBoxPicture.Png(true, Ocean));

        html.ShouldContain($"src=\"{expected}\"");
        html.ShouldContain("width=\"17\" height=\"17\"");
        html.ShouldContain("alt=\"Done\"");
        html.ShouldNotContain("data-mq-task");
        html.ShouldContain("/><span style='mso-spacerun:yes'>&nbsp; </span>");
    }

    [Fact]
    public void A_placeholder_without_a_readable_color_falls_back_to_the_character() =>
        TaskBoxPictures.Substitute("<img data-mq-task-box=\"open\" data-mq-task-color=\"\" width=\"16\" height=\"16\">")
            .ShouldBe("☐");

    [Fact]
    public void Markup_without_task_boxes_is_left_alone()
    {
        const string html = "<p><img src=\"a.png\" alt=\"A\"></p>";

        TaskBoxPictures.Substitute(html).ShouldBeSameAs(html);
    }

    /// <summary>An RGBA PNG with no filtering, decoded as the encoder wrote it.</summary>
    private sealed class Pixels
    {
        private readonly byte[] _rows;
        private readonly int _size;

        private Pixels(byte[] rows, int size)
        {
            _rows = rows;
            _size = size;
        }

        public static Pixels Of(byte[] png)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
            using var data = new MemoryStream();
            int at = 8;

            while (at < png.Length)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
                string type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);

                if (type == "IDAT")
                {
                    data.Write(png, at + 8, length);
                }

                at += 12 + length;
            }

            data.Position = 0;
            using var zlib = new ZLibStream(data, CompressionMode.Decompress);
            using var rows = new MemoryStream();
            zlib.CopyTo(rows);

            return new Pixels(rows.ToArray(), size);
        }

        /// <summary>The pixel at a fraction of the way across and down.</summary>
        public (int R, int G, int B, int A) At(double x, double y)
        {
            int px = Math.Min((int)(x * _size), _size - 1);
            int py = Math.Min((int)(y * _size), _size - 1);
            int i = (py * ((_size * 4) + 1)) + 1 + (px * 4);

            return (_rows[i], _rows[i + 1], _rows[i + 2], _rows[i + 3]);
        }

        public int Alpha(double x, double y) => At(x, y).A;
    }
}
