// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.App.ViewModels;
using PaulTechGuy.MQ.Domain;
using Windows.Foundation;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The right-click menus for the two panes.
///
/// Both are ordinary WinUI MenuFlyouts, which is the whole point of them. The panes are web
/// content, and each used to bring its own menu: Monaco drew one in the DOM for the source
/// pane and Chromium drew a native one for the preview. Three menus from three toolkits
/// could never be made to match, and the preview's followed Edge's dark mode rather than
/// the app's theme, so it came up dark in a light window. Both are switched off now. The
/// panes report the click across the bridge and these go up instead, styled from
/// Themes/Menus.xaml along with the header menu bar.
///
/// Built in code rather than declared in MainWindow.xaml because a WinUI resource
/// dictionary will not take x:Name, so a declared menu's items could not be reached to
/// enable and hide them per click - which is most of what the code below does. The
/// recent-files submenu is built the same way, a few hundred lines further up.
///
/// They are built once and kept. A context menu is opened often, and rebuilding one every
/// time would throw away the flyout the framework has already measured.
///
/// The third right-click menu in the window is the tab strip's, in
/// MainWindow.TabContextMenu.cs. It is kept apart because it is not one of these: it is
/// raised by a XAML event rather than reported over the bridge, and it is fitted to the tab
/// that was clicked rather than to what the pointer was over.
/// </summary>
public sealed partial class MainWindow
{
    private MenuFlyout? _sourceMenu;
    private MenuFlyout? _previewMenu;

    // Preview items that appear only when the pointer was over something they apply to.
    private MenuFlyoutItem? _copyLinkItem;
    private MenuFlyoutItem? _copyImageItem;

    // The picture under the pointer, when it can open in a window of its own.
    private MenuFlyoutItem? _openImageWindowItem;
    private MenuFlyoutItem? _openImageWindowMaximizedItem;
    private MenuFlyoutSeparator? _targetSeparator;

    // The four about a diagram, and the rule between them and the exports below.
    private MenuFlyoutItem? _openDiagramItem;
    private MenuFlyoutItem? _openDiagramMaximizedItem;
    private MenuFlyoutItem? _copyDiagramPngItem;
    private MenuFlyoutItem? _copyDiagramSvgItem;
    private MenuFlyoutItem? _commentDiagramItem;
    private MenuFlyoutSeparator? _diagramSeparator;

    // Items that need a selection to mean anything. The two Copy items are separate
    // because they copy from different places: the editor's selection and the preview's.
    private MenuFlyoutItem? _cutItem;

    // Undo and Redo follow the toolbar's answer, which already folds in read-only.
    private MenuFlyoutItem? _undoItem;
    private MenuFlyoutItem? _redoItem;
    private MenuFlyoutItem? _sourceCopyItem;
    private MenuFlyoutItem? _previewCopyItem;

    // Items that need a document with something in it.
    private readonly List<MenuFlyoutItem> _contentItems = [];

    // Items that change the document, grayed on a read-only one. The write would be turned
    // away there anyway; graying says so before the click rather than after it. An item can be
    // in both lists, and then it needs both answers.
    private readonly List<MenuFlyoutItem> _writingItems = [];

    // The Text Color and Background Color submenus. A submenu is not a MenuFlyoutItem, so it
    // cannot join the two lists above, and graying only its items leaves a lit row that opens
    // onto nothing but gray. It takes both answers itself: content, and a writable document.
    private readonly List<MenuFlyoutSubItem> _colorMenus = [];

    // Each color's item in the two submenus, by name, so the one the shortcut would apply can
    // show the shortcut beside it. Which one that is changes with
    // every pick, and the source menu is built once, so it is set each time the menu opens.
    private readonly Dictionary<string, MenuFlyoutItem> _textColorItems = [];
    private readonly Dictionary<string, MenuFlyoutItem> _fillColorItems = [];

    /// <summary>
    /// The spelling suggestions, built once and relabeled per click.
    ///
    /// A fixed set of slots rather than items created and destroyed each time, because this file
    /// keeps its menus rather than rebuilding them - see the note at the top. There are always
    /// AppSettings.MaximumSpellSuggestionCount of them and the click shows as many as it has
    /// words for, so changing the setting needs no rebuild.
    ///
    /// Deliberately not in _contentItems: those are enabled by whether the document has any text,
    /// and these are shown by whether the pointer was on a misspelling. Putting them in both
    /// lists would have the two rules fighting.
    /// </summary>
    private MenuFlyoutItem[]? _suggestionItems;
    private MenuFlyoutItem? _noSuggestionsItem;
    private MenuFlyoutItem? _deleteRepeatedItem;
    private MenuFlyoutItem? _addToDictionaryItem;
    private MenuFlyoutSeparator? _spellingSeparator;

    /// <summary>The misspelling that was right-clicked, captured for the item handlers.</summary>
    private SpellingHit? _clickedSpelling;

    /// <summary>
    /// The replacements offered for a dead link, built once and relabeled per click - the same
    /// arrangement as the spelling suggestions above, and for the same reason.
    /// </summary>
    private MenuFlyoutItem[]? _linkSuggestionItems;

    private MenuFlyoutItem? _removeLinkItem;

    private MenuFlyoutSeparator? _linkSeparator;

    /// <summary>
    /// What is offered for a picture that will not appear.
    ///
    /// Two kinds share this block and want different halves of it. One on the web can be opened,
    /// copied, or written as the link it effectively is; one sitting elsewhere on the disk can be
    /// copied in, which is the only repair in the app that fixes the problem outright. Both can be
    /// replaced from a file, pasted over, or removed.
    /// </summary>
    private MenuFlyoutItem? _copyImageInItem;

    private MenuFlyoutItem? _openImageItem;

    private MenuFlyoutItem? _copyImageAddressItem;

    private MenuFlyoutItem? _demoteImageItem;

    private MenuFlyoutItem? _replaceImageItem;

    private MenuFlyoutItem? _pasteOverImageItem;

    /// <summary>Shown only when the clipboard is actually carrying a picture.</summary>
    private MenuFlyoutItem? _pasteImageItem;

    /// <summary>Shown only when the caret or selection reaches into a numbered list.</summary>
    private MenuFlyoutItem? _renumberListItem;

    /// <summary>
    /// Which way the diagram under the pointer runs. Shown only inside a mermaid fence, and
    /// grayed there when the diagram's type has no direction - see DiagramLayout - so it sits in
    /// the same place on every diagram rather than coming and going with the type.
    ///
    /// Here and not on the preview's diagram menu: the preview's menu never changes the text,
    /// and an edit made from it would leave Ctrl+Z with nowhere to go in Preview view.
    /// </summary>
    private MenuFlyoutSubItem? _diagramLayoutItem;

    /// <summary>
    /// Table: the commands of Format &gt; Table, shown only when the click was in a table. Every
    /// item writes, so a read-only document grays them all. Here and never on the preview's menu,
    /// for the reason Diagram Layout gives.
    /// </summary>
    private MenuFlyoutSubItem? _tableItem;

    /// <summary>
    /// Convert to Table, shown outside a table when there is a selection, or when the block that
    /// was clicked splits on a separator with confidence. It writes, so a read-only document grays it.
    /// </summary>
    private MenuFlyoutItem? _convertToTableItem;

    private RadioMenuFlyoutItem? _layoutDownItem;

    private RadioMenuFlyoutItem? _layoutAcrossItem;

    /// <summary>The source line that was right-clicked, captured for the layout items.</summary>
    private int _clickedSourceLine = -1;

    /// <summary>Enabled only when the document has a heading to refer to.</summary>
    private MenuFlyoutItem? _insertReferenceItem;

    /// <summary>The dead link that was right-clicked, captured for the item handlers.</summary>
    private LinkFindingHit? _clickedLink;

    /// <summary>What the pointer was over, captured at the click and used by the two Copy items.</summary>
    private string? _clickedLinkUrl;
    private string? _clickedImageUrl;

    /// <summary>The right-clicked picture's address as loaded, when it can open in a window; see PaneContextMenuEventArgs.OpenableImage.</summary>
    private string? _clickedOpenableImage;

    /// <summary>What Select in Source goes to, captured at the click.</summary>
    private PreviewPlace? _clickedPlace;

    /// <summary>"Select in Source" with a selection, "Go to Source" without one.</summary>
    private MenuFlyoutItem? _selectInSourceItem;

    /// <summary>The diagram that was right-clicked, captured for the Diagram submenu.</summary>
    private DiagramHit? _clickedDiagram;

    /// <summary>
    /// A right-click arrived from one of the panes. Fit the menu to what was under the
    /// pointer, then put it where the pointer is.
    /// </summary>
    private void OnContextMenuRequested(object? sender, PaneContextMenuEventArgs e)
    {
        // Zoom and scroll commands act on the pane you were last in, and right-clicking a
        // pane is being in it.
        ViewModel.SetActivePane(e.Pane);

        _clickedLinkUrl = e.LinkUrl;
        _clickedImageUrl = e.ImageUrl;
        _clickedOpenableImage = e.OpenableImage;
        _clickedSpelling = e.Spelling;
        _clickedLink = e.LinkFinding;
        _clickedDiagram = e.Diagram;
        _clickedPlace = e.Place;

        MenuFlyout menu = e.Pane == EditorPane.Source
            ? BuildSourceMenu()
            : BuildPreviewMenu();

        bool writable = !ViewModel.ActiveTabIsReadOnly;

        foreach (MenuFlyoutItem item in _writingItems)
        {
            item.IsEnabled = writable;
        }

        foreach (MenuFlyoutItem item in _contentItems)
        {
            item.IsEnabled = ViewModel.HasContent && (writable || !_writingItems.Contains(item));
        }

        foreach (MenuFlyoutSubItem colorMenu in _colorMenus)
        {
            colorMenu.IsEnabled = ViewModel.HasContent && writable;
        }

        ShowColorShortcut(_textColorItems, ViewModel.LastTextColor, "Ctrl+Shift+J");
        ShowColorShortcut(_fillColorItems, ViewModel.LastFillColor, "Ctrl+Shift+G");

        if (e.Pane == EditorPane.Source)
        {
            // Grayed on a read-only document as the Edit menu's Cut is, though the command
            // itself would degrade to a copy. Copy is right beside it for that.
            if (_cutItem is not null) { _cutItem.IsEnabled = e.HasSelection && writable; }
            if (_undoItem is not null) { _undoItem.IsEnabled = ViewModel.CanUndo; }
            if (_redoItem is not null) { _redoItem.IsEnabled = ViewModel.CanRedo; }
            if (_sourceCopyItem is not null) { _sourceCopyItem.IsEnabled = e.HasSelection; }

            FitSpellingItems(e.Spelling);
            FitLinkItems(e.LinkFinding);

            // Collapsed rather than disabled, for the same reason the preview's Copy Link is:
            // an item that can never do anything on this clipboard is not worth a grayed row.
            Show(_pasteImageItem, ViewModel.ClipboardHasImage);

            // The same answer Format > Renumber List grays on, kept current as the caret moves,
            // rather than a round trip for the whole document on every right-click. Hidden here,
            // grayed there: a menu bar keeps its rows still.
            Show(_renumberListItem, ViewModel.IsCaretInNumberedList);

            // Disabled rather than collapsed: it belongs on every source menu, and a document
            // with no headings yet is one that will have some. CanInsertReference rather than the
            // headings alone, so a read-only tab refuses it here as it does on the Insert menu.
            if (_insertReferenceItem is not null) { _insertReferenceItem.IsEnabled = ViewModel.CanInsertReference; }

            FitDiagramLayoutItems(e.SourceLine, writable);

            // Shown only on a click in a table: the right-click menu is fitted to what was clicked.
            Show(_tableItem, ViewModel.TableAt(e.SourceLine));
            FitCopyTableItems(e);

            // Read-only shows it grayed, through Writes; it is offered by what was clicked.
            Show(_convertToTableItem, ViewModel.OffersConvertToTable(e.SourceLine, e.HasSelection));

            NoteReferenceContext(e);
        }
        else
        {
            // Collapsed rather than disabled: a menu that always carries Copy Link is
            // mostly a menu about links, and the preview's is not.
            Show(_copyLinkItem, e.LinkUrl is not null);
            Show(_openImageWindowItem, e.OpenableImage is not null);
            Show(_openImageWindowMaximizedItem, e.OpenableImage is not null);
            Show(_copyImageItem, e.ImageUrl is not null);
            Show(_targetSeparator, e.LinkUrl is not null || e.ImageUrl is not null);

            // The separator goes with them, so a menu raised away from a diagram keeps the
            // single rule it has always had between Copy as Rich Text and the exports.
            Show(_openDiagramItem, e.Diagram is not null);
            Show(_openDiagramMaximizedItem, e.Diagram is not null);
            Show(_copyDiagramPngItem, e.Diagram is not null);
            Show(_copyDiagramSvgItem, e.Diagram is not null);
            Show(_diagramSeparator, e.Diagram is not null);

            // Only while the document in front is under review: anywhere else the item could
            // only answer that commenting has not started.
            Show(_commentDiagramItem, e.Diagram is not null && ViewModel.IsActiveDocumentUnderReview);

            FitCopyTableItems(e);

            if (_previewCopyItem is not null) { _previewCopyItem.IsEnabled = e.HasSelection; }

            // Hidden during a review, which keeps the locked source out of the reader's way.
            Show(_selectInSourceItem, !ViewModel.IsActiveDocumentUnderReview);

            if (_selectInSourceItem is not null)
            {
                _selectInSourceItem.Text = e.Place is { IsSelection: true } ? "Select in Source" : "Go to Source";
                _selectInSourceItem.IsEnabled = e.Place is not null;
            }
        }

        // Anchored on the panel rather than the WebView inside it. They occupy the same
        // rectangle, so the coordinates are the same either way, and the panel is the one
        // that survives the WebView being replaced after a crash.
        menu.ShowAt(PreviewSurface, new FlyoutShowOptions
        {
            // In the WebView's own coordinates, which is what the pane reported.
            Position = new Point(e.X, e.Y),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,

            // Standard rather than Transient, so the menu takes focus and can be walked
            // with the arrow keys the way the header menus can.
            ShowMode = FlyoutShowMode.Standard,
        });
    }

    /// <summary>Collapses or reveals one item. Typed for the base so it takes separators too.</summary>
    private static void Show(MenuFlyoutItemBase? item, bool visible)
    {
        if (item is not null)
        {
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Fits the spelling block to the word under the pointer, or hides it entirely.
    ///
    /// Nothing is created or destroyed here: the slots were built with the menu and this only
    /// relabels them, which is what keeps the promise made at the top of this file.
    ///
    /// The suggestions themselves are fetched now rather than in advance. It is one call to the
    /// spell engine, on the UI thread, in the moment between the click and the menu appearing -
    /// a few milliseconds the first time a given word is asked about and nothing at all
    /// afterwards, because the analyzer caches by word. Computing them for every misspelling as
    /// the document was checked would mean hundreds of calls to fill a menu opened once.
    /// </summary>
    private void FitSpellingItems(SpellingHit? spelling)
    {
        if (_suggestionItems is null)
        {
            return;
        }

        bool repeated = spelling is { Repeated: true };

        // A repeated word has nothing to suggest: the fix is to delete it, not to respell it.
        IReadOnlyList<string> words = spelling is { } hit && !repeated
            ? ViewModel.SuggestionsFor(hit)
            : [];

        int offered = Math.Min(words.Count, Math.Clamp(
            ViewModel.SpellSuggestionCount,
            AppSettings.MinimumSpellSuggestionCount,
            _suggestionItems.Length));

        for (int i = 0; i < _suggestionItems.Length; i++)
        {
            bool used = i < offered;

            if (used)
            {
                _suggestionItems[i].Text = words[i];
            }

            Show(_suggestionItems[i], used);
        }

        Show(_noSuggestionsItem, spelling is not null && !repeated && offered == 0);
        Show(_deleteRepeatedItem, repeated);

        // Offered for a misspelling but not for a repeat: "has" is already a word, and adding it
        // would teach the dictionary nothing.
        Show(_addToDictionaryItem, spelling is not null && !repeated);
        Show(_spellingSeparator, spelling is not null);
    }

    /// <summary>
    /// Fits the dead-link block to whatever is under the pointer, or hides it entirely.
    ///
    /// Same arrangement as the spelling block: nothing is created or destroyed, the slots are
    /// relabeled, and the suggestions are fetched now rather than in advance because working
    /// them out costs a folder listing.
    ///
    /// Browsing for a replacement image and pasting one from the clipboard both belong here too.
    /// Neither is wired yet: they need the asset store that writes a file beside the document
    /// and rewrites the path, which does not exist until image paste lands.
    /// </summary>
    private void FitLinkItems(LinkFindingHit? finding)
    {
        if (_linkSuggestionItems is null)
        {
            return;
        }

        // Missing alt text has nothing to put on a menu. There is no other file it might have
        // meant, and removing a perfectly good image because nobody has described it yet would
        // be the wrong answer to the question. The hover says what is missing; typing fixes it.
        if (finding is { Kind: LinkFindingKind.MissingAltText })
        {
            finding = null;
        }

        IReadOnlyList<string> targets = finding is { } hit ? ViewModel.SuggestionsFor(hit) : [];
        int offered = Math.Min(targets.Count, _linkSuggestionItems.Length);

        for (int i = 0; i < _linkSuggestionItems.Length; i++)
        {
            bool used = i < offered;

            if (used)
            {
                // The target is what gets written, but the menu says what the reader will see
                // happen. "Did you mean" rather than a bare path, so the item reads as an offer
                // rather than as a fact.
                _linkSuggestionItems[i].Text = $"Did you mean \"{targets[i]}\"?";
                _linkSuggestionItems[i].Tag = targets[i];
            }

            Show(_linkSuggestionItems[i], used);
        }

        // A picture that will not appear. None of these is a guess at what was meant - the address
        // is exactly what the author wrote - so what is offered is what can be done about it,
        // which differs by where the picture actually is.
        bool remote = finding is { Kind: LinkFindingKind.RemoteMedia };
        bool outside = finding is { Kind: LinkFindingKind.OutsideFolder };

        Show(_copyImageInItem, outside);
        Show(_openImageItem, remote);
        Show(_copyImageAddressItem, remote);

        // Only markdown's own syntax can lose its "!" and become a link. A picture written as a
        // tag would need a different edit, and offering an item that quietly does nothing is
        // worse than not offering it.
        Show(_demoteImageItem, remote && finding is { } demotable && ViewModel.CanDemoteToLink(demotable));

        Show(_replaceImageItem, remote || outside);
        Show(_pasteOverImageItem, remote || outside);

        // Worded for what it removes. An image and a link are the same construct to the parser
        // and a different thing entirely to the person looking at the screen.
        if (_removeLinkItem is not null && finding is { } removable)
        {
            _removeLinkItem.Text = removable.Kind
                is LinkFindingKind.MissingImage
                or LinkFindingKind.RemoteMedia
                or LinkFindingKind.OutsideFolder
                    ? "Remove this image"
                    : "Remove this link";
        }

        // A dead anchor is not removed from here. The heading it wanted usually exists under
        // another name, and if it truly does not the sentence around the link needs rewriting
        // rather than the link deleting.
        Show(_removeLinkItem, finding is { Kind: not LinkFindingKind.DeadAnchor });
        Show(_linkSeparator, finding is not null);
    }

    /// <summary>
    /// Points a dead link at one of the suggestions.
    ///
    /// The target comes off the item's Tag rather than being captured when the menu was built,
    /// for the same reason the spelling suggestions read their own Text: these slots outlive
    /// every right-click.
    /// </summary>
    private void OnLinkSuggestionClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string target } && _clickedLink is { } hit)
        {
            _ = ViewModel.RepointLinkAsync(hit, target);
        }
    }

    private void RemoveClickedLink()
    {
        if (_clickedLink is { } hit)
        {
            _ = ViewModel.RemoveLinkAsync(hit);
        }
    }

    /// <summary>
    /// One collapsed menu item that runs a repair on whatever was right-clicked.
    ///
    /// The hit is read inside the handler rather than captured here, for the reason the suggestion
    /// slots read their Tag: these items are built once and outlive every right-click, so anything
    /// captured now would be the wrong reference by the time it is clicked.
    /// </summary>
    private MenuFlyoutItem LinkAction(string text, Func<Task> run)
    {
        var item = new MenuFlyoutItem { Text = text, Visibility = Visibility.Collapsed };

        item.Click += (_, _) =>
        {
            if (_clickedLink is not null)
            {
                _ = run();
            }
        };

        return item;
    }

    /// <summary>
    /// Puts a chosen suggestion in place of the misspelling.
    ///
    /// The word is read from the item that was clicked rather than captured when the menu was
    /// built: these slots are reused for every right-click, so anything captured at build time
    /// would be a word from some earlier menu.
    /// </summary>
    private void OnSuggestionClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Text.Length: > 0 } item && _clickedSpelling is { } hit)
        {
            _ = ViewModel.ReplaceSpellingAsync(hit, item.Text);
        }
    }

    /// <summary>
    /// Accepts the misspelled word permanently.
    ///
    /// The squiggles clear on the next pass without the engine being asked anything: the
    /// analyzer caches what the engine said rather than what survived the filter, so a new word
    /// only changes the filter.
    /// </summary>
    private void AddClickedWordToDictionary()
    {
        if (_clickedSpelling is { } hit)
        {
            _ = ViewModel.AddToDictionaryAsync(hit.Word);
        }
    }

    private void DeleteRepeatedWord()
    {
        if (_clickedSpelling is not { } hit)
        {
            return;
        }

        // The space in front goes with it, so "has has" becomes "has" rather than "has  ". There
        // is always something there: a word can only be flagged as a repeat if another one
        // precedes it on the same line.
        SpellingHit range = hit.Start > 0 ? hit with { Start = hit.Start - 1 } : hit;

        _ = ViewModel.ReplaceSpellingAsync(range, string.Empty);
    }

    /// <summary>
    /// The source pane's menu: the Edit menu, minus the entries that only make sense with
    /// the whole document in view. Every item routes to the same commands the header menu
    /// uses, so there is one implementation of Copy and one of Find.
    /// </summary>
    private MenuFlyout BuildSourceMenu()
    {
        if (_sourceMenu is not null)
        {
            return _sourceMenu;
        }

        var menu = new MenuFlyout();

        // Spelling goes first, above Undo, because a menu raised on a squiggle is a menu about
        // that word - which is where Word, Chrome and VS Code all put it. Every item here is
        // collapsed unless the pointer was actually on a misspelling.
        _suggestionItems = new MenuFlyoutItem[AppSettings.MaximumSpellSuggestionCount];

        for (int i = 0; i < _suggestionItems.Length; i++)
        {
            var suggestion = new MenuFlyoutItem { Visibility = Visibility.Collapsed };

            // The word is read from the item's own Text at click time rather than captured here:
            // these ten items outlive every right-click, and a closure over the loop variable
            // would be answering for whatever the slot held when the menu was built.
            suggestion.Click += OnSuggestionClick;

            _suggestionItems[i] = Writes(suggestion);
            menu.Items.Add(suggestion);
        }

        _noSuggestionsItem = new MenuFlyoutItem
        {
            Text = "No suggestions",
            IsEnabled = false,
            Visibility = Visibility.Collapsed,
        };

        _deleteRepeatedItem = new MenuFlyoutItem
        {
            Text = "Delete repeated word",
            Visibility = Visibility.Collapsed,
        };

        _deleteRepeatedItem.Click += (_, _) => DeleteRepeatedWord();
        Writes(_deleteRepeatedItem);

        _addToDictionaryItem = new MenuFlyoutItem
        {
            Text = "Add to Dictionary",
            Visibility = Visibility.Collapsed,
        };

        _addToDictionaryItem.Click += (_, _) => AddClickedWordToDictionary();

        _spellingSeparator = new MenuFlyoutSeparator { Visibility = Visibility.Collapsed };

        menu.Items.Add(_noSuggestionsItem);
        menu.Items.Add(_deleteRepeatedItem);
        menu.Items.Add(_addToDictionaryItem);
        menu.Items.Add(_spellingSeparator);

        // Dead links sit directly below the spelling block and above Undo, for the same reason
        // spelling is up there: a menu raised on a squiggle is a menu about that squiggle.
        //
        // Both blocks can be showing at once, and that is correct rather than a defect: a
        // misspelled word inside the label of a broken link - "[teh readme](gone.md)" - really is
        // two separate problems at one position, and hiding either would be answering a question
        // the user did not ask. Spelling comes first because it is about the word under the
        // pointer and the link is about the construct around it.
        _linkSuggestionItems = new MenuFlyoutItem[3];

        for (int i = 0; i < _linkSuggestionItems.Length; i++)
        {
            var suggestion = new MenuFlyoutItem { Visibility = Visibility.Collapsed };

            suggestion.Click += OnLinkSuggestionClick;

            _linkSuggestionItems[i] = Writes(suggestion);
            menu.Items.Add(suggestion);
        }

        // What is offered for a picture that will not appear. None of these is a guess at what the
        // author meant - the address is exactly what they meant - so they are actions rather than
        // suggestions, and they are built once and shown as the kind under the pointer warrants.
        _copyImageInItem = Writes(LinkAction("Copy it in", () => ViewModel.CopyBlockedImageInAsync(_clickedLink!.Value)));
        _openImageItem = LinkAction("Open in browser", () => ViewModel.OpenBlockedImageAsync(_clickedLink!.Value));
        _demoteImageItem = Writes(LinkAction(
            "Make this a link instead",
            () => ViewModel.DemoteBlockedImageToLinkAsync(_clickedLink!.Value)));
        _replaceImageItem = Writes(LinkAction(
            "Replace with a file...",
            () => ViewModel.ReplaceBlockedImageAsync(_clickedLink!.Value)));
        _pasteOverImageItem = Writes(LinkAction(
            "Paste image over it",
            () => ViewModel.PasteOverBlockedImageAsync(_clickedLink!.Value)));

        _copyImageAddressItem = new MenuFlyoutItem
        {
            Text = "Copy address",
            Visibility = Visibility.Collapsed,
        };

        _copyImageAddressItem.Click += (_, _) =>
        {
            if (_clickedLink is { } hit)
            {
                ViewModel.CopyBlockedImageAddress(hit);
            }
        };

        menu.Items.Add(_copyImageInItem);
        menu.Items.Add(_openImageItem);
        menu.Items.Add(_copyImageAddressItem);
        menu.Items.Add(_demoteImageItem);
        menu.Items.Add(_replaceImageItem);
        menu.Items.Add(_pasteOverImageItem);

        _removeLinkItem = new MenuFlyoutItem
        {
            Text = "Remove this link",
            Visibility = Visibility.Collapsed,
        };

        _removeLinkItem.Click += (_, _) => RemoveClickedLink();
        Writes(_removeLinkItem);

        _linkSeparator = new MenuFlyoutSeparator { Visibility = Visibility.Collapsed };

        menu.Items.Add(_removeLinkItem);
        menu.Items.Add(_linkSeparator);

        _undoItem = Edit("Undo", "undo", "Ctrl+Z");
        _redoItem = Edit("Redo", "redo", "Ctrl+Y");

        menu.Items.Add(_undoItem);
        menu.Items.Add(_redoItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        _cutItem = Edit("Cut", "cut", "Ctrl+X");
        _sourceCopyItem = Edit("Copy", "copy", "Ctrl+C");

        menu.Items.Add(_cutItem);
        menu.Items.Add(_sourceCopyItem);
        menu.Items.Add(Writes(Edit("Paste", "paste", "Ctrl+V")));

        // Paste already takes an image when there is one, so this is the same command under a
        // name that says so. It exists because "Paste" alone gives no hint that a screenshot is
        // something the app will do anything sensible with, and it is shown only when there
        // really is one - an item that does nothing is worse than no item.
        _pasteImageItem = Writes(Edit("Paste Image", "paste", string.Empty));
        menu.Items.Add(_pasteImageItem);

        var pasteAsTable = new MenuFlyoutItem { Text = "Paste as Table" };
        pasteAsTable.Click += (_, _) => ViewModel.PasteAsTableCommand.Execute(null);
        menu.Items.Add(Writes(pasteAsTable));

        menu.Items.Add(NeedsContent(Edit("Select All", "selectAll", "Ctrl+A")));
        menu.Items.Add(new MenuFlyoutSeparator());

        menu.Items.Add(NeedsContent(Edit("Find...", "find", "Ctrl+F")));
        menu.Items.Add(Writes(NeedsContent(Edit("Replace...", "replace", "Ctrl+H"))));
        menu.Items.Add(NeedsContent(Edit("Go to Line...", "gotoLine", "Ctrl+G")));

        // Go to Reference and Go to Next Use: what was right-clicked, in place or in the other
        // half when split. Not Writes: they move a caret and change no text, so they stay lit on
        // a read-only document. Lit on anything, too, and says so in the status bar when there is nothing to go to, so the
        // menu keeps one shape whatever is under the pointer.
        var goToReference = new MenuFlyoutItem { Text = "Go to Reference", KeyboardAcceleratorTextOverride = "F12" };
        goToReference.Click += (_, _) => ViewModel.GoToReferenceCommand.Execute(null);
        menu.Items.Add(NeedsContent(goToReference));

        var goToNextUse = new MenuFlyoutItem { Text = "Go to Next Use", KeyboardAcceleratorTextOverride = "Shift+F12" };
        goToNextUse.Click += (_, _) => ViewModel.GoToNextUseCommand.Execute(null);
        menu.Items.Add(NeedsContent(goToNextUse));
        menu.Items.Add(new MenuFlyoutSeparator());

        // A link to one of the document's own headings, at the caret or around the selection.
        // Not in _contentItems: a document with headings has content, so the heading test set
        // per click is the stricter of the two and the only one needed. See
        // MainWindow.InsertReference.cs.
        _insertReferenceItem = new MenuFlyoutItem
        {
            Text = "Insert Reference...",
            KeyboardAcceleratorTextOverride = "Ctrl+R",
        };

        _insertReferenceItem.Click += (_, _) => OpenInsertReference();
        menu.Items.Add(_insertReferenceItem);

        // Text and background color, a color per item and None last.
        // The way to pick a color other than the last one from the keyboard: Shift+F10.
        menu.Items.Add(ColorMenu("Text Color", ColorKind.Text));
        menu.Items.Add(ColorMenu("Background Color", ColorKind.Fill));

        // The format painter. Copy reads and works on a
        // read-only document, as Copy does; Paste writes, so it grays there.
        var copyFormat = new MenuFlyoutItem { Text = "Copy Format", KeyboardAcceleratorTextOverride = "Ctrl+Shift+E" };
        copyFormat.Click += (_, _) => ViewModel.CopyFormatCommand.Execute(null);
        menu.Items.Add(NeedsContent(copyFormat));

        var pasteFormat = new MenuFlyoutItem { Text = "Paste Format", KeyboardAcceleratorTextOverride = "Ctrl+Shift+P" };
        pasteFormat.Click += (_, _) => ViewModel.PasteFormatCommand.Execute(null);
        menu.Items.Add(Writes(NeedsContent(pasteFormat)));

        var format = new MenuFlyoutItem
        {
            Text = "Format Document",
            KeyboardAcceleratorTextOverride = "Shift+Alt+F",
        };

        format.Click += (_, _) => ViewModel.FormatDocumentCommand.Execute(null);
        menu.Items.Add(Writes(NeedsContent(format)));

        _renumberListItem = new MenuFlyoutItem
        {
            Text = "Renumber List...",
            KeyboardAcceleratorTextOverride = "Ctrl+Shift+9",
        };

        _renumberListItem.Click += (_, _) => ViewModel.RenumberListCommand.Execute(null);
        menu.Items.Add(Writes(_renumberListItem));

        _layoutDownItem = Writes(LayoutItem("Top to Bottom", DiagramDirection.TopToBottom));
        _layoutAcrossItem = Writes(LayoutItem("Left to Right", DiagramDirection.LeftToRight));

        _diagramLayoutItem = new MenuFlyoutSubItem
        {
            Text = "Diagram Layout",
            Visibility = Visibility.Collapsed,
        };

        _diagramLayoutItem.Items.Add(_layoutDownItem);
        _diagramLayoutItem.Items.Add(_layoutAcrossItem);
        menu.Items.Add(_diagramLayoutItem);

        _convertToTableItem = new MenuFlyoutItem { Text = "Convert to Table...", Visibility = Visibility.Collapsed };
        _convertToTableItem.Click += (_, _) => ViewModel.ConvertToTableCommand.Execute(null);
        menu.Items.Add(Writes(_convertToTableItem));

        _tableItem = new MenuFlyoutSubItem { Text = "Table", Visibility = Visibility.Collapsed };

        // First, and not registered with Writes: copying reads, so it stays lit on a read-only
        // table while everything below it grays.
        _tableItem.Items.Add(BuildSourceCopyTableItem());
        _tableItem.Items.Add(new MenuFlyoutSeparator());
        _tableItem.Items.Add(TableItem("Align Table", "Align"));
        _tableItem.Items.Add(new MenuFlyoutSeparator());
        _tableItem.Items.Add(TableItem("Insert Row Above", "InsertRowAbove"));
        _tableItem.Items.Add(TableItem("Insert Row Below", "InsertRowBelow", "Ctrl+Enter"));
        _tableItem.Items.Add(TableItem("Delete Row", "DeleteRow"));
        _tableItem.Items.Add(TableItem("Move Row Up", "MoveRowUp", "Alt+Up"));
        _tableItem.Items.Add(TableItem("Move Row Down", "MoveRowDown", "Alt+Down"));
        _tableItem.Items.Add(new MenuFlyoutSeparator());
        _tableItem.Items.Add(TableItem("Insert Column Left", "InsertColumnLeft"));
        _tableItem.Items.Add(TableItem("Insert Column Right", "InsertColumnRight"));
        _tableItem.Items.Add(TableItem("Delete Column", "DeleteColumn"));
        _tableItem.Items.Add(TableItem("Move Column Left", "MoveColumnLeft", "Alt+Left"));
        _tableItem.Items.Add(TableItem("Move Column Right", "MoveColumnRight", "Alt+Right"));
        _tableItem.Items.Add(new MenuFlyoutSeparator());

        var alignment = new MenuFlyoutSubItem { Text = "Column Alignment" };
        alignment.Items.Add(TableItem("Default", "AlignColumnNone"));
        alignment.Items.Add(TableItem("Left", "AlignColumnLeft"));
        alignment.Items.Add(TableItem("Center", "AlignColumnCenter"));
        alignment.Items.Add(TableItem("Right", "AlignColumnRight"));
        _tableItem.Items.Add(alignment);

        _tableItem.Items.Add(TableItem("Sort Ascending", "SortAscending"));
        _tableItem.Items.Add(TableItem("Sort Descending", "SortDescending"));
        menu.Items.Add(_tableItem);

        _sourceMenu = menu;
        return menu;

        MenuFlyoutSubItem ColorMenu(string text, ColorKind kind)
        {
            var sub = new MenuFlyoutSubItem { Text = text };
            string prefix = kind == ColorKind.Text ? "text" : "fill";
            Dictionary<string, MenuFlyoutItem> byName = kind == ColorKind.Text ? _textColorItems : _fillColorItems;

            foreach (string name in MainViewModel.ColorNames(kind))
            {
                MenuFlyoutItem item = ColorItem(char.ToUpperInvariant(name[0]) + name[1..], $"{prefix}:{name}");
                byName[name] = item;
                sub.Items.Add(item);
            }

            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(ColorItem("None", $"{prefix}:none"));

            _colorMenus.Add(sub);
            return sub;
        }

        MenuFlyoutItem ColorItem(string text, string parameter)
        {
            var item = new MenuFlyoutItem { Text = text };

            item.Click += (_, _) => ViewModel.ApplyColorCommand.Execute(parameter);

            return Writes(NeedsContent(item));
        }

        MenuFlyoutItem TableItem(string text, string command, string accelerator = "")
        {
            var item = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = accelerator };

            // Acts at the caret, which the right-click put where the table was clicked.
            item.Click += (_, _) => ViewModel.ApplyTableCommand.Execute(command);

            return Writes(item);
        }

        RadioMenuFlyoutItem LayoutItem(string text, DiagramDirection direction)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = "DiagramLayout" };

            item.Click += (_, _) => _ = ViewModel.SetDiagramDirectionAsync(_clickedSourceLine, direction);

            return item;
        }

        MenuFlyoutItem Edit(string text, string command, string accelerator)
        {
            var item = new MenuFlyoutItem
            {
                Text = text,
                KeyboardAcceleratorTextOverride = accelerator,
            };

            // The accelerator text is a label, not a binding: the real accelerators are
            // registered once on the root, and declaring them again here would fire them
            // twice. Same reason the header menu gives for its own overrides.
            item.Click += (_, _) => ViewModel.EditActionCommand.Execute(command);

            return item;
        }
    }

    /// <summary>
    /// The preview's menu: reading and getting the document out, which is what the pane is
    /// for. Nothing that edits, because nothing in the preview is editable.
    ///
    /// That is a project rule, not just how this menu happens to be today. Nothing here is
    /// registered with Writes, and an item that would change the markdown belongs on the source
    /// menu instead. See "The preview never changes the source" in CLAUDE.md.
    /// </summary>
    private MenuFlyout BuildPreviewMenu()
    {
        if (_previewMenu is not null)
        {
            return _previewMenu;
        }

        var menu = new MenuFlyout();

        // Deliberately not the Edit menu's Copy: that one copies the editor's selection and
        // pulls the source pane into view to do it. The preview holds a selection of its own.
        _previewCopyItem = new MenuFlyoutItem { Text = "Copy", KeyboardAcceleratorTextOverride = "Ctrl+C" };
        _previewCopyItem.Click += (_, _) => ViewModel.CopyPreviewSelectionCommand.Execute(null);

        var selectAll = new MenuFlyoutItem { Text = "Select All", KeyboardAcceleratorTextOverride = "Ctrl+A" };
        selectAll.Click += (_, _) => ViewModel.SelectAllInPreviewCommand.Execute(null);

        // Moves the source pane's selection and changes no text, so it is not registered with
        // Writes and stays lit on a read-only document.
        _selectInSourceItem = new MenuFlyoutItem { Text = "Go to Source" };
        _selectInSourceItem.Click += (_, _) => ViewModel.SelectInSource(_clickedPlace);

        menu.Items.Add(_previewCopyItem);
        menu.Items.Add(_selectInSourceItem);
        menu.Items.Add(NeedsContent(selectAll));

        _targetSeparator = new MenuFlyoutSeparator();
        menu.Items.Add(_targetSeparator);

        _copyLinkItem = new MenuFlyoutItem { Text = "Copy Link" };
        _copyLinkItem.Click += (_, _) => CopyClicked(_clickedLinkUrl, "Link copied");

        _copyImageItem = new MenuFlyoutItem { Text = "Copy Image Address" };
        _copyImageItem.Click += (_, _) => CopyClicked(_clickedImageUrl, "Image address copied");

        // The picture under the pointer, in a window of its own - the menu's spelled-out form of
        // the double-click, as Open in Window is for a diagram. They name the window they open
        // rather than following the preference, so each does exactly what it says. Reading
        // only: neither is registered with Writes, and both stay lit on a read-only tab.
        _openImageWindowItem = new MenuFlyoutItem { Text = "Open Image" };
        _openImageWindowItem.Click += (_, _) => OpenClickedImage(maximize: false);

        _openImageWindowMaximizedItem = new MenuFlyoutItem { Text = "Open Image Maximized" };
        _openImageWindowMaximizedItem.Click += (_, _) => OpenClickedImage(maximize: true);

        menu.Items.Add(_copyLinkItem);
        menu.Items.Add(_openImageWindowItem);
        menu.Items.Add(_openImageWindowMaximizedItem);
        menu.Items.Add(_copyImageItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        // Copies whatever is selected in the preview, or the whole document when nothing
        // is, which is why it sits with the copy items rather than the exports.
        var richText = new MenuFlyoutItem
        {
            Text = "Copy as Rich Text",
            KeyboardAcceleratorTextOverride = "Ctrl+Shift+C",
        };
        richText.Click += (_, _) => ViewModel.CopyAsRichTextCommand.Execute(null);

        menu.Items.Add(NeedsContent(richText));

        // The table under the pointer, by the source line the preview drew it from. Shown only
        // over a table, like the diagram items below. It copies; nothing on this menu writes.
        menu.Items.Add(BuildPreviewCopyTableItem());
        menu.Items.Add(new MenuFlyoutSeparator());

        // The diagram under the pointer: the two ways to open it, then the two formats its
        // pop-out window offers for the one it is showing - so the same diagram copies the
        // same way whichever menu it is reached from. Shown only over a diagram, like the
        // link and image items above.
        //
        // The Open pair is also the only place the app says out loud that a diagram opens in
        // a window at all. Double-click is the gesture people actually use and Shift is the
        // modifier on it, but neither is visible until somebody has been told, and a menu
        // raised on the diagram itself is where they would go looking. They name the window
        // they open rather than mirroring the preference, so the menu reads the same on every
        // machine and each item does exactly what it says.
        //
        // Deliberately not joined by the exports below them: those are about the document,
        // they are what this menu has always meant by Export, and a diagram that wants a
        // file of its own can be opened in its own window and exported from there.
        //
        // They say Document, unlike the File menu's, because this menu is also raised on a
        // diagram, where a bare Export reads as being about the diagram.
        _openDiagramItem = new MenuFlyoutItem { Text = "Open in Window" };
        _openDiagramItem.Click += (_, _) => OpenClickedDiagram(maximize: false);

        _openDiagramMaximizedItem = new MenuFlyoutItem { Text = "Open Maximized" };
        _openDiagramMaximizedItem.Click += (_, _) => OpenClickedDiagram(maximize: true);

        _copyDiagramPngItem = new MenuFlyoutItem { Text = "Copy as PNG" };
        _copyDiagramPngItem.Click += (_, _) => CopyClickedDiagramPng();

        _copyDiagramSvgItem = new MenuFlyoutItem { Text = "Copy as SVG" };
        _copyDiagramSvgItem.Click += (_, _) => CopyClickedDiagramSvg();

        // First while a review is on, because then commenting is what the reader is doing. A
        // diagram has no text to select, so this item - and the Comment button over a hovered
        // diagram - is how a comment on one starts.
        _commentDiagramItem = new MenuFlyoutItem { Text = "Comment on Diagram..." };
        _commentDiagramItem.Click += (_, _) => CommentOnClickedDiagram();

        _diagramSeparator = new MenuFlyoutSeparator();

        menu.Items.Add(_commentDiagramItem);
        menu.Items.Add(_openDiagramItem);
        menu.Items.Add(_openDiagramMaximizedItem);
        menu.Items.Add(_copyDiagramPngItem);
        menu.Items.Add(_copyDiagramSvgItem);
        menu.Items.Add(_diagramSeparator);

        var pdf = new MenuFlyoutItem { Text = "Export Document to PDF..." };
        pdf.Click += (_, _) => ViewModel.ExportPdfCommand.Execute(null);

        var html = new MenuFlyoutItem { Text = "Export Document to HTML..." };
        html.Click += (_, _) => ViewModel.ExportHtmlCommand.Execute(null);

        var word = new MenuFlyoutItem { Text = "Export Document to Word..." };
        word.Click += (_, _) => ViewModel.ExportWordCommand.Execute(null);

        var print = new MenuFlyoutItem { Text = "Print Document...", KeyboardAcceleratorTextOverride = "Ctrl+P" };
        print.Click += (_, _) => ViewModel.PrintCommand.Execute(null);

        menu.Items.Add(NeedsContent(pdf));
        menu.Items.Add(NeedsContent(html));
        menu.Items.Add(NeedsContent(word));
        menu.Items.Add(NeedsContent(print));

        _previewMenu = menu;
        return menu;
    }

    /// <summary>
    /// Opens the right-clicked diagram in a pop-out, in the shape the chosen item named.
    ///
    /// Fire and forget, like the double-click route: opening a WebView takes a moment, and
    /// there is nothing here that needs to wait for it.
    /// </summary>
    private void OpenClickedImage(bool maximize)
    {
        if (_clickedOpenableImage is { } source)
        {
            _ = ViewModel.OpenImageWindowAsync(source, maximize);
        }
    }

    private void OpenClickedDiagram(bool maximize)
    {
        if (_clickedDiagram is { } hit)
        {
            _ = ViewModel.OpenDiagramWindowAsync(hit, maximize);
        }
    }

    private void CommentOnClickedDiagram()
    {
        if (_clickedDiagram is { } hit)
        {
            _ = ViewModel.CommentOnDiagramAsync(hit);
        }
    }

    private void CopyClickedDiagramSvg()
    {
        if (_clickedDiagram is { } hit)
        {
            _ = ViewModel.CopyDiagramSvgAsync(hit.Hash);
        }
    }

    private void CopyClickedDiagramPng()
    {
        if (_clickedDiagram is { } hit)
        {
            _ = ViewModel.CopyDiagramPngAsync(hit.Hash);
        }
    }

    /// <summary>
    /// Fits the Diagram Layout submenu to the line under the pointer: hidden away from a
    /// diagram, grayed on one whose type has no direction or on a read-only document, and
    /// otherwise checked at the way the diagram runs now. Bottom to top and right to left check
    /// neither, and are left alone unless one of the two is chosen.
    /// </summary>
    private void FitDiagramLayoutItems(int line, bool writable)
    {
        _clickedSourceLine = line;

        (bool inDiagram, DiagramDirection? current) = ViewModel.DiagramLayoutAt(line);

        Show(_diagramLayoutItem, inDiagram);

        if (_diagramLayoutItem is not null)
        {
            _diagramLayoutItem.IsEnabled = current is not null && writable;
        }

        if (_layoutDownItem is not null)
        {
            _layoutDownItem.IsChecked = current == DiagramDirection.TopToBottom;
        }

        if (_layoutAcrossItem is not null)
        {
            _layoutAcrossItem.IsChecked = current == DiagramDirection.LeftToRight;
        }
    }

    /// <summary>Registers an item as one that needs a document with something in it.</summary>
    private MenuFlyoutItem NeedsContent(MenuFlyoutItem item)
    {
        _contentItems.Add(item);
        return item;
    }

    private T Writes<T>(T item)
        where T : MenuFlyoutItem
    {
        _writingItems.Add(item);
        return item;
    }

    /// <summary>Puts the shortcut beside the color it would apply, and nowhere else in that submenu.</summary>
    private static void ShowColorShortcut(Dictionary<string, MenuFlyoutItem> items, string last, string shortcut)
    {
        foreach ((string name, MenuFlyoutItem item) in items)
        {
            item.KeyboardAcceleratorTextOverride = name == last ? shortcut : string.Empty;
        }
    }

    private void CopyClicked(string? value, string announcement)
    {
        if (ClipboardText.Set(value, _logger))
        {
            ViewModel.StatusText = announcement;
        }
    }
}
