// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using PaulTechGuy.MQ.App.ViewModels;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The outline's list: a flat <see cref="ListView"/> of the visible headings, read by Narrator as
/// a tree. <see cref="FolderTreeList"/> is the same idea for the folder panel and has the reasons;
/// the two are apart because each is written to its own row, and this one's is drawn by a template.
/// </summary>
public sealed partial class OutlineTreeList : ListView
{
    public OutlineTreeList() => ContainerContentChanging += OnContainerContentChanging;

    /// <summary>Expand and Collapse from a screen reader, which the panel does the same way a key would.</summary>
    internal Action<OutlineRowViewModel, bool>? SetExpanded { get; set; }

    protected override DependencyObject GetContainerForItemOverride() => new OutlineTreeItem(this);

    protected override AutomationPeer OnCreateAutomationPeer() => new OutlineTreeListPeer(this);

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is OutlineTreeItem container)
        {
            container.Follow(args.InRecycleQueue ? null : args.Item as OutlineRowViewModel);
        }
    }
}

/// <summary>
/// A row container that says where it is in the tree. Containers are recycled, so it is told
/// which row it is showing, and keeps up with that one until it is told another.
/// </summary>
internal sealed partial class OutlineTreeItem(OutlineTreeList list) : ListViewItem
{
    public OutlineTreeList List { get; } = list;

    public OutlineRowViewModel? Row { get; private set; }

    public void Follow(OutlineRowViewModel? row)
    {
        if (!ReferenceEquals(Row, row))
        {
            if (Row is not null)
            {
                Row.PropertyChanged -= OnRowChanged;
            }

            Row = row;

            if (row is not null)
            {
                row.PropertyChanged += OnRowChanged;
            }
        }

        Describe();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new OutlineTreeItemPeer(this);

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OutlineRowViewModel.Section) or nameof(OutlineRowViewModel.Heading))
        {
            Describe();
        }

        // Said to a screen reader as it happens, rather than left for it to find.
        if (e.PropertyName == nameof(OutlineRowViewModel.IsExpanded)
            && Row is { CanExpand: true } row
            && FrameworkElementAutomationPeer.FromElement(this) is { } peer)
        {
            (ExpandCollapseState before, ExpandCollapseState now) = row.IsExpanded
                ? (ExpandCollapseState.Collapsed, ExpandCollapseState.Expanded)
                : (ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed);

            peer.RaisePropertyChangedEvent(
                ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, before, now);
        }
    }

    private void Describe()
    {
        if (Row is not { } row)
        {
            return;
        }

        AutomationProperties.SetName(this, row.CopyText);
        AutomationProperties.SetLevel(this, row.Section.Depth + 1);
        AutomationProperties.SetPositionInSet(this, row.Section.PositionInSet);
        AutomationProperties.SetSizeOfSet(this, row.Section.SizeOfSet);
    }
}

internal sealed partial class OutlineTreeListPeer(OutlineTreeList owner) : ListViewAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;
}

internal sealed partial class OutlineTreeItemPeer(OutlineTreeItem owner)
    : ListViewItemAutomationPeer(owner), IExpandCollapseProvider
{
    public ExpandCollapseState ExpandCollapseState => owner.Row switch
    {
        { CanExpand: false } or null => ExpandCollapseState.LeafNode,
        { IsExpanded: true } => ExpandCollapseState.Expanded,
        _ => ExpandCollapseState.Collapsed,
    };

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.ExpandCollapse && owner.Row is { CanExpand: true }
            ? this
            : base.GetPatternCore(patternInterface);

    public void Expand() => Set(expand: true);

    public void Collapse() => Set(expand: false);

    private void Set(bool expand)
    {
        if (owner.Row is { } row && row.IsExpanded != expand)
        {
            owner.List.SetExpanded?.Invoke(row, expand);
        }
    }
}
