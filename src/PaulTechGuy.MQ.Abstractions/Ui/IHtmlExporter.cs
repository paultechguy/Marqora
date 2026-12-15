// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>
/// Writes rendered preview markup out as a standalone HTML document.
///
/// The caller supplies the markup, which comes from the live preview and therefore already
/// contains inline SVG diagrams, laid-out math and highlighted code. The implementation
/// adds the surrounding document and makes it self-contained.
/// </summary>
public interface IHtmlExporter
{
    /// <param name="outputPath">Where to write the file.</param>
    /// <param name="title">Document title, used for the page title.</param>
    /// <param name="renderedHtml">The preview markup, as rendered.</param>
    /// <param name="images">
    /// Where the document's relative images are: its folder, or for a review resumed from its
    /// page, the pictures the page carried. <see cref="DocumentImages.None"/> for a document that
    /// has never been saved, whose images are left as they are.
    /// </param>
    /// <remarks>
    /// Heading numbers, when they are switched on, are already in <paramref name="renderedHtml"/>:
    /// the shell writes them into the preview as ordinary text rather than drawing them with
    /// CSS, so they arrive here like any other content and nothing has to be told about them.
    /// </remarks>
    /// <param name="measurePixels">
    /// The widest the text column may get, or zero for no limit - which is what the app ships
    /// with and what the preview itself does.
    ///
    /// It is the reader's own <c>PreviewMaxWidth</c> preference rather than a number chosen
    /// here. The export used to cap text at a 46em measure the preview had already dropped,
    /// which put a wide band of empty background down both sides of a file opened on a large
    /// screen - the very complaint that took the measure out of the preview.
    /// </param>
    /// <param name="contents">
    /// A contents list for the page, already built, or null for none. Its look is added to the
    /// page's styles only when there is one.
    /// </param>
    /// <returns>
    /// Images that were too large to embed and were left as links, so the caller can say so.
    /// An export with a hole in it is otherwise found by whoever opens the file, somewhere else,
    /// with no way to know what happened.
    /// </returns>
    Task<IReadOnlyList<string>> WriteAsync(
        string outputPath,
        string title,
        string renderedHtml,
        DocumentImages images,
        int measurePixels = 0,
        PageContents? contents = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A contents list for an exported page, and where it goes.
/// </summary>
/// <param name="Markup">The list itself.</param>
/// <param name="BeforeAnchors">
/// The ids of the headings the list may be placed just before, in order: the headings it lists,
/// so a title and any opening words above the first section stay above it. The first that is
/// found on a heading in the page wins; none found, or none given, puts it at the top.
/// </param>
public sealed record PageContents(string Markup, IReadOnlyList<string> BeforeAnchors);
