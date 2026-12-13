// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Abstractions.Editing;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Markdown;

namespace PaulTechGuy.MQ.Editing;

/// <summary>
/// Routes each Format-menu command to the handler that knows how to carry it out. The
/// dispatch is the whole of this class; the interesting work lives in the helpers, one per
/// family of command, so each can be tested on its own.
/// </summary>
public sealed class MarkdownEditor : IMarkdownEditor
{
    public EditResult Apply(MarkdownEditCommand command, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Lines.Count == 0)
        {
            return EditResult.None;
        }

        return command switch
        {
            MarkdownEditCommand.Bold => EmphasisToggle.Apply(context, "**"),
            MarkdownEditCommand.Italic => EmphasisToggle.Apply(context, "*"),
            MarkdownEditCommand.Strikethrough => EmphasisToggle.Apply(context, "~~"),
            MarkdownEditCommand.InlineCode => EmphasisToggle.Apply(context, "`"),

            MarkdownEditCommand.Link => LinkInsert.Apply(context),

            MarkdownEditCommand.Blockquote => LinePrefixToggle.Apply(context, LinePrefixKind.Blockquote),
            MarkdownEditCommand.BulletList => LinePrefixToggle.Apply(context, LinePrefixKind.Bullet),
            MarkdownEditCommand.NumberedList => LinePrefixToggle.Apply(context, LinePrefixKind.Numbered),
            MarkdownEditCommand.TaskList => LinePrefixToggle.Apply(context, LinePrefixKind.Task),

            MarkdownEditCommand.Heading1 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 1),
            MarkdownEditCommand.Heading2 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 2),
            MarkdownEditCommand.Heading3 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 3),
            MarkdownEditCommand.Heading4 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 4),
            MarkdownEditCommand.Heading5 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 5),
            MarkdownEditCommand.Heading6 => LinePrefixToggle.Apply(context, LinePrefixKind.Heading, 6),
            MarkdownEditCommand.HeadingIncrease => LinePrefixToggle.Shift(context, 1),
            MarkdownEditCommand.HeadingDecrease => LinePrefixToggle.Shift(context, -1),

            MarkdownEditCommand.IncreaseIndent => ListIndent.Apply(context, 1),
            MarkdownEditCommand.DecreaseIndent => ListIndent.Apply(context, -1),

            MarkdownEditCommand.CodeBlock => BlockInsert.CodeBlock(context),
            MarkdownEditCommand.Table => BlockInsert.Table(context),
            MarkdownEditCommand.HorizontalRule => BlockInsert.HorizontalRule(context),

            _ => EditResult.None,
        };
    }

    public EditResult ApplyColor(ColorKind kind, string? name, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? EditResult.None : ColorSpan.Apply(context, kind, name);
    }

    public EditResult ApplyTable(TableCommand command, EditContext context, int? tableLine = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? EditResult.Refused(TableEdits.NotInTable) : TableEdits.Apply(command, context, tableLine);
    }

    public EditResult InsertTable(EditContext context, int columns, int rows)
    {
        ArgumentNullException.ThrowIfNull(context);

        return BlockInsert.Table(context, columns, rows);
    }

    public ColorReading ReadColors(EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? ColorReading.Refused(ColorSpan.NoColorsToCopy) : ColorSpan.Read(context);
    }

    public EditResult ApplyColors(DocumentColors colors, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? EditResult.None : ColorSpan.Paint(context, colors);
    }

    public MarkdownMarkState Describe(EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Lines.Count == 0)
        {
            return MarkdownMarkState.None;
        }

        return new MarkdownMarkState
        {
            Bold = EmphasisToggle.WouldRemove(context, "**"),
            Italic = EmphasisToggle.WouldRemove(context, "*"),
            Strikethrough = EmphasisToggle.WouldRemove(context, "~~"),
            InlineCode = EmphasisToggle.WouldRemove(context, "`"),

            Blockquote = LinePrefixToggle.WouldRemove(context, LinePrefixKind.Blockquote),
            BulletList = LinePrefixToggle.WouldRemove(context, LinePrefixKind.Bullet),
            NumberedList = LinePrefixToggle.WouldRemove(context, LinePrefixKind.Numbered),
            TaskList = LinePrefixToggle.WouldRemove(context, LinePrefixKind.Task),

            HeadingLevel = LinePrefixToggle.HeadingLevelOf(context),
        };
    }

    public EditResult Insert(string snippetBody, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(snippetBody);

        return context.Lines.Count == 0 ? EditResult.None : SnippetInsert.Apply(context, snippetBody);
    }

    public EditResult InsertImages(IReadOnlyList<string> references, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(references);

        return context.Lines.Count == 0 ? EditResult.None : ImageInsert.Apply(context, references);
    }

    public OrderedListSummary? DescribeOrderedList(EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? null : ListRenumber.Describe(context);
    }

    public EditResult RenumberList(ListNumbering numbering, EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Lines.Count == 0 ? EditResult.None : ListRenumber.Apply(context, numbering);
    }

    public TableSource FindTableSource(EditContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return TableBlock.Find(context);
    }

    public EditResult ConvertToTable(EditContext context, TableSource source, ConvertToTableOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        if (source.Refusal is { } refusal)
        {
            return EditResult.Refused(refusal);
        }

        int found = TableBlock.Relocate(context.Lines, source with { FirstLine = source.FirstLine - context.FirstLine });

        if (found < 0)
        {
            return EditResult.Refused("Convert to Table did nothing: those lines changed while the dialog was open");
        }

        TableConversion table = TableFromDelimited.Build(source.Text, options);

        if (table.IsEmpty)
        {
            return EditResult.Refused(table.Notes.Count > 0 ? table.Notes[0] : "Nothing to convert");
        }

        if (table.Rows > TableFromDelimited.MaxRows)
        {
            return EditResult.Refused($"Too large for a markdown table: {TableFromDelimited.RowsText(table.Rows)}");
        }

        IReadOnlyList<string> placed = TableFromDelimited.Placed(table, source);
        int first = context.FirstLine + found;
        int last = first + source.Lines.Count - 1;
        var range = new TextRange(new TextPosition(first, 0), new TextPosition(last, source.Lines[^1].Length));

        // The first header cell selected, so typing names the column straight away.
        TableRow? header = MarkdownTable.ReadRow(placed[0]);
        TextRange? selection = header is { Cells.Count: > 0 }
            ? new TextRange(new TextPosition(first, header.Cells[0].TextStart), new TextPosition(first, header.Cells[0].TextEnd))
            : null;

        return new EditResult([new TextEdit(range, string.Join("\n", placed))], selection);
    }
}
