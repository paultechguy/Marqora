// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// The outline panel's rows, and which of its sections are collapsed.
///
/// What is collapsed belongs to the open document and lasts as long as its tab does. It starts
/// with everything expanded and is written nowhere.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// The collapsed sections of each open document, as places in its entry in
    /// <see cref="_outlines"/>. Written only beside that, so the two cannot fall out of step.
    /// </summary>
    private readonly Dictionary<Guid, HashSet<int>> _collapsedSections = [];

    /// <summary>The outline <see cref="OutlineRows"/> was last built from, whole.</summary>
    private IReadOnlyList<OutlineHeading> _rowsOutline = [];

    /// <summary>
    /// Set while rows are being added and removed, so the view can tell a selection the list
    /// changed by itself from one the user made.
    /// </summary>
    public bool IsUpdatingOutlineRows { get; private set; }

    private bool IsFilteringOutline => !string.IsNullOrWhiteSpace(OutlineFilter);

    /// <summary>Whether Collapse All would do anything. Nothing collapses under a filter.</summary>
    public bool CanCollapseOutline => !IsFilteringOutline && OutlineRows.Any(row => row.IsExpanded);

    /// <summary>Whether Expand All would do anything.</summary>
    public bool CanExpandOutline =>
        !IsFilteringOutline && OutlineRows.Any(row => row.CanExpand && !row.IsExpanded);

    public void SetOutlineSectionExpanded(OutlineRowViewModel row, bool expand)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!row.CanExpand || !OutlineRows.Contains(row) || CollapsedInActive() is not { } collapsed)
        {
            return;
        }

        if (expand ? collapsed.Remove(row.Section.Index) : collapsed.Add(row.Section.Index))
        {
            RebuildOutlineRows();
        }
    }

    public void CollapseAllOutlineSections()
    {
        if (!IsFilteringOutline && CollapsedInActive() is { } collapsed)
        {
            collapsed.UnionWith(OutlineSections.Expandable(ActiveOutline, OutlineMaxDepth));
            RebuildOutlineRows();
        }
    }

    public void ExpandAllOutlineSections()
    {
        if (!IsFilteringOutline && CollapsedInActive() is { } collapsed)
        {
            collapsed.Clear();
            RebuildOutlineRows();
        }
    }

    /// <summary>The row a row sits under, or -1. Always showing, since its child is.</summary>
    public int OutlineParentOf(OutlineRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);

        for (int i = 0; row.Section.Parent >= 0 && i < OutlineRows.Count; i++)
        {
            if (OutlineRows[i].Section.Index == row.Section.Parent)
            {
                return i;
            }
        }

        return -1;
    }

    private HashSet<int>? CollapsedInActive()
    {
        if (_workspace.Active is not { } document)
        {
            return null;
        }

        if (!_collapsedSections.TryGetValue(document.Id, out HashSet<int>? collapsed))
        {
            _collapsedSections[document.Id] = collapsed = [];
        }

        return collapsed;
    }

    /// <summary>
    /// Keeps a document's collapsed sections on the headings they were set on, as a render
    /// replaces its outline. Called before the new one is stored.
    /// </summary>
    private void CarryCollapsedSections(Guid documentId, IReadOnlyList<OutlineHeading> outline)
    {
        if (_collapsedSections.TryGetValue(documentId, out HashSet<int>? collapsed)
            && collapsed.Count > 0
            && _outlines.TryGetValue(documentId, out IReadOnlyList<OutlineHeading>? before))
        {
            _collapsedSections[documentId] =
                OutlineSections.Carry(collapsed, OutlineSections.Match(before, outline));
        }
    }

    /// <summary>
    /// Brings the rows into step with the active document's headings, the filter, the depth
    /// limit and what is collapsed.
    ///
    /// The difference is applied rather than the list refilled: a row that is still the same
    /// heading keeps its container, so the panel neither flickers nor loses its place as the
    /// document is typed in. <paramref name="force"/> is for a change of document, where no row
    /// is the same heading and one that happens to match must not be kept.
    /// </summary>
    private void RebuildOutlineRows(bool force = false)
    {
        IReadOnlyList<OutlineHeading> outline = ActiveOutline;

        // Ahead of the early return below: a document can gain or lose its only heading while a
        // filter hides it either way, which would leave the rows as they were.
        OnPropertyChanged(nameof(HasOutlineHeadings));

        IReadOnlyList<OutlineSectionRow> sections = OutlineSections.Rows(
            outline, CollapsedInActive() ?? [], OutlineFilter, OutlineMaxDepth);

        List<OutlineHeading> shown = [.. sections.Select(section => outline[section.Index])];

        if (!force
            && shown.SequenceEqual(_shownOutline)
            && sections.SequenceEqual(OutlineRows.Select(row => row.Section)))
        {
            _rowsOutline = outline;

            return;
        }

        List<OutlineRowViewModel> rows = RowsFor(outline, sections, keep: !force);

        IsUpdatingOutlineRows = true;

        try
        {
            ReplaceOutlineRows(rows);

            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Heading = shown[i];
                rows[i].Section = sections[i];
            }

            _shownOutline = shown;
            _rowsOutline = outline;
        }
        finally
        {
            IsUpdatingOutlineRows = false;
        }

        OnPropertyChanged(nameof(HasOutlineRows));
        OnPropertyChanged(nameof(OutlineEmptyMessage));

        // Said whether or not the number is the same: rows have come and gone around it, and the
        // list may have dropped the selection with one of them.
        if (ShowOutline)
        {
            OutlineSelectedIndex = OutlineNavigation.IndexOfHeadingAt(_shownOutline, _followedLine);
            OutlineSelectionChanged?.Invoke(this, OutlineSelectedIndex);
        }
    }

    /// <summary>A row for each section: the one already on screen wherever the heading is the same one.</summary>
    private List<OutlineRowViewModel> RowsFor(
        IReadOnlyList<OutlineHeading> outline, IReadOnlyList<OutlineSectionRow> sections, bool keep)
    {
        Dictionary<int, OutlineRowViewModel> existing = keep
            ? OutlineRows.ToDictionary(row => row.Section.Index)
            : [];

        int[] matches = OutlineSections.Match(keep ? _rowsOutline : [], outline);

        return [.. sections.Select(section =>
            matches[section.Index] is int before and >= 0
            && existing.TryGetValue(before, out OutlineRowViewModel? row)
                ? row
                : new OutlineRowViewModel(outline[section.Index], section))];
    }

    private void ReplaceOutlineRows(List<OutlineRowViewModel> rows)
    {
        HashSet<OutlineRowViewModel> kept = [.. rows];

        for (int i = OutlineRows.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(OutlineRows[i]))
            {
                OutlineRows.RemoveAt(i);
            }
        }

        HashSet<OutlineRowViewModel> present = [.. OutlineRows];

        for (int i = 0; i < rows.Count; i++)
        {
            if (i < OutlineRows.Count && ReferenceEquals(OutlineRows[i], rows[i]))
            {
                continue;
            }

            // In the list already when its section has moved, rather than being new.
            if (present.Contains(rows[i]))
            {
                OutlineRows.Remove(rows[i]);
            }

            OutlineRows.Insert(i, rows[i]);
        }
    }
}
