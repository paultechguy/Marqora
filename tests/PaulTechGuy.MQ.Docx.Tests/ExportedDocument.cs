// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Rendering;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Docx.Tests;

/// <summary>
/// A throwaway .docx written from markdown, opened and ready to assert on.
///
/// The exporter writes to a path rather than a stream, because that is what the app asks of
/// it, so the tests need somewhere to put files. The folder goes under the temp directory
/// and is deleted on dispose - the same shape as DocumentFolder in Analysis.Tests and
/// FolioWorkspace in Folio.Tests.
/// </summary>
internal sealed class ExportedDocument : IDisposable
{
    private readonly string _root;

    private ExportedDocument(string root, string path)
    {
        _root = root;
        Path = path;
    }

    /// <summary>Where the file was written, for a test that wants to reopen it itself.</summary>
    public string Path { get; }

    /// <summary>What the exporter said it could not carry into the file.</summary>
    public IReadOnlyList<ExportIssue> Issues { get; private init; } = [];

    /// <summary>
    /// The same report as the lines a person reads, which is what most assertions are about.
    /// </summary>
    public IReadOnlyList<string> Skipped => [.. Issues.Select(i => i.ToString())];

    /// <summary>A document exported with a layout of its own and the default page setup.</summary>
    public static Task<ExportedDocument> FromAsync(
        string markdown,
        ExportLayout layout,
        HeadingNumbering headingNumbering = HeadingNumbering.Off,
        string? renderedPreviewHtml = null,
        string? sourceDocumentPath = null,
        Func<string, Task<byte[]?>>? diagramPng = null,
        DocumentImages? images = null,
        ColorTheme? colorTheme = null) =>
        FromAsync(markdown, setup: null, headingNumbering, renderedPreviewHtml, sourceDocumentPath, diagramPng, images, colorTheme, layout);

    public static async Task<ExportedDocument> FromAsync(
        string markdown,
        DocxExportSetup? setup = null,
        HeadingNumbering headingNumbering = HeadingNumbering.Off,
        string? renderedPreviewHtml = null,
        string? sourceDocumentPath = null,
        Func<string, Task<byte[]?>>? diagramPng = null,
        DocumentImages? images = null,
        ColorTheme? colorTheme = null,
        ExportLayout? layout = null,
        Func<string, Task<string?>>? diagramSvg = null,
        Func<int, int, Task<MathPicture?>>? mathPng = null)
    {
        string root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "marqora-tests", Guid.NewGuid().ToString("n"));

        Directory.CreateDirectory(root);

        string path = System.IO.Path.Combine(root, "export.docx");

        var exporter = new DocxExporter(NullLogger<DocxExporter>.Instance);

        IReadOnlyList<ExportIssue> issues = await exporter.WriteAsync(
            path,
            // Settled the way the app and marqora-cli settle it before calling the exporter.
            PaperFurnitureFor.Title(markdown, "Test document"),
            markdown,
            setup ?? DocxExportSetup.Default,
            layout ?? ExportLayout.Default,
            headingNumbering,
            sourceDocumentPath,
            renderedPreviewHtml,
            diagramPng,
            images,
            colorTheme,
            diagramSvg,
            mathPng).ConfigureAwait(false);

        return new ExportedDocument(root, path) { Issues = issues };
    }

    /// <summary>The whole document part as XML, which is what most assertions read.</summary>
    public string DocumentXml()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.Document!.OuterXml;
    }

    /// <summary>The document theme part - the scheme colors Word's Design tab starts from.</summary>
    public string ThemeXml()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);
        using var reader = new StreamReader(file.MainDocumentPart!.ThemePart!.GetStream());

        return reader.ReadToEnd();
    }

    /// <summary>The style definitions, for assertions about colors and spacing.</summary>
    public string StylesXml()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.StyleDefinitionsPart?.Styles?.OuterXml ?? string.Empty;
    }

    /// <summary>
    /// The footnotes, or an empty string for a document that has none - which is the answer
    /// a document with no notes should give, since it gets no part at all.
    /// </summary>
    public string FootnotesXml()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.FootnotesPart?.Footnotes?.OuterXml ?? string.Empty;
    }

    /// <summary>
    /// What the footnotes say, with the markup taken out.
    ///
    /// Worth having separately from the XML: a colored code run is several elements rather
    /// than one, so a line of code never appears as a contiguous string in the markup even
    /// though that is exactly how a reader sees it.
    /// </summary>
    public string FootnotesText()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.FootnotesPart?.Footnotes?.InnerText ?? string.Empty;
    }

    /// <summary>
    /// The numbering definitions, or an empty string for a document with no lists in it.
    /// </summary>
    public string NumberingXml()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.NumberingDefinitionsPart?.Numbering?.OuterXml
            ?? string.Empty;
    }

    /// <summary>
    /// Everything the document says, with the markup taken out - for the assertions that are
    /// about what a reader sees rather than about which element carries it.
    /// </summary>
    public string PlainText()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.Document!.Body!.InnerText;
    }

    /// <summary>How many pictures the body's part stores, which is not how many times they are drawn.</summary>
    public int ImagePartCount()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        return file.MainDocumentPart!.ImageParts.Count();
    }

    /// <summary>
    /// Every schema complaint the SDK can find, which should always be none.
    ///
    /// Office2019 rather than the newest: it is the oldest version Marqora claims to write
    /// for, and validating against it catches an element a later Word would tolerate.
    /// </summary>
    /// <remarks>
    /// Strings rather than the SDK's own error type, because the point of this method is what
    /// a failing test prints. ValidationErrorInfo has no useful ToString, so asserting on a
    /// list of them says "expected empty, was 3 items" and leaves you opening the .docx by
    /// hand to find out which three.
    /// </remarks>
    public IReadOnlyList<string> ValidationErrors()
    {
        using WordprocessingDocument file = WordprocessingDocument.Open(Path, false);

        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);

        return
        [
            .. validator.Validate(file)
                .Select(error => $"{error.Path?.XPath}: {error.Description}")
        ];
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A test that left the file open should not fail the run over the cleanup.
        }
    }
}
