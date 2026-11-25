// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.App.ViewModels;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The outline panel's behavior.
///
/// Split out for the same reason the context menus are: it is a self-contained piece of the
/// window with a story of its own, and MainWindow.xaml.cs is long enough already.
///
/// The interaction is the one Find All settled on - arrowing the list shows each section
/// with the keyboard still in the panel, Enter hands it to the text - because they are the
/// same gesture asked of the same kind of list, and answering it two different ways in one
/// app would be the surprise.
///
/// A click is the exception, and deliberately so. Find All is a window of its own, where
/// taking the keyboard away would take it out of the list being worked; this panel sits
/// beside the text in the same window, and a hand already on the mouse has pointed at a
/// heading rather than stepped towards it. So a click goes: both panes scroll, and the
/// caret lands on the heading line with the source pane holding the keyboard, ready to
/// type. Without that last part the caret is placed but never drawn - Monaco hides it
/// while the editor is blurred - and the click looks like it left the cursor nowhere.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Set while the panel's selection is being moved to follow the document, so the
    /// SelectionChanged that results is not mistaken for the user picking a row.
    ///
    /// Without it the two feed each other: following the caret would select a row, selecting
    /// a row would scroll the editor to it, and a document being read would drag itself
    /// heading by heading. ListView raises SelectionChanged synchronously from the setter,
    /// so the flag is only ever true for the length of one assignment.
    /// </summary>
    private bool _followingOutline;

    private void InitializeOutline()
    {
        OutlineList.SelectionChanged += OnOutlineSelectionChanged;
        OutlineList.KeyDown += OnOutlineKeyDown;
        OutlineList.GotFocus += OnOutlineGotFocus;

        // handledEventsToo, where the others are plain subscriptions. A tap is the one
        // event here a ListViewItem may have marked handled on its way past - that is how
        // the container claims a click for selection - and a click that selects a row is
        // exactly the click this needs to hear about.
        OutlineList.AddHandler(
            UIElement.TappedEvent, new TappedEventHandler(OnOutlineTapped), handledEventsToo: true);

        // handledEventsToo for the same reason: the ScrollViewer inside the list is free to
        // claim a pointer gesture on its way past, and the empty space it covers is exactly
        // where this one is aimed.
        OutlineList.AddHandler(
            UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(OnOutlineDoubleTapped), handledEventsToo: true);

        // ContextRequested rather than RightTapped, so the Menu key and a press-and-hold raise it
        // too; handled events, because a ListViewItem marks them on its way.
        OutlineList.AddHandler(
            UIElement.ContextRequestedEvent,
            new Windows.Foundation.TypedEventHandler<UIElement, ContextRequestedEventArgs>(OnOutlineContextRequested),
            handledEventsToo: true);

        OutlineList.SetExpanded = SetOutlineSectionExpanded;

        OutlineFilterBox.GotFocus += OnOutlineGotFocus;
        OutlineFilterBox.KeyDown += OnOutlineFilterKeyDown;

        // The standing clear button: shown whenever the box's own is not. See the XAML.
        OutlineFilterBox.GotFocus += (_, _) => UpdateOutlineClearButton();
        OutlineFilterBox.LostFocus += (_, _) => UpdateOutlineClearButton();
        OutlineFilterBox.TextChanged += (_, _) => UpdateOutlineClearButton();
        OutlineFilterBox.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateOutlineClearButton());
        OutlineFilterClear.Click += (_, _) => ViewModel.OutlineFilter = string.Empty;

        OutlineSplitter.CurrentWidth = () => ViewModel.OutlineWidth;
        OutlineSplitter.WidthChanged += OnOutlineSplitterDragged;

        ViewModel.OutlineSelectionChanged += OnOutlineFollowRequested;
        ViewModel.OutlineFocusRequested += OnOutlineFocusRequested;
    }

    /// <summary>
    /// Shows the standing clear button while the filter has text and the box has no focus -
    /// the one case in which WinUI hides the box's own - and hides it with the box.
    /// </summary>
    private void UpdateOutlineClearButton() =>
        OutlineFilterClear.Visibility =
            OutlineFilterBox.Visibility == Visibility.Visible
            && OutlineFilterBox.FocusState == FocusState.Unfocused
            && !string.IsNullOrEmpty(OutlineFilterBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

    // ------------------------------------------------------------------- focus

    /// <summary>
    /// Both the list and the filter box report focus, because both are the panel as far as
    /// the rest of the app is concerned: what matters to the Format menu is that the
    /// keyboard is not in a document pane, not which half of the panel holds it.
    /// </summary>
    private void OnOutlineGotFocus(object sender, RoutedEventArgs e) =>
        ViewModel.NotifyOutlineFocused();

    /// <summary>
    /// Puts the keyboard in the panel, on the followed row when there is one.
    ///
    /// Focusing the list rather than the filter box: the panel is for getting somewhere, and
    /// arriving on the section you are already in means the arrow keys work from where you
    /// are. The filter is a Tab away for anyone who wants it.
    /// </summary>
    private void OnOutlineFocusRequested(object? sender, EventArgs e)
    {
        if (!ViewModel.IsOutlineOnScreen)
        {
            return;
        }

        // Asked of the rows rather than of ListView.Items, here and below. Items and
        // ItemsSource are two different collections, and which one answers for the other
        // once ItemsSource is bound is a detail of the control; the collection this window
        // filled is not in any doubt.
        //
        // Nothing listed but a filter is still possible: a real outline narrowed to nothing
        // has a filter box worth landing on. A document with no headings at all has no
        // filter box either - it is hidden along with everything else there is nothing to
        // narrow - so the list is the only thing left to take the keyboard.
        bool focused = ViewModel.OutlineRows.Count == 0 && ViewModel.HasOutlineHeadings
            ? OutlineFilterBox.Focus(FocusState.Programmatic)

            // No row is pre-selected when none is already followed, which happens only where
            // no heading owns the caret's line - above the first one. Selecting the first
            // heading to fill the gap would scroll the document somewhere nobody asked to
            // go; the first Down does that, and says so.
            : OutlineList.Focus(FocusState.Programmatic);

        // Said rather than waited for. GotFocus reports the same thing a moment later and
        // the flag is idempotent, but the whole of the panel's behavior hangs off it - what
        // Escape does, and whether the Format menu is available - so it is not left resting
        // on a routed event arriving from a control that has only just been shown.
        if (focused)
        {
            ViewModel.NotifyOutlineFocused();
        }
    }

    // -------------------------------------------------------------- navigation

    /// <summary>
    /// Moving through the list shows each heading without taking the keyboard away from it,
    /// so the arrow keys keep working - the same bargain the Find All results make.
    /// </summary>
    private async void OnOutlineSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A row leaving the list can take the selection with it. That is the panel redrawing, not
        // the user picking anything, and the highlight is put back once it has finished.
        if (_followingOutline || ViewModel.IsUpdatingOutlineRows)
        {
            return;
        }

        await ViewModel.GoToOutlineRowAsync(OutlineList.SelectedIndex, focusEditor: false);
    }

    private async void OnOutlineKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                await ViewModel.GoToOutlineRowAsync(OutlineList.SelectedIndex, focusEditor: true);
                break;

            // Left and Right are a tree's: open, then step in; close, then step out. Stepping
            // shows the section in the document, as Up and Down do.
            case VirtualKey.Right when OutlineList.SelectedItem is OutlineRowViewModel { CanExpand: true } row:
                e.Handled = true;

                if (row.IsExpanded)
                {
                    MoveToOutlineRow(OutlineList.SelectedIndex + 1);
                }
                else
                {
                    SetOutlineSectionExpanded(row, expand: true);
                }

                break;

            case VirtualKey.Left when OutlineList.SelectedItem is OutlineRowViewModel row:
                e.Handled = true;

                if (row.IsExpanded)
                {
                    SetOutlineSectionExpanded(row, expand: false);
                }
                else
                {
                    MoveToOutlineRow(ViewModel.OutlineParentOf(row));
                }

                break;

            // The way back out for anyone who arrived by keyboard. Without it the panel is
            // a room with the door on the other side of a Tab cycle.
            case VirtualKey.Escape:
                e.Handled = true;
                await ViewModel.LeaveOutlineAsync();
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// A click on a row: shows the section, and hands the keyboard to the source pane with
    /// the caret at the start of the heading line.
    ///
    /// This runs after the SelectionChanged the same click raised, which has already done
    /// the scrolling; what is left is the focus. Asking for the jump a second time costs a
    /// repeat of a move that is already where it is going, which is nothing on screen.
    ///
    /// The second click of a double-click arrives here too, on the row the first one went
    /// to, and does that same harmless nothing - which is why a double-click on a row has
    /// no handler of its own. One gesture, one answer. The DoubleTapped handler below is
    /// for the space beneath the rows, and leaves the rows alone.
    /// </summary>
    private async void OnOutlineTapped(object sender, TappedRoutedEventArgs e)
    {
        // Only a click that landed on a row. The list is taller than its contents for any
        // document shorter than the panel, and a click in the space below the last heading
        // selects nothing - so without this, pointing at empty space would take the editor
        // to whatever row was picked last.
        //
        // Nor one on a chevron, which has already done what it does.
        if (!IsOutlineRow(e.OriginalSource) || IsOutlineChevron(e.OriginalSource))
        {
            return;
        }

        await ViewModel.GoToOutlineRowAsync(OutlineList.SelectedIndex, focusEditor: true);
    }

    /// <summary>
    /// A double-click in the empty space below the headings does what Alt+4 does: docks the
    /// panel, or moves it to the window's edge (P29).
    ///
    /// Undiscoverable on purpose: it is a shortcut for the hand already on the mouse, and the
    /// pin and Alt+4 are the ways that say so. A double-click on a row is the row's business
    /// (see OnOutlineTapped), and one on the scroll bar is someone paging the list quickly -
    /// neither should move anything.
    ///
    /// Asked whether the outline is switched on rather than toggled blindly, so a gesture that
    /// arrives after the preference turned it off cannot bring it back.
    /// </summary>
    private void OnOutlineDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!ViewModel.ShowOutline || IsOutlineRow(e.OriginalSource) || IsInScrollBar(e.OriginalSource))
        {
            return;
        }

        e.Handled = true;
        ViewModel.ToggleOutlineCommand.Execute(null);
    }

    private static bool IsInScrollBar(object? source)
    {
        DependencyObject? node = source as DependencyObject;

        while (node is not null and not Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
        {
            node = VisualTreeHelper.GetParent(node);
        }

        return node is not null;
    }

    /// <summary>
    /// Whether a pointer event started inside one of the list's rows.
    ///
    /// Walked up the visual tree rather than asked of the source directly: what gets hit is
    /// the TextBlock the row draws, and the row itself is a parent or three above it.
    /// </summary>
    private static bool IsOutlineRow(object? source) => OutlineItemAt(source) is not null;

    private static ListViewItem? OutlineItemAt(object? source)
    {
        DependencyObject? node = source as DependencyObject;

        while (node is not null and not ListViewItem)
        {
            node = VisualTreeHelper.GetParent(node);
        }

        return node as ListViewItem;
    }

    /// <summary>
    /// Escape clears the filter before it leaves the panel, and Down steps into the list.
    ///
    /// Clearing first because that is what the box in front of you is for: a filter typed by
    /// mistake should cost one Escape to undo, not a trip back to the panel to empty it by
    /// hand. A second Escape, with nothing left to clear, leaves.
    /// </summary>
    private async void OnOutlineFilterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape when !string.IsNullOrEmpty(ViewModel.OutlineFilter):
                e.Handled = true;
                ViewModel.OutlineFilter = string.Empty;
                break;

            case VirtualKey.Escape:
                e.Handled = true;
                await ViewModel.LeaveOutlineAsync();
                break;

            case VirtualKey.Down when ViewModel.OutlineRows.Count > 0:
                e.Handled = true;
                OutlineList.Focus(FocusState.Programmatic);
                break;

            case VirtualKey.Enter when ViewModel.OutlineRows.Count > 0:
                e.Handled = true;
                await ViewModel.GoToOutlineRowAsync(
                    Math.Max(0, OutlineList.SelectedIndex), focusEditor: true);
                break;

            default:
                break;
        }
    }

    // ----------------------------------------------------------------- sections

    /// <summary>
    /// The chevron takes the press before its row does, so clicking it neither selects the row
    /// nor goes to the heading. A row with no chevron lets the press through, to be the row's.
    /// </summary>
    private void OnOutlineChevronPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border { DataContext: OutlineRowViewModel { CanExpand: true } } chevron
            && e.GetCurrentPoint(chevron).Properties.IsLeftButtonPressed)
        {
            e.Handled = chevron.CapturePointer(e.Pointer);
        }
    }

    /// <summary>
    /// Acts on release, and only over the chevron, so a press can be taken back by sliding off
    /// it and a finger scrolling the list does not collapse whatever it landed on.
    /// </summary>
    private void OnOutlineChevronReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { DataContext: OutlineRowViewModel row, PointerCaptures.Count: > 0 } chevron)
        {
            return;
        }

        e.Handled = true;
        chevron.ReleasePointerCapture(e.Pointer);

        Windows.Foundation.Point at = e.GetCurrentPoint(chevron).Position;

        if (at.X >= 0 && at.Y >= 0 && at.X <= chevron.ActualWidth && at.Y <= chevron.ActualHeight)
        {
            SetOutlineSectionExpanded(row, !row.IsExpanded);
        }
    }

    /// <summary>Whether a pointer event started on a chevron that does something.</summary>
    private static bool IsOutlineChevron(object? source)
    {
        for (DependencyObject? node = source as DependencyObject;
             node is not null and not ListViewItem;
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is Border { Name: "OutlineChevron" } chevron)
            {
                return chevron.DataContext is OutlineRowViewModel { CanExpand: true };
            }
        }

        return false;
    }

    private void SetOutlineSectionExpanded(OutlineRowViewModel row, bool expand) =>
        KeepingOutlineFocus(() => ViewModel.SetOutlineSectionExpanded(row, expand));

    /// <summary>
    /// Runs a change to the rows, and leaves the keyboard on the highlighted row if a row had it:
    /// the one it was on may have just been folded away.
    /// </summary>
    private void KeepingOutlineFocus(Action change)
    {
        bool hadFocus = OutlineItemAt(FocusManager.GetFocusedElement(OutlineList.XamlRoot)) is OutlineTreeItem;

        change();

        if (hadFocus && OutlineList.SelectedIndex >= 0)
        {
            FocusOutlineRow(OutlineList.SelectedIndex);
        }
    }

    /// <summary>Selects a row as the arrow keys would, and puts the keyboard on it.</summary>
    private void MoveToOutlineRow(int index)
    {
        if (index >= 0 && index < ViewModel.OutlineRows.Count)
        {
            OutlineList.SelectedIndex = index;
            FocusOutlineRow(index);
        }
    }

    /// <summary>The layout is for a row that has only just been scrolled to, and has no container yet.</summary>
    private void FocusOutlineRow(int index)
    {
        OutlineList.ScrollIntoView(ViewModel.OutlineRows[index]);
        OutlineList.UpdateLayout();
        (OutlineList.ContainerFromIndex(index) as ListViewItem)?.Focus(FocusState.Keyboard);
    }

    /// <summary>
    /// The outline's menu. On a row it offers that section; anywhere else in the list, only the
    /// two items that act on all of them. None of them is a <c>Writes(...)</c>: collapsing
    /// changes the panel and never the document.
    /// </summary>
    private void OnOutlineContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (!ViewModel.HasOutlineRows || IsInScrollBar(e.OriginalSource))
        {
            return;
        }

        e.Handled = true;

        ListViewItem? item = OutlineItemAt(e.OriginalSource);
        var menu = new MenuFlyout();

        if (item?.Content is OutlineRowViewModel row)
        {
            bool expand = row.CanExpand && !row.IsExpanded;

            var toggle = new MenuFlyoutItem { Text = expand ? "Expand" : "Collapse", IsEnabled = row.CanExpand };
            toggle.Click += (_, _) => SetOutlineSectionExpanded(row, expand);

            menu.Items.Add(toggle);
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var collapseAll = new MenuFlyoutItem { Text = "Collapse All", IsEnabled = ViewModel.CanCollapseOutline };
        collapseAll.Click += (_, _) => KeepingOutlineFocus(ViewModel.CollapseAllOutlineSections);

        var expandAll = new MenuFlyoutItem { Text = "Expand All", IsEnabled = ViewModel.CanExpandOutline };
        expandAll.Click += (_, _) => KeepingOutlineFocus(ViewModel.ExpandAllOutlineSections);

        menu.Items.Add(collapseAll);
        menu.Items.Add(expandAll);

        FrameworkElement target = item ?? (FrameworkElement)OutlineList;

        if (e.TryGetPosition(target, out Windows.Foundation.Point point))
        {
            menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        }
        else
        {
            menu.ShowAt(target);
        }
    }

    // ---------------------------------------------------------------- following

    /// <summary>
    /// Moves the highlight to the section the document is now showing.
    ///
    /// The row is brought into view only when the panel does not hold the keyboard. Scrolling
    /// a list out from under someone who is reading it is the one thing an automatic
    /// selection must not do, and while they are in the panel they can see where they are
    /// anyway.
    /// </summary>
    private void OnOutlineFollowRequested(object? sender, int index)
    {
        if (OutlineList.SelectedIndex == index)
        {
            return;
        }

        _followingOutline = true;

        try
        {
            OutlineList.SelectedIndex = index;
        }
        finally
        {
            _followingOutline = false;
        }

        if (!ViewModel.OutlineHasFocus && index >= 0 && index < ViewModel.OutlineRows.Count)
        {
            // The row object itself, which is what ScrollIntoView wants and what avoids
            // going back through ListView.Items for it.
            OutlineList.ScrollIntoView(ViewModel.OutlineRows[index]);
        }
    }

    // ------------------------------------------------------------------ resize

    /// <summary>
    /// The window width is passed in so the panel can be stopped from taking the document's
    /// room. The handle knows how far it has been dragged and nothing else.
    /// </summary>
    private void OnOutlineSplitterDragged(object? sender, double width) =>
        ViewModel.SetOutlineWidth(width, RootGrid.ActualWidth);

    /// <summary>
    /// Pulls the panel back inside a window that has been made narrower.
    ///
    /// A width remembered at 1900 pixels is most of an 800-pixel window, and a saved layout
    /// from a docked monitor is exactly how that happens.
    ///
    /// Only the width on screen moves; the remembered one is left for a drag to change.
    /// </summary>
    private void ClampOutlineWidth()
    {
        if (RootGrid.ActualWidth > 0)
        {
            ViewModel.FitOutlineWidth(RootGrid.ActualWidth);
        }
    }

    // ------------------------------------------------------------ accelerators

    /// <summary>
    /// Whether the keyboard is in an editable field of the window's own.
    ///
    /// Asked by the Edit accelerators before they run. See the note beside RunEdit in
    /// RegisterAccelerators for why this could be taken for granted until the outline
    /// panel's filter box existed.
    ///
    /// Deliberately a check for the control type rather than for the outline in particular.
    /// The next text box to be added to this window will need the same answer, and finding
    /// out that it did not get it means finding out that Ctrl+A selected a document.
    /// </summary>
    private bool IsTextInputFocused() =>
        FocusManager.GetFocusedElement(this.Content?.XamlRoot) is TextBox or RichEditBox or AutoSuggestBox;
}
