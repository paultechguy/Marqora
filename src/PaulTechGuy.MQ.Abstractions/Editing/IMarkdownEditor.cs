// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Editing;

/// <summary>
/// Turns a Format-menu command into the edits that carry it out.
///
/// Implementations must be pure: same command and context in, same edits out, no I/O and
/// no state between calls. Nothing here knows about Monaco or the bridge — the caller
/// applies whatever comes back — which is what keeps the interesting half of the authoring
/// commands testable by handing it a few strings.
/// </summary>
public interface IMarkdownEditor
{
    /// <summary>
    /// Works out what <paramref name="command"/> should do to the selection described by
    /// <paramref name="context"/>. Returns <see cref="EditResult.None"/> when the command
    /// has nothing to do, which callers should treat as success rather than failure.
    /// </summary>
    EditResult Apply(MarkdownEditCommand command, EditContext context);

    /// <summary>
    /// Sets one kind of shared document color on the selection, or on the colored phrase the
    /// caret is in: <c>&lt;span class="mq-red"&gt;</c> for a text color, <c>mq-bg-yellow</c> for a
    /// background. A null <paramref name="name"/> takes that kind off.
    ///
    /// Its own method rather than a <see cref="MarkdownEditCommand"/> per color, because the
    /// color travels with it and the palette can grow. Needs <see cref="EditContextScope.Document"/>:
    /// whether a line is inside a code fence, or a colored note runs on to the lines around it,
    /// is only known from the top of the file. A place the color cannot go comes back as
    /// <see cref="EditResult.Refused"/>, with the reason.
    /// </summary>
    EditResult ApplyColor(ColorKind kind, string? name, EditContext context);

    /// <summary>
    /// Carries out a table command on the pipe table the caret is in, or the one holding
    /// <paramref name="tableLine"/> when given. Every command but <see cref="TableCommand.Align"/>
    /// comes back with the table lined up and the caret in the cell it acted on. Align changes
    /// only spaces and returns no selection, so the caret stays wherever the user has put it
    /// since. Needs <see cref="EditContextScope.Document"/>: whether a line is a table at all
    /// depends on the fences and quotes above it. A caret outside a table, or a command the table
    /// cannot take, comes back as <see cref="EditResult.Refused"/> with the reason.
    /// </summary>
    EditResult ApplyTable(TableCommand command, EditContext context, int? tableLine = null);

    /// <summary>
    /// Puts in an empty pipe table <paramref name="columns"/> wide with <paramref name="rows"/>
    /// rows under its header, lined up, on lines of its own, with the first heading selected so
    /// it can be typed over. Sizes past the limits are brought within them.
    /// </summary>
    EditResult InsertTable(EditContext context, int columns, int rows);

    /// <summary>
    /// The format painter's copy: the shared document colors at the caret's colored phrase, or
    /// at the first character of text in the selection. Plain text, an author's own span, and a
    /// code, front matter, math or HTML block are refused with the reason, so a copy never
    /// arms an eraser. Needs <see cref="EditContextScope.Document"/>, for the same reason as
    /// <see cref="ApplyColor"/>. Reads only; it never edits.
    /// </summary>
    ColorReading ReadColors(EditContext context);

    /// <summary>
    /// The format painter's paste: gives the selection, or the caret's phrase or word, exactly
    /// these colors, replacing both kinds. Everything else is
    /// <see cref="ApplyColor"/>'s: the group rule, the splitting and merging, and every refusal.
    /// Colors with neither kind, or a name outside the palette, change nothing.
    /// </summary>
    EditResult ApplyColors(DocumentColors colors, EditContext context);

    /// <summary>
    /// What the formatting toolbar should show for this selection.
    ///
    /// Every flag says what <see cref="Apply"/> would do rather than what the text is, and
    /// both come from the same code, so a lit button and the edit it performs cannot
    /// disagree. See <see cref="MarkdownMarkState"/> for why that distinction matters.
    /// </summary>
    MarkdownMarkState Describe(EditContext context);

    /// <summary>
    /// Puts a snippet in at the caret, replacing any selection.
    ///
    /// The body is plain markdown. An optional <c>$0</c> says where the caret should end up
    /// and is removed on the way in; <c>$$0</c> escapes a literal one. Without a marker the
    /// caret lands after what was inserted.
    ///
    /// A body may also carry one <c>$SEL</c>, which says the snippet takes text in with it: the
    /// selection, or the paragraph the caret is in when there is nothing selected. That one
    /// needs <see cref="EditContextScope.Document"/> — see
    /// <see cref="EditContextScopes.ForSnippet"/> — and with a narrower context it quietly does
    /// the same thing a body without the marker does.
    /// </summary>
    EditResult Insert(string snippetBody, EditContext context);

    /// <summary>
    /// Puts one or more image references in at the caret, replacing any selection.
    ///
    /// Its own method rather than a <see cref="MarkdownEditCommand"/>, because that enum names
    /// intents that carry nothing with them and an image insert carries a path. Each reference
    /// is already relative to the document and already encoded; nothing here decides where a
    /// file lives.
    ///
    /// The caret comes back inside the first image's alt brackets, so the next keystroke is the
    /// alt text.
    /// </summary>
    EditResult InsertImages(IReadOnlyList<string> references, EditContext context);

    /// <summary>
    /// The numbered list the caret is in, or the lists the selection touches, described for the
    /// Renumber List prompt. Null when there is no numbered list there, so the caller can say so
    /// rather than ask a question with no answer.
    ///
    /// Needs <see cref="EditContextScope.Document"/>: a list's first item is at no known distance
    /// above the caret, and a fence above it decides whether it is a list at all.
    /// </summary>
    OrderedListSummary? DescribeOrderedList(EditContext context);

    /// <summary>
    /// Rewrites the numbers of the list <see cref="DescribeOrderedList"/> described. Only the
    /// markers of that list's own level change; nested lists keep theirs, and move only when a
    /// wider marker would otherwise leave them outside their item.
    /// </summary>
    EditResult RenumberList(ListNumbering numbering, EditContext context);

    /// <summary>
    /// What Convert to Table would replace: the selection's lines, the block at the caret, or the
    /// inside of a csv, tsv or psv fence. Refused, with the reason, when there is nothing there to
    /// convert. Needs <see cref="EditContextScope.Document"/>: a fence or a list around the caret
    /// starts at no known distance from it.
    /// </summary>
    TableSource FindTableSource(EditContext context);

    /// <summary>
    /// Replaces <paramref name="source"/>'s lines with the table the options make of them, and
    /// selects the first header cell. <paramref name="context"/> is read after the dialog closes:
    /// when the lines have moved they are found again, and when they have changed the edit is
    /// refused rather than written over text the user has since typed.
    /// </summary>
    EditResult ConvertToTable(EditContext context, TableSource source, ConvertToTableOptions options);
}
