// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.App.Controls;
using PaulTechGuy.MQ.App.ViewModels;
using PaulTechGuy.MQ.Domain;
using Windows.System;
using Windows.UI.Core;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The comments sidebar's behavior: the cards' buttons, the keys in a card's box, and putting
/// the keyboard or the view where the view model asks.
///
/// Split out like the outline panel's, for the same reason. The decisions are all in
/// <see cref="MainViewModel"/>; this is only the part that has to touch controls.
/// </summary>
public sealed partial class MainWindow
{
    private void InitializeReview()
    {
        ViewModel.ReviewCommentFocusRequested += (_, card) => FocusReviewCard(card);
        ViewModel.ReviewCommentRevealRequested += (_, card) => BringReviewCardIntoView(card);

        // Escape with the pointer on an open note closes it, wherever the keyboard is in the
        // window. Only Escape nothing else handled - a box being written cancels first - and
        // the preview passes on its own unused Escape the same way (the "escape" command).
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Escape && ViewModel.CollapseHoveredNote())
            {
                e.Handled = true;
            }
        }), handledEventsToo: false);

        // End Commenting collapses as its question appears, and the keyboard would be left on a
        // button that is no longer there. Keep Commenting is the answer that loses nothing.
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsEndWarningVisible) && ViewModel.IsEndWarningVisible)
            {
                DispatcherQueue.TryEnqueue(() => KeepCommentingButton.Focus(FocusState.Programmatic));
            }

            // A new line that is cut as the last one was raises no trimmed-changed, so the
            // tooltip is brought up to date here. Queued, so the binding has put the text in first.
            if (e.PropertyName == nameof(MainViewModel.ReviewStatus))
            {
                DispatcherQueue.TryEnqueue(UpdateReviewStatusTip);
            }
        };
    }

    private void OnReviewStatusTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args) =>
        UpdateReviewStatusTip();

    /// <summary>
    /// The status line under Comments carries its whole text as a tooltip while the panel cuts
    /// it short, and no tooltip while it fits: a hover that repeats what is already on screen
    /// says nothing.
    /// </summary>
    private void UpdateReviewStatusTip() =>
        ToolTipService.SetToolTip(ReviewStatusText, ReviewStatusText.IsTextTrimmed ? ReviewStatusText.Text : null);

    private static ReviewCommentViewModel? CardOf(object sender) =>
        (sender as FrameworkElement)?.Tag as ReviewCommentViewModel;

    private void OnReviewEditClick(object sender, RoutedEventArgs e) =>
        ViewModel.EditCommentCommand.Execute(CardOf(sender));

    private void OnReviewDeleteClick(object sender, RoutedEventArgs e) =>
        ViewModel.DeleteCommentCommand.Execute(CardOf(sender));

    private void OnReviewSaveClick(object sender, RoutedEventArgs e) =>
        ViewModel.SaveCommentCommand.Execute(CardOf(sender));

    /// <summary>
    /// The card being written, in the order the keyboard walks it: the box, the type chip, Save
    /// unless it is grayed, then the X in the first line's corner that cancels. Found from the
    /// box, which shares the card's panel with the first line and the row holding the chip and
    /// Save. Looked for in those rows only: the box's own template has a Button in it, its clear
    /// button.
    /// </summary>
    private static List<Control> WritingOrder(TextBox box)
    {
        List<Control> order = [box];

        if (box.Parent is Panel card && ChipRow(card) is { } row)
        {
            order.AddRange(row.Children.OfType<DropDownButton>());
            order.AddRange(ShownButtons(row));
            order.AddRange(card.Children.OfType<Panel>().Where(p => p != row).SelectMany(ShownButtons));
        }

        return order;
    }

    /// <summary>A row's buttons that can take the keyboard: shown, not grayed, and not the chip, which is a Button too.</summary>
    private static IEnumerable<Button> ShownButtons(Panel row) =>
        row.Children.OfType<Button>()
            .Where(b => b is not DropDownButton && b.Visibility == Visibility.Visible && b.IsEnabled);

    /// <summary>The card's row holding the type chip and its command: the one panel of the card with the chip in it.</summary>
    private static Panel? ChipRow(Panel card) =>
        card.Children.OfType<Panel>().FirstOrDefault(p => p.Children.OfType<DropDownButton>().Any());

    /// <summary>
    /// The box of the card a chip or a button belongs to: up through its row to the card's
    /// panel - the first one up that holds a box.
    /// </summary>
    private static TextBox? BoxOf(object sender)
    {
        for (DependencyObject? node = (sender as FrameworkElement)?.Parent; node is not null; node = (node as FrameworkElement)?.Parent)
        {
            if (node is Panel panel && panel.Children.OfType<TextBox>().FirstOrDefault() is { } box)
            {
                return box;
            }
        }

        return null;
    }

    /// <summary>
    /// Tab and Shift+Tab through the card being written: box, type, Save, Cancel, and back the
    /// same way. Stated here because the repeater's own tab order does not keep to it. Tab from
    /// Cancel is left alone - it already goes on to the footer - and Share Review... sends
    /// Shift+Tab back here (see OnReviewShareKeyDown), so the sequence runs the same in both
    /// directions.
    /// </summary>
    private void OnReviewSaveKeyDown(object sender, KeyRoutedEventArgs e) => MoveInCard(sender, e);

    /// <summary>
    /// The type chip's Tab and Shift+Tab, on a card being written. On a card being read the chip
    /// keeps the repeater's own order.
    /// </summary>
    private void OnReviewTypeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (CardOf(sender) is { IsEditing: true })
        {
            MoveInCard(sender, e);
        }
    }

    private static void MoveInCard(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Tab || BoxOf(sender) is not { } box)
        {
            return;
        }

        bool shift = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        List<Control> order = WritingOrder(box);

        int at = order.IndexOf((Control)sender);
        int next = shift ? at - 1 : at + 1;

        if (at < 0 || next < 0 || next >= order.Count)
        {
            return;
        }

        e.Handled = true;
        order[next].Focus(FocusState.Keyboard);
    }

    /// <summary>Shift+Tab from Share Review... goes back to Cancel on the card being written, if there is one.</summary>
    private void OnReviewShareKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (e.Key != VirtualKey.Tab || !shift
            || ViewModel.ReviewComments.FirstOrDefault(c => c.IsEditing) is not { } card
            || ReviewCards.TryGetElement(ViewModel.ReviewComments.IndexOf(card)) is not { } element
            || FindDescendant<TextBox>(element) is not { } box)
        {
            return;
        }

        e.Handled = true;
        WritingOrder(box)[^1].Focus(FocusState.Keyboard);
    }

    /// <summary>The card whose type flyout is open: the flyout's items are not in the card's tree.</summary>
    private ReviewCommentViewModel? _typeFlyoutCard;

    /// <summary>The chip whose flyout is open, to find the card's box again after a pick.</summary>
    private FrameworkElement? _typeFlyoutChip;

    /// <summary>
    /// Ticks the card's type, and shows each type's shortcut while the card is being written -
    /// the only time Ctrl+1 to Ctrl+5 mean anything, since they are keys in the box.
    /// </summary>
    private void OnReviewTypeFlyoutOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout || flyout.Target is not FrameworkElement chip || CardOf(chip) is not { } card)
        {
            return;
        }

        _typeFlyoutCard = card;
        _typeFlyoutChip = chip;

        int shortcut = 0;

        foreach (RadioMenuFlyoutItem item in flyout.Items.OfType<RadioMenuFlyoutItem>())
        {
            shortcut++;
            item.IsChecked = item.Tag is string name && name == card.EditType.ToString();
            item.KeyboardAcceleratorTextOverride = card.IsEditing ? $"Ctrl+{shortcut}" : string.Empty;
        }
    }

    private void OnReviewTypeClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string name
            || !Enum.TryParse(name, out ReviewCommentType type)
            || _typeFlyoutCard is not { } card)
        {
            return;
        }

        SetCommentType(card, type);

        // On a card being written, picking a type is usually the last step, so Save is next.
        // Done once the flyout has closed: closing hands the keyboard back to the chip, and a
        // focus set before that would be taken straight back.
        _focusSaveAfterTypePick = card.IsEditing;
    }

    /// <summary>Set by a pick on a card being written; the flyout's Closed moves the keyboard to Save.</summary>
    private bool _focusSaveAfterTypePick;

    /// <summary>
    /// After a type is picked with a click or Enter, the keyboard goes to Save - or back to the
    /// box, while an empty box has Save grayed, since a grayed button cannot take it. Ctrl+1 to
    /// Ctrl+5 never come here: they are typed in the box, and the keyboard stays there.
    /// </summary>
    private void OnReviewTypeFlyoutClosed(object? sender, object e)
    {
        if (!_focusSaveAfterTypePick || _typeFlyoutChip is not { } chip || BoxOf(chip) is not { } box)
        {
            return;
        }

        _focusSaveAfterTypePick = false;

        DispatcherQueue.TryEnqueue(() =>
        {
            Control target = WritingOrder(box).OfType<Button>()
                .FirstOrDefault(b => b is not DropDownButton && b.Content as string == "Save") ?? (Control)box;

            target.Focus(FocusState.Keyboard);
        });
    }

    private async void SetCommentType(ReviewCommentViewModel card, ReviewCommentType type)
    {
        try
        {
            await ViewModel.SetCommentTypeAsync(card, type).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Raised from a click or a key; nothing above this catches for it.
            _logger.LogWarning(ex, "Could not set a comment's type.");
        }
    }

    /// <summary>
    /// An arrow key does not take the keyboard off a card being written. Up on the box's first
    /// line, or an arrow on the chip or Save, is not handled by them, and the framework's
    /// directional navigation then moved the keyboard to the next card - leaving the comment
    /// unsaved, and its box still open, with nothing said. Only arrows are held: Tab still goes
    /// on to the footer, a click anywhere still lands, and moving between the card's own
    /// controls with an arrow is left alone.
    /// </summary>
    private void OnReviewCardLosingFocus(object sender, LosingFocusEventArgs args)
    {
        if (args.Direction is not (FocusNavigationDirection.Up or FocusNavigationDirection.Down
                or FocusNavigationDirection.Left or FocusNavigationDirection.Right)
            || sender is not UIElement card
            || CardOf(card) is not { IsEditing: true }
            || (args.NewFocusedElement is { } next && IsWithin(next, card)))
        {
            return;
        }

        if (args.TryCancel())
        {
            args.Handled = true;
        }
    }

    private static bool IsWithin(DependencyObject node, DependencyObject container)
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, container))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The card's note started or stopped being cut at its six lines. Ignored while the card is
    /// open, where nothing is cut: the note is no shorter for being shown whole, and the link
    /// has to stay to close it again.
    /// </summary>
    private void OnCommentTextTrimmedChanged(object? sender, EventArgs e)
    {
        if (sender is CommentText text && CardOf(text) is { IsNoteExpanded: false } card)
        {
            card.IsNoteLong = text.IsTrimmed;
        }
    }

    private void OnCommentMoreClick(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
        {
            card.IsNoteExpanded = !card.IsNoteExpanded;
        }
    }

    private void OnReviewCancelClick(object sender, RoutedEventArgs e) =>
        ViewModel.CancelCommentCommand.Execute(CardOf(sender));

    /// <summary>
    /// A click on a card, away from its buttons and its box, finds its passage in the preview.
    /// The buttons and the box handle their own pointer, so a tap reaching here was on the card.
    /// </summary>
    private void OnReviewCardTapped(object sender, TappedRoutedEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;

        if (IsInside<ButtonBase>(source) || IsInside<TextBox>(source))
        {
            return;
        }

        ViewModel.RevealCommentCommand.Execute(CardOf(sender));
    }

    /// <summary>
    /// Ctrl+Enter saves, Escape cancels and Ctrl+1 to Ctrl+5 set the type, in PreviewKeyDown because the box accepts Return:
    /// by KeyDown it has already put the line break in.
    ///
    /// Tab goes to the type chip, then Save and Cancel. Said here rather than left to
    /// tab order, which inside a repeater of cards went elsewhere; Shift+Tab is left alone.
    /// </summary>
    private void OnReviewBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card)
        {
            return;
        }

        bool control = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);

        bool shift = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        // Tab goes on to the type chip; see WritingOrder.
        if (e.Key == VirtualKey.Tab && !shift && !control
            && sender is TextBox tabbed
            && WritingOrder(tabbed) is { Count: > 1 } order)
        {
            e.Handled = true;
            order[1].Focus(FocusState.Keyboard);
            return;
        }

        // Ctrl+1 to Ctrl+5: the type, in the flyout's order, without leaving the box. Taken here,
        // before the window's accelerators, where Ctrl+1 to Ctrl+9 choose a tab. Not with Alt down:
        // Ctrl+Alt is AltGr on many keyboards, and AltGr with a digit types a character.
        bool alt = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (control && !shift && !alt && e.Key is >= VirtualKey.Number1 and <= VirtualKey.Number5)
        {
            e.Handled = true;
            SetCommentType(card, ReviewCommentTypes.All[e.Key - VirtualKey.Number1]);
            return;
        }

        // The five styles a comment may carry, on the keys Word uses where it has them. Each wraps
        // the selection in its markup, or takes it off again; see CommentMarkup.Toggle. Handled
        // here, before the window's own accelerators for the same keys - Ctrl+B there is Bold on
        // the document, and Ctrl+Shift+H is Replace All.
        CommentStyle? style = (e.Key, control, shift) switch
        {
            (VirtualKey.B, true, false) => CommentStyle.Bold,
            (VirtualKey.I, true, false) => CommentStyle.Italic,
            (VirtualKey.U, true, false) => CommentStyle.Underline,
            (VirtualKey.H, true, true) => CommentStyle.Highlight,
            ((VirtualKey)192, true, false) => CommentStyle.Code,
            _ => null,
        };

        if (style is { } chosen && sender is TextBox box)
        {
            e.Handled = true;

            (string text, int start, int length) = CommentMarkup.Toggle(
                box.Text, box.SelectionStart, box.SelectionLength, chosen);

            box.Text = text;
            box.Select(start, length);
            return;
        }

        if (e.Key == VirtualKey.Enter && control)
        {
            e.Handled = true;
            ViewModel.SaveCommentCommand.Execute(card);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            ViewModel.CancelCommentCommand.Execute(card);
        }
    }

    /// <summary>Puts the keyboard in a card's box: a new draft, Edit, or a second request while one is open.</summary>
    /// <remarks>
    /// Tried several times rather than once, and checked rather than trusted. A new card comes
    /// from a click on the page's Comment button, so the keyboard is in the WebView when this
    /// runs, and the card was added a moment ago: the repeater may not have realized it, its box
    /// may still be collapsed while the edit face is bound in, and a focus request made while the
    /// WebView is still handling the click it sent is turned down. Each of those fails silently -
    /// Focus answers false and nothing else happens - which is how the first version, one
    /// attempt on the next tick, left the reader clicking into the box by hand.
    /// </remarks>
    private async void FocusReviewCard(ReviewCommentViewModel card)
    {
        try
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(attempt == 0 ? 0 : 40).ConfigureAwait(true);

                if (!card.IsEditing || ViewModel.ReviewComments.IndexOf(card) < 0)
                {
                    return;
                }

                ReviewCards.UpdateLayout();

                if (BringReviewCardIntoView(card) is not { } element
                    || FindDescendant<TextBox>(element) is not { Visibility: Visibility.Visible } box)
                {
                    continue;
                }

                box.UpdateLayout();

                if (box.ActualHeight > 0 && box.Focus(FocusState.Programmatic)
                    && ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box))
                {
                    box.SelectionStart = box.Text.Length;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            // Raised from an event; nothing above this catches for it.
            _logger.LogWarning(ex, "Could not put the keyboard in a comment card.");
        }
    }

    private void OnReviewCardPointerEntered(object sender, PointerRoutedEventArgs e) =>
        ViewModel.HoverCard(CardOf(sender));

    private void OnReviewCardPointerExited(object sender, PointerRoutedEventArgs e) =>
        ViewModel.HoverCard(null);

    private UIElement? BringReviewCardIntoView(ReviewCommentViewModel card)
    {
        int index = ViewModel.ReviewComments.IndexOf(card);

        if (index < 0)
        {
            return null;
        }

        UIElement element = ReviewCards.GetOrCreateElement(index);
        element.UpdateLayout();
        element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });

        return element;
    }

    private static bool IsInside<T>(DependencyObject? node)
        where T : DependencyObject
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T)
            {
                return true;
            }
        }

        return false;
    }
}
