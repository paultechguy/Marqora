// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>What Convert to Table splits each line on.</summary>
public enum TableSeparator
{
    Tab = 0,
    Comma = 1,
    Semicolon = 2,
    Pipe = 3,

    /// <summary>Columns lined up with spaces, as a terminal listing has them.</summary>
    Aligned = 4,

    /// <summary>A character the user types.</summary>
    Other = 5,
}

/// <summary>
/// The choices in the Convert to Table dialog. Remembered between uses, so running it again on the
/// same kind of text is one Enter; reset by Restore Defaults.
/// </summary>
/// <param name="Separator">What each line is split on.</param>
/// <param name="OtherSeparator">The character typed for <see cref="TableSeparator.Other"/>.</param>
/// <param name="FirstRowIsHeader">Whether the first row is the header. When not, it is Column 1, Column 2, and so on.</param>
/// <param name="Quotes">Whether text in double quotes is one cell, separators and line breaks included.</param>
/// <param name="SkipBlankLines">Whether blank lines are left out rather than kept as empty rows.</param>
/// <param name="AlignNumbers">Whether a column of numbers is aligned right.</param>
public sealed record ConvertToTableOptions(
    TableSeparator Separator = TableSeparator.Tab,
    string OtherSeparator = "",
    bool FirstRowIsHeader = true,
    bool Quotes = true,
    bool SkipBlankLines = true,
    bool AlignNumbers = true)
{
    /// <summary>The separator as a character: the null character for aligned columns, null when Other is empty.</summary>
    public char? SeparatorChar => Separator switch
    {
        TableSeparator.Tab => '\t',
        TableSeparator.Comma => ',',
        TableSeparator.Semicolon => ';',
        TableSeparator.Pipe => '|',
        TableSeparator.Aligned => '\0',
        _ => OtherSeparator.Length > 0 ? OtherSeparator[0] : null,
    };

    /// <summary>The option naming a separator character, Other for one without a name of its own.</summary>
    public static TableSeparator SeparatorFor(char separator) => separator switch
    {
        '\t' => TableSeparator.Tab,
        ',' => TableSeparator.Comma,
        ';' => TableSeparator.Semicolon,
        '|' => TableSeparator.Pipe,
        '\0' => TableSeparator.Aligned,
        _ => TableSeparator.Other,
    };
}

/// <summary>
/// The text Convert to Table would replace, and where: the selection's lines, the block at the
/// caret, or the inside of a csv, tsv or psv fence.
/// </summary>
/// <param name="Text">The lines as cells are read from them: container markers and list markers taken off.</param>
/// <param name="FirstLine">The first document line replaced.</param>
/// <param name="LastLine">The last document line replaced, inclusive.</param>
/// <param name="Lines">The replaced lines as they stood, to find them again if the document moves.</param>
/// <param name="FirstPrefix">What starts the table's first line: quote markers, and a list item's marker when it keeps one.</param>
/// <param name="Prefix">What starts every other line of the table.</param>
/// <param name="BlankAfter">The line to add after the table so the next line does not join it, or null for none.</param>
/// <param name="Hint">The separator a fence's tag names, or null.</param>
/// <param name="Notes">What was taken off on the way, for the dialog's summary.</param>
public sealed record TableSource(
    string Text,
    int FirstLine,
    int LastLine,
    IReadOnlyList<string> Lines,
    string FirstPrefix,
    string Prefix,
    string? BlankAfter,
    char? Hint,
    IReadOnlyList<string> Notes)
{
    /// <summary>Why there is nothing to convert, for the status line; null when there is.</summary>
    public string? Refusal { get; init; }

    /// <summary>Nothing to convert, and why.</summary>
    public static TableSource Refused(string reason) =>
        new(string.Empty, 0, -1, [], string.Empty, string.Empty, null, null, []) { Refusal = reason };
}
