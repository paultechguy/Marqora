// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using Windows.Graphics;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>One row of the Bookmarks window: a file's heading, or one of its bookmarks.</summary>
internal abstract record BookmarkListRow(string Key);

/// <summary>The heading a file's bookmarks sit under.</summary>
internal sealed record BookmarkFileRow(
    string Key,
    string Name,
    int Count,
    FilePresence Presence,
    bool IsOpen,
    bool IsUntitled) : BookmarkListRow(Key)
{
    /// <summary>What a row falls back to if it is ever shown without being built.</summary>
    public override string ToString() => Name;
}

/// <summary>One bookmark, under the heading of its file.</summary>
/// <remarks>
/// Which bookmark is current is not part of the row. Going to a bookmark would then change two
/// rows, and a row that changes is replaced, container and keyboard focus with it: Enter pressed
/// after a click went nowhere. The teal bar is set on the containers instead; see ShowCurrent.
/// </remarks>
internal sealed record BookmarkMarkRow(string Key, Bookmark Mark, bool IsMissing) : BookmarkListRow(Key)
{
    /// <inheritdoc cref="BookmarkFileRow.ToString"/>
    public override string ToString() => $"{Mark.Line}  {Mark.Text.Trim()}";
}

/// <summary>
/// Every bookmark, in every file, in one list (docs/Bookmarks-Plan.md, WP-6).
///
/// Files are listed in the order each got its first bookmark, and each file's bookmarks from the
/// top down: the order Next and Previous Bookmark in All Files move in, so the keys go where the
/// list says they will (D8). A click goes to a bookmark, opening its file if it is closed.
///
/// The rows come from the store, never from a file on disk. A closed file's row shows the text
/// its bookmark last saw, and whether a file can be found is the store's last answer (D11),
/// refreshed in the background when the window is shown or comes to the front.
///
/// Closing it hides it, as Find All does: the filter and the place in the list are still there
/// the next time. <see cref="Shutdown"/> is the only path that truly closes it.
/// </summary>
public sealed partial class BookmarksWindow : PaletteWindow
{
    private const int DefaultMinimumWidth = 360;
    private const int DefaultMinimumHeight = 320;

    /// <summary>Room for five digits, right-aligned so the numbers line up.</summary>
    private const int LineNumberWidth = 44;

    /// <summary>The column the row's Delete or the heading's Remove sits in, kept when it is hidden.</summary>
    private const int ButtonColumnWidth = 28;

    /// <summary>How far the rows of a file that cannot be found fade.</summary>
    private const double MissingOpacity = 0.55;

    /// <summary>At most one rebuild this often, however fast the store changes under typing.</summary>
    private static readonly TimeSpan RebuildDelay = TimeSpan.FromMilliseconds(250);

    private const string DeleteGlyph = "\uE711";
    private const string RemoveGlyph = "\uE74D";

    private readonly IBookmarksWindowHost _host;
    private readonly Action _activateOwner;
    private readonly IBookmarks _bookmarks;
    private readonly ISettingsService _settings;
    private readonly IThemeService _theme;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<BookmarksWindow> _logger;

    private readonly Grid _root = new();
    private readonly TextBox _filter = new();
    private readonly ListView _list = new();
    private readonly TextBlock _empty = new();
    private readonly Border _frame = new();
    private readonly Button _removeMissing = new() { Content = "Remove Missing" };
    private readonly Button _clearFile = new() { Content = "Clear File" };
    private readonly Button _clearAll = new() { Content = "Clear All" };

    /// <summary>
    /// The rows on screen, changed in place rather than replaced. Typing in an open document
    /// moves its bookmarks several times a second; a list given new rows each time would jump
    /// back to the top under the reader.
    /// </summary>
    private readonly ObservableCollection<BookmarkListRow> _rows = [];

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _rebuildTimer;

    /// <summary>The bookmark last gone to when the rows were last built, so a new one is scrolled to once.</summary>
    private (string Key, string Id)? _shownCurrent;

    /// <summary>
    /// Whether this window is the one in front. The keyboard is only ever put back on a row
    /// while it is: focusing a row of a window in the background brings that window's
    /// keyboard with it, and took it from the document Enter had just handed it to.
    /// </summary>
    private bool _isActive;

    private bool _isShuttingDown;

    /// <summary>When the list was last double-clicked, so the release that ends it can go. See BuildList.</summary>
    private long _doubleTappedAt = long.MinValue / 2;

    /// <summary>How long after a double-click's second press its release still counts as part of it.</summary>
    private const long DoubleTapReleaseWindowMs = 1000;

    public BookmarksWindow(
        IBookmarksWindowHost host,
        IBookmarks bookmarks,
        Action activateOwner,
        ISettingsService settings,
        IThemeService theme,
        IUiDispatcher ui,
        IntPtr ownerHandle,
        ILogger<BookmarksWindow> logger)
        : base("Bookmarks", DefaultMinimumWidth, DefaultMinimumHeight, settings, theme, ownerHandle, logger)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(bookmarks);
        ArgumentNullException.ThrowIfNull(activateOwner);

        _host = host;
        _activateOwner = activateOwner;
        _bookmarks = bookmarks;
        _settings = settings;
        _theme = theme;
        _ui = ui;
        _logger = logger;

        Title = "Bookmarks";

        BuildContent();
        Content = _root;

        ConfigurePresenter();
        ApplyTheme(_theme.Effective);

        _rebuildTimer = DispatcherQueue.CreateTimer();
        _rebuildTimer.Interval = RebuildDelay;
        _rebuildTimer.IsRepeating = false;
        _rebuildTimer.Tick += (_, _) => Rebuild();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;
        Activated += OnActivated;

        _theme.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _bookmarks.Changed += OnStoreChanged;
        _host.BookmarksWindowStateChanged += OnHostStateChanged;
    }

    /// <summary>
    /// Shows the window where it was last left, with the rows up to date and the keyboard in the
    /// list: on the bookmark last gone to, or the first one.
    /// </summary>
    public void Present(RectInt32 nearby)
    {
        RestorePlacement(nearby);
        Rebuild();

        AppWindow.Show();
        Activate();

        // Asked for after the window is the foreground one; inline it lands nowhere. Find All
        // learned the same thing about its search box.
        DispatcherQueue.TryEnqueue(FocusList);
    }

    protected override WindowPlacement SavedPlacement => _settings.Current.BookmarksPlacement;

    protected override AppSettings StorePlacement(AppSettings settings, WindowPlacement placement) =>
        settings with { BookmarksWindow = placement };

    // ------------------------------------------------------------------ content

    private void BuildContent()
    {
        _root.Padding = new Thickness(12);
        _root.RowSpacing = 10;

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Place(BuildFilter(), 0);
        Place(BuildList(), 1);
        Place(BuildFooter(), 2);

        AddAccelerators();
    }

    private void Place(FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        _root.Children.Add(element);
    }

    private TextBox BuildFilter()
    {
        _filter.PlaceholderText = "Filter by file or line";
        AutomationProperties.SetName(_filter, "Filter bookmarks");

        _filter.TextChanged += (_, _) => Rebuild();

        // Down from the filter goes into the list, as it does from the folder panel's filter.
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && _rows.Count > 0)
            {
                e.Handled = true;
                FocusList();
            }
        };

        return _filter;
    }

    /// <summary>
    /// The list, framed, with what to say when it is empty showing through it. The frame is drawn
    /// either way, so the window keeps its shape when the last bookmark goes.
    /// </summary>
    private Border BuildList()
    {
        _list.SelectionMode = ListViewSelectionMode.Single;
        _list.IsItemClickEnabled = true;

        // The folder panel's row: the teal bar marks the bookmark last gone to, which stays put
        // while the keyboard moves the selection through the list.
        _list.ItemContainerStyle = MqStyles.TreeRow;
        _list.ItemsSource = _rows;
        _list.Background = null;

        // No row animations. A heading whose count changes is replaced where it stands, and the
        // stock transitions played that as the row leaving and sliding back in.
        _list.ItemContainerTransitions = new TransitionCollection();
        AutomationProperties.SetName(_list, "Bookmarks");

        _list.ContainerContentChanging += OnContainerContentChanging;
        _list.ItemClick += OnItemClick;
        _list.SelectionChanged += OnSelectionChanged;
        _list.KeyDown += OnListKeyDown;

        // The list runs one way, so Left and Right step through it as Up and Down do, rather
        // than sending the keyboard sideways out of it. Caught before the list sees them, as the
        // list may take them and do nothing.
        //
        // Enter is caught here too. With item clicks on, the row itself takes Enter as a click
        // and marks it handled, so the list's KeyDown never heard it: Enter only looked, as a
        // click does, and never brought the main window forward.
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Left or VirtualKey.Right)
            {
                e.Handled = true;
                StepSelection(e.Key == VirtualKey.Right ? 1 : -1);
            }
            else if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                GoToSelected(focusEditor: true);
            }
        };

        // A double-click is reported on the second press, with the button still down. Handing
        // the keyboard over then lost it again on the release, which lands in this window and
        // puts the keyboard back on the row. So the press is noted and the release goes.
        _list.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            _doubleTappedAt = Environment.TickCount64;
        };
        _list.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            bool go = Environment.TickCount64 - _doubleTappedAt < DoubleTapReleaseWindowMs;
            _doubleTappedAt = long.MinValue / 2;

            if (go)
            {
                GoToSelected(focusEditor: true);
            }
        }), handledEventsToo: true);

        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollMode(_list, ScrollMode.Disabled);

        _empty.Opacity = 0.55;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.Margin = new Thickness(24);
        _empty.IsHitTestVisible = false;

        var layers = new Grid();
        layers.Children.Add(_empty);
        layers.Children.Add(_list);

        _frame.BorderThickness = new Thickness(1);
        _frame.CornerRadius = new CornerRadius(4);
        _frame.Padding = new Thickness(4);
        _frame.Child = layers;

        return _frame;
    }

    /// <summary>
    /// Remove Missing, Clear File and Clear All. None of them commits anything, so none is
    /// accented; each is undone from the status bar's Undo or Edit > Bookmarks (D15). Every one
    /// acts on the list: Clear File takes the file of the selected row, never the document in
    /// front in the main window, which the menu's Clear Bookmarks in Document is for.
    /// </summary>
    private StackPanel BuildFooter()
    {
        _removeMissing.Click += (_, _) => _host.RemoveMissingBookmarks();
        _clearFile.Click += (_, _) =>
        {
            if (SelectedFileKey() is string key)
            {
                _host.RemoveBookmarksOf(key);
            }
        };
        _clearAll.Click += (_, _) => _host.ClearAllBookmarks();

        ToolTipService.SetToolTip(_removeMissing, "Remove the bookmarks of files that are no longer there");
        ToolTipService.SetToolTip(_clearAll, "Remove every bookmark in every file");

        return CommandFooter.Neutral(_removeMissing, _clearFile, _clearAll);
    }

    /// <summary>
    /// Keys for the window as a whole. The main window's accelerators are on its own tree, and
    /// the page's are inside the WebView: neither reaches a palette that has the keyboard.
    /// </summary>
    private void AddAccelerators()
    {
        _root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Escape, VirtualKeyModifiers.None, Dismiss));

        // F2 and Shift+F2 step through the document in front, as in the main window. The
        // selection follows the arrival, and the keyboard stays here.
        _root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F2, VirtualKeyModifiers.None, () => _host.StepBookmark(forward: true)));
        _root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F2, VirtualKeyModifiers.Shift, () => _host.StepBookmark(forward: false)));

        // Ctrl+F puts the keyboard in the filter, as it does in every list with one.
        _root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            _filter.Focus(FocusState.Programmatic);
            _filter.SelectAll();
        }));

        // The key that opened the window, from inside it, puts it away again.
        _root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Number7, VirtualKeyModifiers.Menu, Dismiss));

        _root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    private static KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };

        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            run();
        };

        return accelerator;
    }

    // ------------------------------------------------------------------ rows

    /// <summary>
    /// What the list should hold now: the store's files in window order, narrowed by the filter.
    /// A file whose name matches keeps all its bookmarks; otherwise only the lines that match stay,
    /// and a file left with none drops out.
    /// </summary>
    private List<BookmarkListRow> CurrentRows()
    {
        string filter = _filter.Text.Trim();
        var rows = new List<BookmarkListRow>();

        foreach (BookmarkFile file in _bookmarks.Sorted)
        {
            string name = _host.BookmarkFileName(file.Key);
            bool untitled = BookmarkKeys.IsUntitled(file.Key);
            FilePresence presence = untitled ? FilePresence.Present : _bookmarks.PresenceOf(file.Key);
            bool missing = presence != FilePresence.Present;

            IEnumerable<Bookmark> marks = file.Marks;

            if (filter.Length > 0 && !name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            {
                marks = marks.Where(mark => mark.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            }

            List<Bookmark> shown = [.. marks];

            if (shown.Count == 0)
            {
                continue;
            }

            rows.Add(new BookmarkFileRow(file.Key, name, shown.Count, presence, _host.IsBookmarkFileOpen(file.Key), untitled));

            foreach (Bookmark mark in shown)
            {
                rows.Add(new BookmarkMarkRow(file.Key, mark, missing));
            }
        }

        return rows;
    }

    /// <summary>Asks for a rebuild, at most one per <see cref="RebuildDelay"/>.</summary>
    private void ScheduleRebuild()
    {
        if (!_isShuttingDown && !_rebuildTimer.IsRunning)
        {
            _rebuildTimer.Start();
        }
    }

    /// <summary>
    /// Brings the rows up to date in place: a row that is the same stays, a row that changed is
    /// replaced where it stands, and the list grows or shrinks at the end. The selection is put
    /// back on the same bookmark; when the bookmark last gone to changes, it moves there.
    /// </summary>
    private void Rebuild()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _rebuildTimer.Stop();

        try
        {
            List<BookmarkListRow> fresh = CurrentRows();
            BookmarkListRow? selected = _list.SelectedItem as BookmarkListRow;

            // A row replaced in place takes its container, and the keyboard with it, so it is
            // put back on the selected row afterwards if it was in the list.
            bool listHadKeyboard = ListHasKeyboard();

            Sync(fresh);

            (string Key, string Id)? current = _host.CurrentBookmark;

            if (current != _shownCurrent && current is { } at && IndexOfMark(at.Key, at.Id) is int arrived and >= 0)
            {
                _list.SelectedIndex = arrived;
                _list.ScrollIntoView(_rows[arrived]);
            }
            else if (selected is not null && IndexOf(selected) is int again and >= 0)
            {
                if (_list.SelectedIndex != again)
                {
                    _list.SelectedIndex = again;
                }
            }

            if (current != _shownCurrent)
            {
                ShowCurrent();
            }

            _shownCurrent = current;

            // Only when the keyboard was actually lost, and only while this window is in front.
            // Enter hands the keyboard to the document and the bookmark it arrives at rebuilds
            // the rows a moment later: putting it back on a row then, in a window that had just
            // stepped back, took it away from the document again - some of the time, depending
            // on which got there first.

            if (listHadKeyboard && _isActive && !ListHasKeyboard())
            {
                DispatcherQueue.TryEnqueue(FocusList);
            }

            UpdateEmptyState();
            UpdateFooter();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not bring the Bookmarks window up to date.");
        }
    }

    /// <summary>
    /// Makes the list match <paramref name="fresh"/> while touching only the rows that changed.
    /// Rows are matched by what they stand for (a file, or a bookmark by its id), not by where
    /// they stand: matching by position meant deleting one row shifted every row below it up one
    /// place, each was replaced with its neighbor, and the list redrew them all.
    /// </summary>
    private void Sync(List<BookmarkListRow> fresh)
    {
        for (int i = 0; i < fresh.Count; i++)
        {
            int found = -1;

            for (int j = i; j < _rows.Count; j++)
            {
                if (SameRow(_rows[j], fresh[i]))
                {
                    found = j;
                    break;
                }
            }

            if (found < 0)
            {
                _rows.Insert(i, fresh[i]);
                continue;
            }

            // Rows between here and the match are gone, or have moved further down; either way
            // they go from here, and a moved one is put back where it now belongs.
            for (int gone = found - i; gone > 0; gone--)
            {
                _rows.RemoveAt(i);
            }

            if (!Equals(_rows[i], fresh[i]))
            {
                _rows[i] = fresh[i];
            }
        }

        while (_rows.Count > fresh.Count)
        {
            _rows.RemoveAt(_rows.Count - 1);
        }
    }

    private static bool SameRow(BookmarkListRow a, BookmarkListRow b) => (a, b) switch
    {
        (BookmarkFileRow x, BookmarkFileRow y) => string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase),
        (BookmarkMarkRow x, BookmarkMarkRow y) => x.Mark.Id == y.Mark.Id
            && string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Where a row stands now: a bookmark by its id, a heading by its file.</summary>
    private int IndexOf(BookmarkListRow row) => row switch
    {
        BookmarkMarkRow mark => IndexOfMark(mark.Key, mark.Mark.Id),
        BookmarkFileRow file => IndexOfFile(file.Key),
        _ => -1,
    };

    private int IndexOfMark(string key, string id)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i] is BookmarkMarkRow row
                && row.Mark.Id == id
                && string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private int IndexOfFile(string key)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i] is BookmarkFileRow row && string.Equals(row.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private void UpdateEmptyState()
    {
        _empty.Text = _bookmarks.Sorted.Count == 0
            ? "No bookmarks yet.\nCtrl+F2 places one on the caret's line, or click in the gutter beside it."
            : _rows.Count == 0
                ? "No bookmarks match the filter."
                : string.Empty;

        _empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Remove Missing shows only while some file is known to be gone (D11); the two clears are
    /// lit only when they have something to clear.
    /// </summary>
    private void UpdateFooter()
    {
        IReadOnlyList<BookmarkFile> files = _bookmarks.Sorted;

        _removeMissing.Visibility = files.Any(file => !BookmarkKeys.IsUntitled(file.Key) && _bookmarks.PresenceOf(file.Key) == FilePresence.NotFound)
            ? Visibility.Visible
            : Visibility.Collapsed;

        string? selected = SelectedFileKey();

        _clearFile.IsEnabled = selected is not null && _bookmarks.MarksOf(selected).Count > 0;
        ToolTipService.SetToolTip(
            _clearFile,
            selected is null ? "Select a bookmark or a file to clear its file" : $"Remove the bookmarks of {_host.BookmarkFileName(selected)}");

        _clearAll.IsEnabled = files.Count > 0;
    }

    /// <summary>
    /// Fills each row as it is realized. An event rather than an override of
    /// PrepareContainerForItemOverride, which is never routed back to a managed subclass; see
    /// FindResultsList.
    /// </summary>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not ListViewItem container)
        {
            return;
        }

        if (args.InRecycleQueue)
        {
            container.Content = null;
            return;
        }

        container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        container.MinHeight = 0;
        container.ContentTemplate = null;

        switch (args.Item)
        {
            case BookmarkFileRow file:
                container.Content = BuildHeading(file);
                container.Opacity = file.Presence == FilePresence.Present ? 1 : MissingOpacity;
                ToolTipService.SetToolTip(container, file.IsUntitled ? $"{file.Name}, not saved yet" : file.Key);
                AutomationProperties.SetName(container, HeadingName(file));
                SetActive(container, active: false);
                break;

            case BookmarkMarkRow mark:
                container.Content = BuildMark(mark);
                container.Opacity = mark.IsMissing ? MissingOpacity : 1;
                // None for a blank line: the row already says *(blank line)*, and a tip of no
                // text is drawn as an empty box.
                ToolTipService.SetToolTip(
                    container,
                    mark.Mark.Moved ? MovedTip
                        : string.IsNullOrWhiteSpace(mark.Mark.Text) ? null
                        : mark.Mark.Text);
                AutomationProperties.SetName(container, MarkName(mark));
                SetActive(container, IsCurrent(mark));
                break;

            default:
                container.Content = null;
                break;
        }

        // A row built for an item already selected, as when scrolling brings it back.
        if (container.IsSelected && container.Content is Grid { Tag: Button button })
        {
            Reveal(button, shown: true);
        }

        args.Handled = true;
    }

    private const string MovedTip =
        "This line was not where the bookmark left it, so the bookmark is on the closest match. Going there settles it.";

    /// <summary>
    /// The teal bar on the bookmark last gone to. A container that has never been shown has no
    /// template yet and drops the state, so it is asked again once loaded, as the folder panel does.
    /// </summary>
    /// <summary>Whether the keyboard, as far as this window knows, is on one of the list's rows.</summary>
    private bool ListHasKeyboard() =>
        _list.XamlRoot is { } root
            && FocusManager.GetFocusedElement(root) is ListViewItem focused
            && _list.IndexFromContainer(focused) >= 0;

    private bool IsCurrent(BookmarkMarkRow row) =>
        _host.CurrentBookmark is { } at
            && string.Equals(at.Key, row.Key, StringComparison.OrdinalIgnoreCase)
            && at.Id == row.Mark.Id;

    /// <summary>
    /// Moves the teal bar to the current bookmark on every row on screen, leaving the rows
    /// themselves, and the keyboard on one of them, where they are. A row scrolled into view
    /// later is given its bar when its container is filled.
    /// </summary>
    private void ShowCurrent()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i] is BookmarkMarkRow row && _list.ContainerFromIndex(i) is ListViewItem container)
            {
                SetActive(container, IsCurrent(row));
            }
        }
    }

    private static void SetActive(ListViewItem container, bool active)
    {
        string state = active ? "Active" : "Inactive";

        if (!VisualStateManager.GoToState(container, state, false))
        {
            void OnLoaded(object sender, RoutedEventArgs e)
            {
                container.Loaded -= OnLoaded;
                VisualStateManager.GoToState(container, state, false);
            }

            container.Loaded += OnLoaded;
        }
    }

    private static string StateOf(BookmarkFileRow file) => file.Presence switch
    {
        FilePresence.NotFound => "not found",
        FilePresence.NotReachable => "not reachable",
        _ when file.IsUntitled => "not saved",
        _ when !file.IsOpen => "not open",
        _ => string.Empty,
    };

    private static string HeadingName(BookmarkFileRow file)
    {
        string count = file.Count == 1 ? "1 bookmark" : $"{file.Count.ToString(CultureInfo.CurrentCulture)} bookmarks";
        string state = StateOf(file);

        return state.Length == 0 ? $"{file.Name}, {count}" : $"{file.Name}, {count}, {state}";
    }

    private static string MarkName(BookmarkMarkRow row)
    {
        string text = string.IsNullOrWhiteSpace(row.Mark.Text) ? "blank line" : row.Mark.Text.Trim();
        string name = $"Line {row.Mark.Line.ToString(CultureInfo.CurrentCulture)}: {text}";

        return row.Mark.Moved ? name + ", moved" : name;
    }

    private Grid BuildHeading(BookmarkFileRow file)
    {
        var grid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 6, 0, 0) };

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ButtonColumnWidth) });

        var name = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        name.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = file.Name });

        string state = StateOf(file);

        if (state.Length > 0)
        {
            name.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = $"  ({state})",
                FontWeight = FontWeights.Normal,
            });
        }

        var count = new TextBlock
        {
            Text = file.Count.ToString(CultureInfo.CurrentCulture),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Button remove = RowButton(RemoveGlyph, $"Remove the bookmarks of {file.Name}", () => _host.RemoveBookmarksOf(file.Key));

        Grid.SetColumn(name, 0);
        Grid.SetColumn(count, 1);
        Grid.SetColumn(remove, 2);

        grid.Children.Add(name);
        grid.Children.Add(count);
        grid.Children.Add(remove);

        ShowOnHover(grid, remove);

        return grid;
    }

    private Grid BuildMark(BookmarkMarkRow row)
    {
        var grid = new Grid { ColumnSpacing = 10 };

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LineNumberWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ButtonColumnWidth) });

        var number = new TextBlock
        {
            Text = row.Mark.Line.ToString(CultureInfo.CurrentCulture),
            FontSize = 12,
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // Indentation goes, so a bookmark three levels down a list does not start halfway across.
        bool blank = string.IsNullOrWhiteSpace(row.Mark.Text);

        var text = new TextBlock
        {
            Text = blank ? "(blank line)" : row.Mark.Text.Trim(),
            FontSize = 12.5,
            Opacity = blank ? 0.6 : 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // Said in words as well as faded, so it reads without telling shades apart.
        var moved = new TextBlock
        {
            Text = "moved?",
            FontSize = 11.5,
            Opacity = 0.7,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = row.Mark.Moved ? Visibility.Visible : Visibility.Collapsed,
        };

        Button delete = RowButton(DeleteGlyph, "Delete this bookmark", () => _host.RemoveBookmark(row.Key, row.Mark.Id));

        Grid.SetColumn(number, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(moved, 2);
        Grid.SetColumn(delete, 3);

        grid.Children.Add(number);
        grid.Children.Add(text);
        grid.Children.Add(moved);
        grid.Children.Add(delete);

        ShowOnHover(grid, delete);

        return grid;
    }

    /// <summary>
    /// A row's own button: out of the Tab order, because the Delete key does the same from the
    /// list, and hidden until the pointer is over the row, so a list of thirty is not thirty Xs.
    /// Transparent rather than collapsed while hidden: the button is taller than a line of text,
    /// so collapsing it made every row grow and shrink as the pointer passed over the list. It
    /// takes no clicks while hidden, so it still cannot be clicked unseen.
    /// </summary>
    private static Button RowButton(string glyph, string tip, Action run)
    {
        var button = new Button
        {
            Style = MqStyles.PanelButton,
            Content = new FontIcon { Glyph = glyph, Style = MqStyles.PanelIcon },
            IsTabStop = false,
            Opacity = 0,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);

        button.Click += (_, _) => run();

        return button;
    }

    private static void ShowOnHover(Grid row, Button button)
    {
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // The selected row keeps its button, so a mouse user who has clicked a bookmark finds its
        // X there without hunting for it; any other row shows it only under the pointer.
        row.Tag = button;
        row.PointerEntered += (_, _) => Reveal(button, shown: true);
        row.PointerExited += (_, _) => Reveal(button, shown: IsInSelectedRow(row));
    }

    private static bool IsInSelectedRow(DependencyObject element)
    {
        for (DependencyObject? at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is ListViewItem container)
            {
                return container.IsSelected;
            }
        }

        return false;
    }

    /// <summary>Shows the selected row's button and hides the one it was showing before.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (object item in e.RemovedItems)
        {
            if (ButtonOf(item) is Button button)
            {
                Reveal(button, shown: false);
            }
        }

        foreach (object item in e.AddedItems)
        {
            if (ButtonOf(item) is Button button)
            {
                Reveal(button, shown: true);
            }
        }

        UpdateFooter();
    }

    /// <summary>The file of the selected row, a heading or one of its bookmarks; null with none.</summary>
    private string? SelectedFileKey() => _list.SelectedItem switch
    {
        BookmarkFileRow file => file.Key,
        BookmarkMarkRow mark => mark.Key,
        _ => null,
    };

    private Button? ButtonOf(object item) =>
        _list.ContainerFromItem(item) is ListViewItem { Content: Grid { Tag: Button button } } ? button : null;

    private static void Reveal(Button button, bool shown)
    {
        button.Opacity = shown ? 1 : 0;
        button.IsHitTestVisible = shown;
    }

    // ------------------------------------------------------------------ acting

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (MarkFor(e.ClickedItem) is BookmarkMarkRow row)
        {
            Go(row, focusEditor: false);
        }
    }

    /// <summary>
    /// The bookmark a row stands for. A heading stands for its file's first bookmark in the list,
    /// so picking a file name takes you to that file. Every heading has one, as a file with no
    /// row showing gets no heading.
    /// </summary>
    private BookmarkMarkRow? MarkFor(object? item)
    {
        switch (item)
        {
            case BookmarkMarkRow row:
                return row;

            case BookmarkFileRow file:
                int index = _rows.IndexOf(file);
                return index >= 0 && index + 1 < _rows.Count && _rows[index + 1] is BookmarkMarkRow first
                    && string.Equals(first.Key, file.Key, StringComparison.OrdinalIgnoreCase)
                    ? first
                    : null;

            default:
                return null;
        }
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter is handled in the list's PreviewKeyDown; see BuildList.
        switch (e.Key)
        {
            case VirtualKey.Delete:
                e.Handled = true;
                DeleteSelected();
                break;

            default:
                break;
        }
    }

    private void StepSelection(int by)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        int index = _list.SelectedIndex < 0 ? 0 : Math.Clamp(_list.SelectedIndex + by, 0, _rows.Count - 1);

        _list.SelectedIndex = index;
        _list.ScrollIntoView(_rows[index]);

        if (_list.ContainerFromIndex(index) is ListViewItem container)
        {
            container.Focus(FocusState.Keyboard);
        }
    }

    private void GoToSelected(bool focusEditor)
    {
        if (MarkFor(_list.SelectedItem) is BookmarkMarkRow row)
        {
            Go(row, focusEditor);
        }
    }

    private void Go(BookmarkMarkRow row, bool focusEditor)
    {
        try
        {
            if (!focusEditor)
            {
                _host.GoToBookmark(row.Key, row.Mark.Id, focusEditor: false);
                return;
            }

            // Going, not looking: the main window comes forward first, and the document is given
            // the keyboard only once that has settled. Activating a window ends by putting its
            // own keyboard back where it was, a moment after the Activated event; a document
            // focused before that lost the keyboard again at once, and whether the caret stayed
            // came down to which of the two landed last. Low priority runs after the activation
            // has been worked through.
            _activateOwner();

            string key = row.Key;
            string id = row.Mark.Id;

            DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => _host.GoToBookmark(key, id, focusEditor: true));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to a bookmark from the Bookmarks window.");
        }
    }

    /// <summary>
    /// The Delete key: a bookmark row deletes that bookmark, and a heading removes its file's, as
    /// its Remove does. The selection moves to the row that takes its place.
    /// </summary>
    private void DeleteSelected()
    {
        int index = _list.SelectedIndex;

        switch (_list.SelectedItem)
        {
            case BookmarkMarkRow row:
                _host.RemoveBookmark(row.Key, row.Mark.Id);
                break;

            case BookmarkFileRow file:
                _host.RemoveBookmarksOf(file.Key);
                break;

            default:
                return;
        }

        Rebuild();

        if (_rows.Count > 0)
        {
            _list.SelectedIndex = Math.Clamp(index, 0, _rows.Count - 1);
        }
    }

    /// <summary>The keyboard into the list, on the selected row, the bookmark last gone to, or the first.</summary>
    private void FocusList()
    {
        if (_isShuttingDown || _rows.Count == 0)
        {
            _filter.Focus(FocusState.Programmatic);
            return;
        }

        if (_list.SelectedIndex < 0)
        {
            int current = _host.CurrentBookmark is { } at ? IndexOfMark(at.Key, at.Id) : -1;
            _list.SelectedIndex = current >= 0 ? current : 0;
        }

        if (_list.ContainerFromIndex(_list.SelectedIndex) is ListViewItem item)
        {
            item.Focus(FocusState.Programmatic);
        }
        else
        {
            _list.Focus(FocusState.Programmatic);
        }
    }

    // ------------------------------------------------------------------ keeping up

    private void OnStoreChanged(object? sender, EventArgs e) => _ui.Post(ScheduleRebuild);

    private void OnHostStateChanged(object? sender, EventArgs e) => ScheduleRebuild();

    /// <summary>
    /// Coming to the front asks again which files can be found (D11). The answer arrives in the
    /// background and, if anything differs, through the store's Changed.
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        _isActive = args.WindowActivationState != WindowActivationState.Deactivated;

        if (_isShuttingDown || args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        _ = RefreshPresenceAsync();
    }

    private async Task RefreshPresenceAsync()
    {
        try
        {
            await _bookmarks.RefreshPresenceAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not look up which bookmarked files are missing.");
        }
    }

    // ------------------------------------------------------------------ chrome

    private void OnEffectiveThemeChanged(object? sender, AppTheme theme) => _ui.Post(() => ApplyTheme(theme));

    /// <summary>
    /// Marqora's theme rather than the operating system's: the controls, the page behind them and
    /// the caption are three separate things. See PaletteWindow.SurfaceBrush.
    /// </summary>
    private void ApplyTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;

        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = SurfaceBrush(theme);

        _frame.Background = new SolidColorBrush(dark ? Rgb(0x2B, 0x2B, 0x2B) : Rgb(0xFF, 0xFF, 0xFF));
        _frame.BorderBrush = new SolidColorBrush(dark ? Rgb(0x3A, 0x3A, 0x3A) : Rgb(0xE1, 0xE1, 0xE1));

        ApplyTitleBarTheme(theme);
    }

    private void Dismiss()
    {
        CapturePlacement();
        AppWindow.Hide();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        args.Cancel = true;
        Dismiss();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (args.DidVisibilityChange && sender.IsVisible)
        {
            EnsureOwned();
            RefreshTitleBar();
            CapturePlacement();
        }

        if (args.DidPositionChange || args.DidSizeChange)
        {
            CapturePlacement();
        }
    }

    /// <summary>Closes the window for real, as the application exits.</summary>
    public void Shutdown()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        CapturePlacement();

        _rebuildTimer.Stop();
        _theme.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _bookmarks.Changed -= OnStoreChanged;
        _host.BookmarksWindowStateChanged -= OnHostStateChanged;
        AppWindow.Changed -= OnAppWindowChanged;
        Activated -= OnActivated;

        Close();
    }
}
