// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>
/// What an export dialog was answered with: the export's own page setup, the cover,
/// contents and header boxes both exports share, and the name the cover and header carry -
/// what the user left in the Document name box, already trimmed and checked by
/// <see cref="DocumentTitle"/>. It is not saved: each export starts again from the document.
/// </summary>
public sealed record ExportChoice<TSetup>(TSetup Setup, ExportLayout Layout, string DocumentTitle);

/// <summary>
/// Asks the user how an exported document should be laid out.
///
/// Kept separate from <see cref="IDialogService"/>, which deals in plain messages and
/// confirmations, so the view model can request page setup without knowing that a WinUI
/// ContentDialog is what answers.
/// </summary>
public interface IExportDialogService
{
    /// <summary>
    /// Returns the chosen page setup and layout, or null when the user cancels.
    /// </summary>
    /// <param name="current">
    /// What the dialog opens on - the setup saved in preferences. Passed in rather than
    /// remembered by the dialog itself, so that the answer survives a restart and there is
    /// one record of it rather than two that can disagree.
    /// </param>
    /// <param name="layout">The shared layout saved in preferences, for the same reason.</param>
    /// <param name="suggestedTitle">What the Document name box starts with; see <see cref="ExportChoice{TSetup}"/>.</param>
    Task<ExportChoice<PdfPageSetup>?> RequestPdfSetupAsync(
        string documentName,
        string suggestedTitle,
        PdfPageSetup current,
        ExportLayout layout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the chosen Word setup and layout, or null when the user cancels.
    /// </summary>
    /// <param name="current">
    /// What the dialog opens on, for the same reason the PDF one takes it: the answer belongs
    /// in preferences rather than in the dialog, so it survives a restart and there is one
    /// record of it.
    /// </param>
    /// <param name="layout">The shared layout saved in preferences - the same one the PDF dialog opens on.</param>
    /// <param name="suggestedTitle">What the Document name box starts with, as for the PDF dialog.</param>
    Task<ExportChoice<DocxExportSetup>?> RequestDocxSetupAsync(
        string documentName,
        string suggestedTitle,
        DocxExportSetup current,
        ExportLayout layout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the chosen HTML setup and page title, or null when the user cancels. The layout
    /// in the answer is <see cref="ExportLayout.Default"/> and is not read: a web page has no
    /// cover and no running header.
    /// </summary>
    /// <param name="current">What the dialog opens on, held in preferences as the other setups are.</param>
    /// <param name="suggestedTitle">What the Document name box starts with, as for the PDF dialog.</param>
    Task<ExportChoice<HtmlExportSetup>?> RequestHtmlSetupAsync(
        string documentName,
        string suggestedTitle,
        HtmlExportSetup current,
        CancellationToken cancellationToken = default);
}
