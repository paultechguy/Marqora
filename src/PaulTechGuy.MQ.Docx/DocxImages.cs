// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Drawing.Wordprocessing;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Domain;
using A = DocumentFormat.OpenXml.Drawing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace PaulTechGuy.MQ.Docx;

/// <summary>
/// Puts pictures into the document.
///
/// Three things about a Word picture are easy to get wrong and produce a file that opens with
/// nothing visible in it. The drawing has to state its size twice, in two different elements,
/// and the two have to agree. Every drawing needs an id that is unique across the whole
/// document and is not zero. And the image bytes live in their own part, referred to by a
/// relationship id that is scoped to the part doing the referring - so the same picture used
/// in the body and in a header needs a relationship in each.
/// </summary>
internal sealed class DocxImages
{
    private readonly RelationshipOwner _owner;
    private readonly DocumentImages _images;
    private readonly ExportReport _report;
    private readonly ILogger _logger;

    /// <summary>The text column's height: no picture is drawn taller than one page.</summary>
    private readonly int _maximumHeightTwips;

    /// <summary>
    /// Resolved path, or hash of the bytes, to the image part, so a picture used twice is
    /// stored once. The part rather than a relationship id: an id belongs to the part that
    /// declared it, and the second use may be in a footnote. See <see cref="RelationshipOwner"/>.
    /// </summary>
    private readonly Dictionary<string, ImagePart> _parts =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared by the body, and by anything else that ever draws: a repeated drawing id is one
    /// of the reliable ways to make Word call a document damaged, and zero is not allowed.
    /// </summary>
    private uint _nextDrawingId = 1;

    public DocxImages(
        RelationshipOwner owner,
        DocumentImages images,
        ExportReport report,
        int maximumHeightTwips,
        ILogger logger)
    {
        _owner = owner;
        _images = images;
        _report = report;
        _maximumHeightTwips = maximumHeightTwips;
        _logger = logger;
    }

    /// <summary>
    /// The picture as a run, or null when it could not be embedded - in which case the caller
    /// writes the alt text instead and the reason has already been recorded.
    /// </summary>
    /// <param name="requested">
    /// The size the document asked for, in CSS pixels - Pandoc's <c>{width=64px}</c>, or an
    /// <c>&lt;img width&gt;</c> - with either side left out to keep the picture's proportions.
    /// Without it a 1-pixel image asked to show at 64 went into Word one pixel wide.
    /// </param>
    public Run? TryBuild(
        string url,
        string altText,
        int maximumWidthTwips,
        int sourceLine,
        (uint? Width, uint? Height) requested = default)
    {
        _requested = requested;

        try
        {
            return TryBuildAsked(url, altText, maximumWidthTwips, sourceLine);
        }
        finally
        {
            _requested = default;
        }
    }

    /// <summary>The size asked of the picture being built; see <see cref="TryBuild"/>.</summary>
    private (uint? Width, uint? Height) _requested;

    /// <summary>
    /// The picture's own size, or the size the document asked for where it asked. One side
    /// asked for takes the other from the picture's proportions, as a browser does.
    /// </summary>
    private (uint Width, uint Height)? Requested((uint Width, uint Height)? natural)
    {
        (uint? width, uint? height) = _requested;

        if (width is null && height is null)
        {
            return natural;
        }

        if (width is { } w && height is { } h)
        {
            return (w, h);
        }

        if (natural is not { Width: > 0, Height: > 0 } size)
        {
            return width is { } only ? (only, only) : (height!.Value, height.Value);
        }

        return width is { } asked
            ? (asked, (uint)Math.Max(1, Math.Round(asked * (size.Height / (double)size.Width))))
            : ((uint)Math.Max(1, Math.Round(height!.Value * (size.Width / (double)size.Height))), height.Value);
    }

    private Run? TryBuildAsked(string url, string altText, int maximumWidthTwips, int sourceLine)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        // A remote image cannot be fetched: Marqora makes no network calls at runtime, which
        // is a property of the product rather than an omission. The preview cannot load one
        // either - its content policy blocks it - so nothing is lost that was ever visible,
        // but the reader should still be told the file has a hole where a picture was.
        //
        // MediaTarget.Classify rather than a StartsWith of its own, so this agrees with the
        // preview and the source pane about what counts as "on the web" - "//host/path" included,
        // which a plain http/https prefix check used to miss and send down the wrong Skip reason.
        if (MediaTarget.Classify(url) == MediaTargetKind.Remote)
        {
            Skip(sourceLine, altText, url, "Not on this machine");
            return null;
        }

        // A data URI carries the picture instead of pointing at it, so it is the one
        // remote-looking form that needs nothing fetched - the bytes are already in the
        // markdown. It is answered before the folder is asked for, because an unsaved document
        // has no folder and an embedded picture does not need one.
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return TryBuildFromDataUri(url, altText, maximumWidthTwips, sourceLine);
        }

        // The document's folder, or the pictures a review page carried - the same lookup the
        // HTML export asks, with the same containment rule the preview uses when it serves an
        // image: a path that resolves outside the document's own folder is refused rather than
        // followed.
        DocumentImage image = _images.Find(url);

        switch (image.Status)
        {
            case DocumentImageStatus.NoSource:
                Skip(sourceLine, altText, url, "The document has not been saved, so its images cannot be found");
                return null;

            case DocumentImageStatus.Outside:
            case DocumentImageStatus.NotFound:
                Skip(sourceLine, altText, url, "Not found");
                return null;
        }

        if (image.Asset is { } asset)
        {
            return BuildFromAsset(asset, image.Reference, altText, maximumWidthTwips, sourceLine);
        }

        string full = image.FilePath!;

        try
        {
            return Build(full, altText, maximumWidthTwips, sourceLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The image {Path} could not be read.", full);
            Skip(sourceLine, altText, url, "Could not be read");

            return null;
        }
    }

    /// <summary>
    /// A picture from bytes rather than from a file: what a rendered diagram arrives as.
    ///
    /// The scale says how much bigger the bitmap is than the size it should be drawn at. The
    /// shell rasterizes a diagram at twice its natural size so that it is still crisp when
    /// somebody zooms or prints it, and drawing those pixels one-for-one would put a diagram
    /// on the page at double the size its author saw.
    /// </summary>
    /// <param name="reservedHeightTwips">
    /// Page height the picture must leave to something else - a diagram's spacing, and the
    /// heading it is kept with - so that the two fit on one page together.
    /// </param>
    /// <param name="svg">
    /// The same drawing as SVG, for a diagram Word draws correctly from one. It goes in beside
    /// the PNG as Word's own SVG extension: Word 2016 and later draw the vector, sharp at any
    /// zoom and in print, and anything older draws the PNG.
    /// </param>
    public Run? TryBuildFromBytes(
        byte[] png,
        string altText,
        int maximumWidthTwips,
        int scale = 1,
        int reservedHeightTwips = 0,
        string? svg = null)
    {
        ArgumentNullException.ThrowIfNull(png);

        if (png.Length == 0)
        {
            return null;
        }

        ImagePart part = _owner.NewImagePart(ImagePartType.Png);

        using (var source = new MemoryStream(png))
        {
            part.FeedData(source);
        }

        string? svgId = null;

        if (svg is { Length: > 0 })
        {
            ImagePart vector = _owner.NewImagePart(ImagePartType.Svg);

            using (var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg)))
            {
                vector.FeedData(source);
            }

            svgId = _owner.IdOf(vector);
        }

        (long width, long height) = Scale(
            ImageDimensions.Read(png),
            maximumWidthTwips,
            _maximumHeightTwips - reservedHeightTwips,
            scale);

        return BuildRun(
            _owner.IdOf(part),
            altText,
            "diagram.png",
            Math.Max(width, 1),
            Math.Max(height, 1),
            svgId);
    }

    /// <summary>
    /// A picture written into the markdown itself, as <c>data:image/png;base64,…</c>.
    ///
    /// Base64 only, and only the types Word draws. The other form the same document uses -
    /// <c>data:image/svg+xml;utf8,&lt;svg …&gt;</c> - is neither: Word has drawn SVG since
    /// 2016 but wants a raster to fall back on, and producing one would mean rendering the
    /// thing. Saying it is not a picture Word can show is the honest answer, and the alt text
    /// goes in as it does for any other picture that cannot be embedded.
    ///
    /// The part is keyed on a hash of the bytes rather than on the URL, so the same small icon
    /// pasted into a document twenty times is stored once - and so that two URIs differing
    /// only in the case of their base64 cannot collide in a case-insensitive dictionary.
    /// </summary>
    private Run? TryBuildFromDataUri(string url, string altText, int maximumWidthTwips, int sourceLine)
    {
        string label = altText.Length > 0 ? altText : "an embedded image";
        int comma = url.IndexOf(',', StringComparison.Ordinal);

        // "data:" is five characters; everything up to the comma describes what follows it.
        string header = comma > 5 ? url[5..comma] : string.Empty;

        if (!header.Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            Skip(sourceLine, label, label, "Not a picture Word can show");
            return null;
        }

        string mediaType = header.Split(';')[0].Trim().ToLowerInvariant();

        if (EmbeddedTypeFor(mediaType) is not { } embedded)
        {
            Skip(sourceLine, label, label, "Not a picture Word can show");
            return null;
        }

        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(url[(comma + 1)..]);
        }
        catch (FormatException ex)
        {
            _logger.LogWarning(ex, "An embedded {MediaType} image was not valid base64.", mediaType);
            Skip(sourceLine, label, label, "Could not be read");

            return null;
        }

        if (bytes.Length == 0)
        {
            Skip(sourceLine, label, label, "Could not be read");
            return null;
        }

        return BuildFromBytes(bytes, embedded.Type, altText, embedded.Name, maximumWidthTwips);
    }

    /// <summary>
    /// A picture a review page carried, for a review resumed from it: bytes already in hand,
    /// typed by what they are rather than by a file name. Word draws the same kinds it draws
    /// from a file, and a WebP or an SVG is refused here exactly as it is on disk.
    /// </summary>
    private Run? BuildFromAsset(ReviewAsset asset, string reference, string altText, int maximumWidthTwips, int sourceLine)
    {
        if (EmbeddedTypeFor(asset.MediaType) is not { } embedded)
        {
            Skip(sourceLine, altText, reference, "Not a picture Word can show");
            return null;
        }

        if (asset.Bytes.Length == 0)
        {
            Skip(sourceLine, altText, reference, "Could not be read");
            return null;
        }

        // Named after the path the document wrote, as a picture from a file is.
        return BuildFromBytes(asset.Bytes, embedded.Type, altText, reference, maximumWidthTwips);
    }

    /// <summary>
    /// The part and the run for a picture whose bytes are in memory. Keyed on a hash of the
    /// bytes, so the same picture used twenty times is stored once.
    /// </summary>
    private Run BuildFromBytes(byte[] bytes, PartTypeInfo type, string altText, string name, int maximumWidthTwips)
    {
        string key = $"data:{Convert.ToHexString(SHA256.HashData(bytes))}";

        if (!_parts.TryGetValue(key, out ImagePart? part))
        {
            part = _owner.NewImagePart(type);

            using (var source = new MemoryStream(bytes))
            {
                part.FeedData(source);
            }

            _parts[key] = part;
        }

        (long width, long height) = Scale(Requested(ImageDimensions.Read(bytes)), maximumWidthTwips, _maximumHeightTwips);

        return BuildRun(_owner.IdOf(part), altText, name, width, height);
    }

    /// <summary>
    /// A task item's box, drawn as the preview draws it, a square <paramref name="sizePoints"/>
    /// on a side. One part per state and color, however many tasks the document has.
    /// </summary>
    public Run TaskBox(bool ticked, string hex, double sizePoints)
    {
        string key = $"task-box:{ticked}:{hex}";

        if (!_parts.TryGetValue(key, out ImagePart? part))
        {
            part = _owner.NewImagePart(ImagePartType.Png);

            using (var source = new MemoryStream(TaskBoxPicture.Png(ticked, hex)))
            {
                part.FeedData(source);
            }

            _parts[key] = part;
        }

        long side = (long)Math.Round(sizePoints * EmusPerPoint);

        return BuildRun(_owner.IdOf(part), TaskBoxPicture.AltText(ticked), "task-box.png", side, side);
    }

    private const double EmusPerPoint = 12700;

    private Run? Build(string path, string altText, int maximumWidthTwips, int sourceLine)
    {
        if (!_parts.TryGetValue(path, out ImagePart? part))
        {
            if (PartTypeFor(path) is not { } contentType)
            {
                Skip(sourceLine, altText, path, "Not a picture Word can show");
                return null;
            }

            part = _owner.NewImagePart(contentType);

            using (FileStream source = File.OpenRead(path))
            {
                part.FeedData(source);
            }

            _parts[path] = part;
        }

        (long width, long height) = Scale(Requested(ReadPixelSize(path)), maximumWidthTwips, _maximumHeightTwips);

        return BuildRun(_owner.IdOf(part), altText, path, width, height);
    }

    /// <summary>
    /// How big to draw the picture, in English Metric Units.
    ///
    /// Pixels are read as 96 to the inch, which is what the preview assumes and what an author
    /// means by "this image is 800 wide". Anything wider than the text column is scaled down
    /// with its proportions kept, and anything taller than the page after that is scaled again
    /// - a tall narrow screenshot otherwise takes three pages to itself.
    ///
    /// One rule for a picture read from a file, one decoded out of the markdown and a rendered
    /// diagram, in one place rather than three: a second copy of a scaling rule is a second
    /// answer to "how big is this" waiting to disagree with the first.
    ///
    /// The height cap is the one the summary always promised and the code never applied, so a
    /// tall diagram went into Word eleven inches high on a page with nine to give: Word moved
    /// it to a page of its own, still too tall, and left its heading behind.
    /// </summary>
    /// <param name="scale">
    /// How much bigger the bitmap is than the size it should be drawn at; see
    /// <see cref="TryBuildFromBytes"/>.
    /// </param>
    private static (long Width, long Height) Scale(
        (uint Width, uint Height)? pixels,
        int maximumWidthTwips,
        int maximumHeightTwips,
        int scale = 1)
    {
        long maximumWidth = Measure.TwipsToEmu(maximumWidthTwips);
        long maximumHeight = Measure.TwipsToEmu(Math.Max(maximumHeightTwips, 1));

        if (pixels is not { } size || size.Width == 0 || size.Height == 0)
        {
            // A picture whose dimensions cannot be read - an SVG, say - is given the text
            // column and a shape Word will not stretch oddly.
            return (maximumWidth, maximumWidth / 2);
        }

        long width = Measure.PixelsToEmu(size.Width) / Math.Max(1, scale);
        long height = Measure.PixelsToEmu(size.Height) / Math.Max(1, scale);

        if (width > maximumWidth)
        {
            height = (long)Math.Round(height * (maximumWidth / (double)width));
            width = maximumWidth;
        }

        if (height > maximumHeight)
        {
            width = (long)Math.Round(width * (maximumHeight / (double)height));
            height = maximumHeight;
        }

        return (Math.Max(width, 1), Math.Max(height, 1));
    }

    /// <summary>
    /// The picture's own size, read from its header rather than by decoding it.
    ///
    /// The reader is the one the Folio preflight already uses, so there is one answer to "how
    /// big is this picture" in the app rather than two. It reads the first part of the file
    /// and then, for a JPEG whose dimensions sit behind a lot of metadata, a larger slice.
    /// </summary>
    private static (uint Width, uint Height)? ReadPixelSize(string path)
    {
        using FileStream file = File.OpenRead(path);

        byte[] head = new byte[(int)Math.Min(file.Length, ImageDimensions.HeaderBytes)];
        int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

        return ImageDimensions.Read(head.AsSpan(0, read));
    }

    /// <summary>
    /// The picture's blip: the PNG, and the SVG as Word's own extension on it when there is one.
    /// The extension's uri is the one Office writes for an SVG picture.
    /// </summary>
    private static A.Blip Blip(string relationshipId, string? svgRelationshipId)
    {
        var blip = new A.Blip { Embed = relationshipId };

        if (svgRelationshipId is not null)
        {
            blip.AppendChild(new A.BlipExtensionList(
                new A.BlipExtension(
                    new DocumentFormat.OpenXml.Office2019.Drawing.SVG.SVGBlip { Embed = svgRelationshipId })
                {
                    Uri = "{96DAC541-7B7A-43D3-8B79-37D633B846F1}",
                }));
        }

        return blip;
    }

    private Run BuildRun(        string relationshipId,
        string altText,
        string path,
        long width,
        long height,
        string? svgRelationshipId = null)
    {
        uint id = _nextDrawingId++;
        string name = Path.GetFileName(path);
        string description = altText.Length > 0 ? altText : name;

        var picture = new PIC.Picture(
            new PIC.NonVisualPictureProperties(
                new PIC.NonVisualDrawingProperties
                {
                    Id = 0U,
                    Name = name,
                    Description = description,
                },
                new PIC.NonVisualPictureDrawingProperties(
                    new A.PictureLocks { NoChangeAspect = true, NoChangeArrowheads = true })),
            new PIC.BlipFill(
                Blip(relationshipId, svgRelationshipId),
                new A.SourceRectangle(),
                new A.Stretch(new A.FillRectangle())),
            new PIC.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = 0L, Y = 0L },
                    new A.Extents { Cx = width, Cy = height }),
                new A.PresetGeometry(new A.AdjustValueList())
                {
                    Preset = A.ShapeTypeValues.Rectangle,
                }));

        var drawing = new Drawing(
            new Inline(
                new Extent { Cx = width, Cy = height },
                new EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },

                // The description is the alt text, and Word reads it out. It costs nothing
                // and a picture without it is a hole in the document for anyone using a
                // screen reader.
                new DocProperties
                {
                    Id = id,
                    Name = $"Picture {id.ToString(CultureInfo.InvariantCulture)}",
                    Description = description,
                },
                new NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(picture)
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture",
                    }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U,
            });

        return new Run(drawing);
    }

    /// <summary>
    /// The part type for a file extension, or null for something Word will not draw.
    ///
    /// WebP is deliberately absent: Word 2021 and later read it, older versions do not, and
    /// the SDK has no part type for it. Naming it as unshowable is more honest than embedding
    /// something half the readers will see as a blank box.
    /// </summary>
    /// <summary>
    /// The part type and a name for a media type out of a data URI, or null for something Word
    /// will not draw. The same five types as a file on disk, and WebP left out for the same
    /// reason.
    /// </summary>
    private static (PartTypeInfo Type, string Name)? EmbeddedTypeFor(string mediaType) =>
        mediaType switch
        {
            "image/png" => (ImagePartType.Png, "embedded.png"),
            "image/jpeg" or "image/jpg" => (ImagePartType.Jpeg, "embedded.jpg"),
            "image/gif" => (ImagePartType.Gif, "embedded.gif"),
            "image/bmp" => (ImagePartType.Bmp, "embedded.bmp"),
            "image/tiff" => (ImagePartType.Tiff, "embedded.tif"),
            _ => null,
        };

    private static PartTypeInfo? PartTypeFor(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => ImagePartType.Png,
            ".jpg" or ".jpeg" => ImagePartType.Jpeg,
            ".gif" => ImagePartType.Gif,
            ".bmp" => ImagePartType.Bmp,
            ".tif" or ".tiff" => ImagePartType.Tiff,
            _ => null,
        };

    /// <summary>
    /// Records a picture the document did not get, and says where it was.
    ///
    /// The alt text names it when there is one; a path or a URL stands in when there is not.
    /// Shortened either way, because a data URI is several thousand characters of base64 and
    /// this is read by a person in a list.
    /// </summary>
    private void Skip(int sourceLine, string altText, string url, string problem)
    {
        string what = altText.Length > 0 ? altText : url;

        _report.Note(sourceLine, problem, ExportReport.Shorten(what));
        _logger.LogDebug("Image {Url} was not embedded: {Why}.", url, problem);
    }
}
