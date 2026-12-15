// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What the Export to HTML dialog opens on, and what marqora-cli's <c>export html</c> reads.
///
/// Kept apart from <see cref="ExportLayout"/>, which is what surrounds a document on paper. A
/// web page has no cover and no running header, and ticking Contents for a page somebody opens
/// in a browser should not change the next Word export. A record rather than a single flag, so
/// a second HTML question has somewhere to live.
///
/// Settable rather than init-only for the reason set out at the top of <see cref="AppSettings"/>.
/// </summary>
public sealed record HtmlExportSetup
{
    /// <summary>
    /// A contents list of the document's headings, after its title, each linked to its
    /// heading. The headings are the ones <see cref="ContentsListing"/> picks for Word and the PDF.
    ///
    /// Off by default for the reason <see cref="ExportLayout.IncludeTableOfContents"/> gives: it
    /// adds visible content the markdown did not contain.
    /// </summary>
    public bool IncludeTableOfContents { get; set; }

    public static HtmlExportSetup Default => new();
}
