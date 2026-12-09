// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Shouldly;
using Xunit;

namespace PaulTechGuy.MQ.Domain.Tests;

/// <summary>
/// The address a double-clicked picture arrives as, turned into the picture for its window:
/// inside the document's folder or embedded, never anywhere else.
/// </summary>
public sealed class PreviewPicturesTests : IDisposable
{
    private const string Base = "https://marqora.document/";

    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 7];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "marqora-tests", Guid.NewGuid().ToString("n"));

    public PreviewPicturesTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DocumentImages Images => DocumentImages.FromDocument(Path.Combine(_folder, "notes.md"));

    private string Write(string relative)
    {
        string full = Path.GetFullPath(Path.Combine(_folder, relative));

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Png);

        return full;
    }

    [Fact]
    public void A_picture_in_the_folder_is_its_file()
    {
        string full = Write("img/shot one.png");

        PreviewPicture picture = PreviewPictures.Resolve(Base + "img/shot%20one.png", Base, Images).ShouldNotBeNull();

        picture.FilePath.ShouldBe(full);
        picture.Bytes.ShouldBeNull();
        picture.DisplayName.ShouldBe("shot one.png");
        picture.IsSvg.ShouldBeFalse();
    }

    [Fact]
    public void The_same_file_is_the_same_key_whatever_the_case_of_the_address()
    {
        Write("img/a.png");

        PreviewPictures.Resolve(Base + "img/a.png", Base, Images)!.Key
            .ShouldBe(PreviewPictures.Resolve(Base + "IMG/A.PNG", Base, Images)!.Key);
    }

    [Fact]
    public void A_picture_outside_the_folder_is_refused()
    {
        string sibling = Path.Combine(Path.GetDirectoryName(_folder)!, "outside-" + Guid.NewGuid().ToString("n") + ".png");
        File.WriteAllBytes(sibling, Png);

        try
        {
            PreviewPictures.Resolve(Base + "../" + Path.GetFileName(sibling), Base, Images).ShouldBeNull();
        }
        finally
        {
            File.Delete(sibling);
        }
    }

    [Fact]
    public void A_missing_file_is_refused() =>
        PreviewPictures.Resolve(Base + "nope.png", Base, Images).ShouldBeNull();

    [Theory]
    [InlineData("https://example.com/a.png")]
    [InlineData("http://marqora.document/a.png")]
    [InlineData("file:///C:/Windows/a.png")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_but_the_document_origin_or_data_is_refused(string? source) =>
        PreviewPictures.Resolve(source, Base, Images).ShouldBeNull();

    [Fact]
    public void An_embedded_base64_picture_is_its_bytes()
    {
        string source = "data:image/png;base64," + Convert.ToBase64String(Png);

        PreviewPicture picture = PreviewPictures.Resolve(source, Base, DocumentImages.None).ShouldNotBeNull();

        picture.Bytes.ShouldBe(Png);
        picture.FilePath.ShouldBeNull();
        picture.DisplayName.ShouldBe(PreviewPictures.EmbeddedName);
        picture.Key.ShouldStartWith("bytes:");
    }

    [Fact]
    public void An_inline_svg_is_decoded_as_text()
    {
        PreviewPicture picture = PreviewPictures
            .Resolve("data:image/svg+xml;utf8,<svg%20width=\"8\"/>", Base, DocumentImages.None)
            .ShouldNotBeNull();

        picture.IsSvg.ShouldBeTrue();
        System.Text.Encoding.UTF8.GetString(picture.Bytes!).ShouldBe("<svg width=\"8\"/>");
    }

    [Fact]
    public void The_same_embedded_bytes_are_the_same_key()
    {
        string source = "data:image/png;base64," + Convert.ToBase64String(Png);

        PreviewPictures.Resolve(source, Base, DocumentImages.None)!.Key
            .ShouldBe(PreviewPictures.Resolve(source, Base, Images)!.Key);
    }

    [Theory]
    [InlineData("data:text/html;base64,PGI+aGk8L2I+")]
    [InlineData("data:image/png;base64,***")]
    [InlineData("data:image/png")]
    public void A_data_address_that_is_not_a_picture_is_refused(string source) =>
        PreviewPictures.Resolve(source, Base, DocumentImages.None).ShouldBeNull();

    [Fact]
    public void A_review_page_picture_has_its_name_and_bytes_but_no_file()
    {
        var page = DocumentImages.FromPage(new Dictionary<string, ReviewAsset>
        {
            ["img/a.png"] = new("image/png", Png),
        });

        PreviewPicture picture = PreviewPictures.Resolve(Base + "img/a.png", Base, page).ShouldNotBeNull();

        picture.DisplayName.ShouldBe("a.png");
        picture.FilePath.ShouldBeNull();
        picture.Bytes.ShouldBe(Png);
    }
}
