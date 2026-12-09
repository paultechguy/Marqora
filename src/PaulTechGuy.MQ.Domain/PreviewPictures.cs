// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// A picture the reader double-clicked in the preview, found: either a file on disk or bytes
/// already in hand.
/// </summary>
/// <param name="Key">
/// What makes two double-clicks the same picture, so the second raises the first one's window:
/// the file's full path for a file, a hash of the bytes for anything else. Compared ordinally;
/// a path is folded to lower case first, because Windows paths are not case-sensitive.
/// </param>
/// <param name="DisplayName">The name the window's title starts with.</param>
/// <param name="FilePath">The file, when there is one. Null for an embedded picture and a review page's.</param>
/// <param name="Bytes">The picture itself when there is no file; null when there is.</param>
/// <param name="IsSvg">Whether it is a drawing rather than pixels, which has no size or DPI of its own.</param>
public sealed record PreviewPicture(
    string Key,
    string DisplayName,
    string? FilePath,
    byte[]? Bytes,
    bool IsSvg);

/// <summary>
/// Turns the address of a picture in the preview into the picture, for an image window.
///
/// The page sends an address and never a path, and only two kinds are honored: the document's
/// own virtual origin, resolved through <see cref="DocumentImages"/> so that the rule every
/// export follows - inside the document's folder, never outside it - holds here too; and a
/// <c>data:</c> address, decoded in place. Anything else, a web address included, is refused:
/// the preview never loads one, so there is no picture to show, and the window never fetches.
/// </summary>
public static class PreviewPictures
{
    /// <summary>The title an embedded picture is given; it has no file name.</summary>
    public const string EmbeddedName = "Embedded image";

    /// <param name="source">The address the preview loaded the picture from.</param>
    /// <param name="documentBaseUrl">The document origin, with its trailing slash: https://marqora.document/.</param>
    /// <param name="images">Where the posting tab's pictures are: its folder, or the review page it came from.</param>
    /// <returns>The picture, or null for an address that names nothing that may be shown.</returns>
    public static PreviewPicture? Resolve(string? source, string documentBaseUrl, DocumentImages images)
    {
        ArgumentNullException.ThrowIfNull(documentBaseUrl);
        ArgumentNullException.ThrowIfNull(images);

        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return FromDataAddress(source);
        }

        if (!source.StartsWith(documentBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        DocumentImage found = images.Find(source[documentBaseUrl.Length..]);

        if (found.Status != DocumentImageStatus.Found)
        {
            return null;
        }

        if (found.FilePath is { } path)
        {
            return new PreviewPicture(
                "file:" + path.ToLowerInvariant(),
                Path.GetFileName(path),
                path,
                null,
                IsSvgName(path));
        }

        // A review resumed from its page: the picture has the name it was written under, but no
        // file - the page is all there is. It is matched by its bytes, like an embedded one.
        if (found.Asset is { } asset)
        {
            return new PreviewPicture(
                HashKey(asset.Bytes),
                Path.GetFileName(found.Reference.Replace('/', Path.DirectorySeparatorChar)),
                null,
                asset.Bytes,
                asset.MediaType.Contains("svg", StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    /// <summary>
    /// <c>data:[type][;base64],payload</c>. Without <c>;base64</c> the payload is text, percent
    /// encoded - which is how an SVG is usually written inline.
    /// </summary>
    private static PreviewPicture? FromDataAddress(string source)
    {
        int comma = source.IndexOf(',', StringComparison.Ordinal);

        if (comma < 0)
        {
            return null;
        }

        string header = source[5..comma];
        string payload = source[(comma + 1)..];

        string[] parts = header.Split(';');
        string mediaType = parts[0].Trim();
        bool base64 = parts.Skip(1).Any(p => p.Trim().Equals("base64", StringComparison.OrdinalIgnoreCase));

        if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        byte[] bytes;

        try
        {
            bytes = base64
                ? Convert.FromBase64String(Uri.UnescapeDataString(payload))
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
        }
        catch (FormatException)
        {
            return null;
        }

        if (bytes.Length == 0)
        {
            return null;
        }

        return new PreviewPicture(
            HashKey(bytes),
            EmbeddedName,
            null,
            bytes,
            mediaType.Contains("svg", StringComparison.OrdinalIgnoreCase));
    }

    private static string HashKey(byte[] bytes) =>
        "bytes:" + Convert.ToHexString(SHA256.HashData(bytes));

    private static bool IsSvgName(string path) =>
        Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase);
}
