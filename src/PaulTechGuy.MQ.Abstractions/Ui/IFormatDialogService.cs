// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>What the user chose in the formatting dialog.</summary>
/// <param name="Rules">The rules to apply, and to remember.</param>
/// <param name="SelectionOnly">
/// True when only the selected lines should be reformatted. Never true unless there was a
/// selection to begin with.
/// </param>
public readonly record struct FormatChoice(FormatOptions Rules, bool SelectionOnly);

/// <summary>What the user chose in the heading numbering dialog.</summary>
/// <param name="Start">The level the count begins at. Never <see cref="HeadingNumbering.Off"/>.</param>
/// <param name="Style">The separator to write, and to remember.</param>
/// <param name="NumberedLevelsOnly">
/// Renumber only as deep as the document already numbers itself, leaving unnumbered sub-sections
/// as they are. Only ever true for a document that numbers itself.
/// </param>
public readonly record struct HeadingNumberChoice(
    HeadingNumbering Start, HeadingNumberStyle Style, bool NumberedLevelsOnly = false);

/// <summary>The size chosen for a new table: columns, and rows under the header.</summary>
public readonly record struct TableSize(int Columns, int Rows);

/// <summary>Shows the formatter's rule list and hands back what the user chose.</summary>
public interface IFormatDialogService
{
    /// <summary>
    /// Presents the rules, starting from the ones currently in force.
    ///
    /// <paramref name="selectedLines"/> is how many lines the user has selected, zero if
    /// none. The dialog offers to limit formatting to the selection only when there is one.
    ///
    /// Returns null if the user cancelled, in which case nothing is saved or formatted.
    /// </summary>
    Task<FormatChoice?> RequestFormatRulesAsync(
        FormatOptions current,
        int selectedLines,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks where the count starts and what separator to write, before section numbers go into
    /// the markdown itself.
    ///
    /// <paramref name="suggested"/> is the level the document is currently showing, which is
    /// what the dialog opens on. <paramref name="renumbering"/> is true when the document
    /// already numbers itself, and only changes what the dialog calls itself — the work is the
    /// same either way, because numbering always replaces what is there.
    ///
    /// <paramref name="headingLevels"/> is the level of every heading that can carry a number,
    /// one entry each, so the dialog can restate its count as the chosen level moves rather
    /// than quoting a figure that was only true for the level it opened on.
    ///
    /// <paramref name="numberedDepth"/> is the deepest level the document already numbers, 0 when
    /// it numbers none. When some heading sits deeper than that, the dialog offers to renumber
    /// only the levels already numbered, ticked, and counts accordingly.
    ///
    /// Returns null if the user cancelled, in which case nothing is written or remembered.
    /// </summary>
    Task<HeadingNumberChoice?> RequestHeadingNumbersAsync(
        HeadingNumbering suggested,
        HeadingNumberStyle style,
        IReadOnlyList<int> headingLevels,
        bool renumbering,
        int numberedDepth,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks how Renumber List should number <paramref name="list"/>, opening on its
    /// <see cref="OrderedListSummary.Suggested"/> choice.
    ///
    /// Returns null if the user cancelled, in which case nothing is written.
    /// </summary>
    Task<ListNumbering?> RequestListNumberingAsync(
        OrderedListSummary list,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks how many columns and rows a new table should have, opening on
    /// <paramref name="suggested"/>. Returns null if the user cancelled.
    /// </summary>
    Task<TableSize?> RequestTableSizeAsync(
        TableSize suggested,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks how to split <paramref name="text"/> into a table, with a preview of the table each
    /// choice makes. Opens on <paramref name="start"/>; <paramref name="detected"/> marks the
    /// separator the text was found to use. Returns null if the user canceled.
    /// </summary>
    /// <param name="title">Convert to Table, Paste as Table or Table from CSV File: whichever was asked for.</param>
    /// <param name="verb">The commit button's word.</param>
    Task<ConvertToTableOptions?> RequestConvertToTableAsync(
        string text,
        ConvertToTableOptions start,
        TableSeparator? detected,
        IReadOnlyList<string> notes,
        string title,
        string verb,
        CancellationToken cancellationToken = default);
}
