// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What a table command does to the pipe table the caret is in. Every one but
/// <see cref="Align"/> changes the table's shape or order and comes back with the table lined up.
/// </summary>
public enum TableCommand
{
    /// <summary>Pads every cell so the pipes line up; changes only spaces.</summary>
    Align,

    InsertRowAbove,
    InsertRowBelow,
    DeleteRow,
    MoveRowUp,
    MoveRowDown,

    InsertColumnLeft,
    InsertColumnRight,
    DeleteColumn,
    MoveColumnLeft,
    MoveColumnRight,

    /// <summary>Takes the column's alignment colons off.</summary>
    AlignColumnNone,
    AlignColumnLeft,
    AlignColumnCenter,
    AlignColumnRight,

    SortAscending,
    SortDescending,
}
