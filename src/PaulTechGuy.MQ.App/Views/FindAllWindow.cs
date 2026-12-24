// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Finding;
using PaulTechGuy.MQ.Folders;
using PaulTechGuy.MQ.Services;
using PaulTechGuy.MQ.Ui;
using Windows.Graphics;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// Find All: every match in the active tab, across every open one, or in the folder panel's
/// folder, listed under the document it came from, with the source pane following whichever
/// result is picked.
///
/// Built in code like the other secondary windows. It is a form rather than a document, so
/// there is no markup worth having: a search box, three switches, a scope and a list.
///
/// Closing it hides it. The results, the term and the place in the list are the whole point
/// of the window, and rebuilding them because it was dismissed would make it a dialog rather
/// than something to work through. <see cref="Shutdown"/> is the only path that truly closes.
///
/// The search runs in C# over the workspace's own copy of each document rather than through
/// the editor, because that copy is already here: every open tab's text is in memory, so
/// searching all of them costs nothing over the bridge. It trails the editor by a debounce
/// interval, which cannot matter — reaching this window and typing a term takes far longer.
///
/// A folder's files are read from disk as they are searched, except those with a tab, which are
/// searched as the tab has them. That can take seconds where the tabs take none, so a search can
/// be overtaken by the box being emptied, the window being dismissed or a tab changing meanwhile.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A Window's lifetime belongs to the framework; the search's cancellation "
        + "source is disposed whenever it is replaced and again in Shutdown, which the "
        + "application calls as it exits.")]
public sealed partial class FindAllWindow : PaletteWindow
{
    /// <summary>Why there are no rows, which is not the same question as what to say about it.</summary>
    private enum EmptyState
    {
        /// <summary>Nothing has been looked for yet.</summary>
        BeforeSearch,

        /// <summary>Something was, and it is not there.</summary>
        NothingFound,
    }

    /// <summary>Narrow enough to sit beside the editor, wide enough for a line of markdown.</summary>
    private const int DefaultMinimumWidth = 520;

    /// <summary>
    /// Tall enough that the results are still a list once the replace row and the staleness
    /// notice are both showing. It was 320 before either existed.
    /// </summary>
    private const int DefaultMinimumHeight = 368;


    /// <summary>How many terms the recent list keeps. A dropdown, not a history file.</summary>
    private const int HistoryLimit = 10;

    /// <summary>
    /// One height and one size of type for the form controls - the term box, the history
    /// button, the scope drop-down and the status row they sit above.
    ///
    /// The two buttons used to be sized from here as well, and that is what let this window
    /// drift: 32 and 14 were being restated privately where the rest of the app was reading
    /// them from Buttons.xaml. They are command buttons now and take MqCommandButtonStyle, whose
    /// floor is the same 32 - MqFormRowHeight - so the row did not move.
    ///
    /// These two stay because the controls above are not buttons and have no shared style to
    /// take. The values are the framework's own for a TextBox and a ComboBox, so a row built
    /// from them is already this tall.
    /// </summary>
    private const int ControlHeight = 32;
    private const double ControlFontSize = 14;

    private const string BeforeFirstSearch = "Results appear here";
    private const string NothingFound = "No matches";

    /// <summary>
    /// What the replace row's placeholder says before anything has been searched for.
    ///
    /// Instructional rather than descriptive, and deliberately so: the button it names used to
    /// be disabled until a search had been run, which sent people hunting for the reason. It
    /// names the next action outright instead of leaving it to be inferred from two button
    /// labels, and puts Find All where it belongs - the optional look before the leap.
    /// </summary>
    private const string BeforeFirstReplace =
        "Type what to find and what to replace it with, then press Replace All."
        + "\n\nFind All lists the matches first, if you want to look before replacing.";

    private readonly IWorkspaceService _workspace;
    private readonly ISettingsService _settings;
    private readonly IThemeService _theme;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<FindAllWindow> _logger;

    /// <summary>
    /// The search box.
    ///
    /// An AutoSuggestBox rather than a TextBox, for the list it drops under itself while a
    /// term is being typed: the recent searches that start with what is there so far. The
    /// chevron beside it still shows all of them, unfiltered.
    /// </summary>
    private readonly AutoSuggestBox _term = new();
    private readonly Button _history = new();

    /// <summary>
    /// Shows and hides the replace row, the way the editor's own find widget does it.
    ///
    /// A switch rather than a second window: the term, the three options and the scope are the
    /// same question whichever is being done with the answer, and Replace All is Find All with
    /// somewhere for the matches to go.
    /// </summary>
    private readonly ToggleButton _replaceToggle = new();

    /// <summary>
    /// What each match becomes.
    ///
    /// A TextBox where the term is an AutoSuggestBox, deliberately. The recent-terms list earns
    /// its complexity because a search is repeated across sessions; a replacement is typed once
    /// and used once, which is the same reason the editor's own widget offers no history here.
    /// </summary>
    private readonly TextBox _replaceWith = new();

    private readonly Button _replaceAll = new();
    private readonly CheckBox _matchCase = new();
    private readonly CheckBox _wholeWord = new();
    private readonly CheckBox _useRegex = new();
    /// <summary>
    /// The scope picker: a menu, not a combo box.
    ///
    /// A ComboBox marks its selection with WinUI's vertical accent bar, which appears nowhere
    /// else in Marqora. Every other mutually-exclusive choice in the app - the view modes,
    /// the theme - is a ToggleMenuFlyoutItem carrying the tick that Themes/Menus.xaml styles.
    /// This is one too, so there is one way to show what is chosen rather than two.
    /// </summary>
    private readonly DropDownButton _scope = new();
    private readonly ToggleMenuFlyoutItem _scopeAll = new() { Text = "All open tabs" };
    private readonly ToggleMenuFlyoutItem _scopeActive = new() { Text = "Active tab" };

    /// <summary>The folder panel's folder.</summary>
    private readonly ToggleMenuFlyoutItem _scopeFolder = new();

    /// <summary>The folder Find in Folder asked for. In the menu only while it is the scope.</summary>
    private readonly ToggleMenuFlyoutItem _scopeSubfolder = new();

    private readonly TextBlock _scopeLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };

    private readonly TextBlock _summary = new();
    private readonly TextBlock _stale = new();
    private readonly FontIcon _staleGlyph = new() { Glyph = "" };
    private readonly StackPanel _staleNotice = new();
    private readonly Button _clear = new();
    private readonly TextBlock _hint = new();
    private readonly Grid _replaceRow = new();

    /// <summary>Why Replace All is down, and the way out of it. Shown only while a folder is the scope.</summary>
    private readonly StackPanel _replaceNote = new();

    /// <summary>What picking a row in a file with no tab takes. Under a folder's results only.</summary>
    private readonly TextBlock _openHint = new();
    private readonly Border _frame = new();
    private readonly FindResultsList _results = new();

    /// <summary>What the rows on screen were found in, and whether they still hold.</summary>
    private FindSnapshot _snapshot = FindSnapshot.Empty;

    /// <summary>Cancels the search in flight when a newer one starts.</summary>
    private CancellationTokenSource? _search;

    /// <summary>A document has changed since the rows were found.</summary>
    private bool _isStale;

    /// <summary>The folder panel's folder when the search on screen ran.</summary>
    private string? _rootSearched;

    /// <summary>Set while a search is running, so that stopping one can say so.</summary>
    private bool _isSearching;

    /// <summary>
    /// Whether this window is the one in front. Focusing a row of a window in the background
    /// brings that window's keyboard with it, so nothing here does that unless it is.
    /// </summary>
    private bool _isActive;

    /// <summary>When the last double-click was reported, for the release that follows it. See BuildResults.</summary>
    private long _doubleTappedAt = long.MinValue / 2;

    /// <summary>The row Enter was pressed on, until it is let go. See OnResultsKeyDown.</summary>
    private FindMatchRow? _enterPressedOn;

    /// <summary>How long a release may trail the double-click it belongs to.</summary>
    private const long DoubleTapReleaseWindowMs = 1000;

    /// <summary>Set while the list is being refilled, so the rebuild is not read as a pick.</summary>
    private bool _isPopulating;

    /// <summary>Set while the search box is still owed the keyboard. See FocusTerm.</summary>
    private bool _focusPending;

    /// <summary>
    /// The text box inside the search box, once the template has been applied.
    ///
    /// An AutoSuggestBox is a text box in a wrapper and exposes none of it - no SelectAll and
    /// no selection at all. Coming back to the window on a term and finding it selected, ready
    /// to be overtyped, is worth reaching through the template for. See FocusTerm.
    /// </summary>
    private TextBox? _termText;

    /// <summary>Where the search looks. What is stored of it is written by the Choose methods.</summary>
    private readonly FindScopes _scopes;

    /// <summary>Whether the replace row is showing. Not remembered: it is a mode, not a
    /// preference.</summary>
    private bool _replaceMode;

    /// <summary>
    /// Why the list is empty, which decides what shows through it. Kept rather than passed
    /// straight to the placeholder, because the answer also depends on the mode - and the mode
    /// can change without a search running.
    /// </summary>
    private EmptyState _empty = EmptyState.BeforeSearch;

    /// <summary>
    /// Set from the moment Replace All is pressed until the whole thing is over, confirmation
    /// included, so the button cannot be pressed into a second one behind the first.
    /// </summary>
    private bool _replacing;

    private bool _isShuttingDown;

    public FindAllWindow(
        IWorkspaceService workspace,
        ISettingsService settings,
        IThemeService theme,
        IUiDispatcher ui,
        IntPtr ownerHandle,
        ILogger<FindAllWindow> logger)
        : base("Find All", DefaultMinimumWidth, DefaultMinimumHeight, settings, theme, ownerHandle, logger)
    {
        _workspace = workspace;
        _settings = settings;
        _theme = theme;
        _ui = ui;
        _logger = logger;
        _scopes = new FindScopes(settings.Current);

        Title = "Find All";

        Content = BuildContent();

        ConfigurePresenter();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;

        _theme.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _workspace.Changed += OnWorkspaceChanged;
        _settings.SettingsChanged += OnSettingsChanged;

        Activated += (_, args) =>
        {
            _isActive = args.WindowActivationState != WindowActivationState.Deactivated;

            if (_focusPending)
            {
                FocusTerm();
            }
        };
    }

    /// <summary>Raised when the user picks a result out of the list.</summary>
    public event EventHandler<FindMatchActivatedEventArgs>? MatchActivated;

    /// <summary>
    /// Raised when the user asks to replace every match listed. Nothing has been written yet -
    /// whoever owns the editor confirms it and applies it.
    /// </summary>
    public event EventHandler<ReplaceAllRequestedEventArgs>? ReplaceAllRequested;

    /// <summary>
    /// Shows the window and puts the keyboard in the search box.
    ///
    /// Unlike the cheatsheet this one does take focus, because the user has just asked to
    /// type a search term and there is nowhere else for those keystrokes to go.
    /// </summary>
    /// <param name="replaceMode">
    /// True to open with the replace row showing. Only ever turns it on: coming back by Find
    /// All should not fold away a row that is being worked in.
    /// </param>
    /// <param name="folder">A folder to search, until another scope is picked. Null leaves the scope alone.</param>
    public void Present(string? seedTerm, bool replaceMode, string? folder, RectInt32 nearby)
    {
        RestorePlacement(nearby);

        if (folder is not null)
        {
            _scopes.Ask(folder);
        }
        else if (replaceMode)
        {
            // Replace All works on tabs, so asking for it by name must not arrive on a folder with
            // its button down. For now only: the scope that is stored is left as it was.
            _scopes.AskTabs();
        }
        else
        {
            _scopes.DropMissing(Directory.Exists);
        }

        ShowScope();

        if (!string.IsNullOrEmpty(seedTerm))
        {
            _term.Text = seedTerm;
        }

        if (replaceMode)
        {
            SetReplaceMode(true);
        }

        _focusPending = true;

        AppWindow.Show();
        Activate();

        // Asking for focus inline lands on a window that is not the foreground one yet, and
        // quietly does nothing: the window comes up with the caret nowhere and the first
        // thing typed goes into the void. One turn of the queue is usually enough, and
        // Activated catches the times it is not.
        DispatcherQueue.TryEnqueue(FocusTerm);
    }

    // ------------------------------------------------------------------- content

    private Grid BuildContent()
    {
        AppSettings current = _settings.Current;

        var root = new Grid
        {
            Background = SurfaceBrush(_theme.Effective),
            RequestedTheme = _theme.Effective == AppTheme.Dark ? ElementTheme.Dark : ElementTheme.Light,
            Padding = new Thickness(12),
            RowSpacing = 10,
        };

        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        StackPanel query = BuildQuery(current);
        Grid.SetRow(query, 0);
        root.Children.Add(query);

        Grid status = BuildStatus();
        Grid.SetRow(status, 1);
        root.Children.Add(status);

        // The hint shares the results' row, so that while it is hidden it takes no spacing either.
        var results = new Grid();
        results.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        results.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        results.Children.Add(BuildResults());

        _openHint.Margin = new Thickness(2, 8, 0, 0);
        _openHint.Opacity = 0.7;
        _openHint.FontSize = 12;
        _openHint.TextTrimming = TextTrimming.CharacterEllipsis;
        _openHint.Visibility = Visibility.Collapsed;
        Grid.SetRow(_openHint, 1);
        results.Children.Add(_openHint);

        Grid.SetRow(results, 2);
        root.Children.Add(results);

        AddAccelerators(root);

        return root;
    }

    /// <summary>
    /// The search box on its own line, then the switches, with the scope and the button
    /// together at the right.
    ///
    /// Two grids rather than one with shared columns: shared, the search box's column would
    /// be sized against whichever of the scope and the button was wider, and the box would
    /// give up that much width for nothing.
    /// </summary>
    private StackPanel BuildQuery(AppSettings current)
    {
        var panel = new StackPanel { Spacing = 10 };

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // At the left edge, where the editor's own find widget keeps the same switch, and
        // before the box rather than after it: it governs the row underneath, not the term.
        // The style carries its own height; see Button-App-Standards on not overriding one.
        _replaceToggle.Style = MqStyles.ToolToggle;
        _replaceToggle.Content = ReplaceGlyph(open: false);
        _replaceToggle.Click += (_, _) => SetReplaceMode(_replaceToggle.IsChecked == true);
        ToolTipService.SetToolTip(_replaceToggle, "Replace");
        AutomationProperties.SetName(_replaceToggle, "Show replace");
        Place(grid, _replaceToggle, 0, 0);

        _term.PlaceholderText = "Find what";
        _term.Height = ControlHeight;

        // About seven terms before it scrolls. The window can be as short as
        // DefaultMinimumHeight and the popup is held inside it, so a list left to its own size
        // would be cut off instead.
        _term.MaxSuggestionListHeight = 240;

        // Enter in the box and a term picked out of the list both arrive here, which leaves
        // a KeyDown handler nothing to do.
        _term.QuerySubmitted += OnQuerySubmitted;

        // The first time the window is shown, the tree is not live yet when Present asks for
        // focus, and a box that has not loaded refuses it: the window came up with no
        // caret and the first thing typed went nowhere. This is the moment the box can take
        // it. See FocusTerm for the other two attempts.
        _term.Loaded += (_, _) =>
        {
            if (_focusPending)
            {
                FocusTerm();
            }
        };

        // Catches the box's own clear button as much as a term deleted by hand: emptying the
        // box empties the results, so the two can never disagree about what is being looked
        // at.
        _term.TextChanged += OnTermTextChanged;
        AutomationProperties.SetName(_term, "Find what");
        Place(grid, _term, 0, 1);

        _history.Style = Application.Current.Resources["MqToolButtonStyle"] as Style;
        _history.Height = ControlHeight;
        _history.Content = new FontIcon { Glyph = "", FontSize = 11 };
        _history.Click += (_, _) => ShowHistory();
        ToolTipService.SetToolTip(_history, "Recent searches");
        AutomationProperties.SetName(_history, "Recent searches");
        Place(grid, _history, 0, 2);

        panel.Children.Add(grid);
        panel.Children.Add(BuildReplace());
        panel.Children.Add(BuildReplaceNote());

        var lower = new Grid { ColumnSpacing = 8 };
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lower.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var options = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };

        options.Children.Add(Option(_matchCase, "Match case", current.FindMatchCase,
            value => _settings.Update(s => s with { FindMatchCase = value })));

        options.Children.Add(Option(_wholeWord, "Whole word", current.FindWholeWord,
            value => _settings.Update(s => s with { FindWholeWord = value })));

        options.Children.Add(Option(_useRegex, "Regular expression", current.FindUseRegex,
            value => _settings.Update(s => s with { FindUseRegex = value })));

        Place(lower, options, 0, 0);

        _scopeAll.Click += (_, _) => ChooseScope(FindScope.AllDocuments);
        _scopeActive.Click += (_, _) => ChooseScope(FindScope.ActiveDocument);
        _scopeFolder.Click += (_, _) => ChooseFolder();

        // It is there only while it is the scope, so all a click has to do is put its tick back.
        _scopeSubfolder.Click += (_, _) => ShowScope();

        var scopes = new MenuFlyout();
        scopes.Items.Add(_scopeAll);
        scopes.Items.Add(_scopeActive);
        scopes.Items.Add(new MenuFlyoutSeparator());
        scopes.Items.Add(_scopeFolder);
        scopes.Items.Add(_scopeSubfolder);

        _scope.Flyout = scopes;
        _scope.MinWidth = 150;
        _scope.Height = ControlHeight;
        _scope.FontSize = ControlFontSize;
        _scope.HorizontalContentAlignment = HorizontalAlignment.Left;
        _scope.Content = _scopeLabel;

        ShowScope();

        /*
            The accent one, because it is what this window is for.

            This used to be a plain button, and the comment here used to explain that an accent
            button would come up in the user's Windows accent rather than Marqora's teal, which
            "is the one color in the app that is nobody's choice". Both halves of that have
            since stopped being true: the teal override was removed from App.xaml deliberately,
            and the user's accent is now what the tab strip, the change notice and every dialog
            already wear. There is no longer an accent for a second window's tree to miss.

            Size and type come from the shared style rather than from this window's own
            constants - it is the same button as the one at the foot of Preferences, and it
            should not be a different size because it was written on a different day.
        */
        var find = new Button
        {
            Content = "Find All",
            Style = MqStyles.PrimaryCommandButton,
        };

        find.Click += (_, _) => Search();

        // Sitting together at the right edge: between them they are one control - what to
        // search, and go.
        var action = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = MqStyles.ButtonGroupSpacing,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        action.Children.Add(_scope);
        action.Children.Add(find);

        Place(lower, action, 0, 1);

        panel.Children.Add(lower);

        return panel;
    }

    /// <summary>
    /// The replace row, hidden until the switch beside the search box is turned on.
    ///
    /// A Grid rather than a horizontal StackPanel, for the reason the search box above is one:
    /// a text box in a StackPanel is measured against infinite width and settles at whatever it
    /// wants, which is nothing. The star column is what gives it the row.
    /// </summary>
    private Grid BuildReplace()
    {
        _replaceRow.ColumnSpacing = MqStyles.ButtonGroupSpacing;
        _replaceRow.Visibility = Visibility.Collapsed;

        _replaceRow.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _replaceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _replaceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _replaceWith.PlaceholderText = "Replace with";
        _replaceWith.Height = ControlHeight;
        _replaceWith.FontSize = ControlFontSize;
        AutomationProperties.SetName(_replaceWith, "Replace with");

        // Enter runs the search, exactly as it does in the term box. What this window commits
        // is a find; replacing is the second, deliberate press of a button.
        _replaceWith.KeyDown += (_, args) =>
        {
            if (args.Key is not VirtualKey.Enter)
            {
                return;
            }

            args.Handled = true;
            Search();
        };

        Place(_replaceRow, _replaceWith, 0, 0);

        ContentControl hint = ReplacementSyntaxHint();
        hint.VerticalAlignment = VerticalAlignment.Center;
        Place(_replaceRow, hint, 0, 1);

        /*
            Neutral, and never the default.

            The one accent on this surface belongs to Find All, which is what the window
            commits - and a button that rewrites every open document is not something to arrive
            at by pressing Enter on the way past. Button-App-Standards says a destructive action
            takes a plain fill and an explicit verb, which "Replace All" is.
        */
        _replaceAll.Content = "Replace All";
        _replaceAll.Style = MqStyles.CommandButton;
        _replaceAll.Click += (_, _) => ReplaceAll();
        ToolTipService.SetToolTip(_replaceAll, "Find every match and replace it");

        Place(_replaceRow, _replaceAll, 0, 2);

        return _replaceRow;
    }

    /// <summary>
    /// Said on screen rather than in a tooltip: a disabled control shows none, and a button that is
    /// down for a reason nobody can see is a button that looks broken.
    /// </summary>
    private StackPanel BuildReplaceNote()
    {
        _replaceNote.Orientation = Orientation.Horizontal;
        _replaceNote.Spacing = 8;
        _replaceNote.Visibility = Visibility.Collapsed;

        _replaceNote.Children.Add(new TextBlock
        {
            Text = "Replace All works on open tabs, not on a folder.",
            VerticalAlignment = VerticalAlignment.Center,
        });

        var tabs = new HyperlinkButton { Content = "Search open tabs instead", Padding = new Thickness(0) };
        tabs.Click += (_, _) => ChooseScope(FindScope.AllDocuments);
        _replaceNote.Children.Add(tabs);

        return _replaceNote;
    }

    /// <summary>
    /// What a replacement can say, stated once for the popup and for the screen reader.
    ///
    /// Only true in regular-expression mode, which is why the note at the end of the hint says
    /// so: a dollar sign in a literal replacement is a dollar sign.
    /// </summary>
    private static readonly (string Syntax, string Meaning)[] ReplacementSyntax =
    [
        ("$1", "what the first group matched, $2 the second, and so on"),
        ("${name}", "what a named group matched"),
        ("$&", "the whole match"),
        ("$$", "a single dollar sign"),
    ];

    private static ContentControl ReplacementSyntaxHint()
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 340 };

        panel.Children.Add(new TextBlock
        {
            Text = "With Regular expression on, the replacement can refer back to what matched:",
            TextWrapping = TextWrapping.Wrap,
        });

        var table = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int row = 0; row < ReplacementSyntax.Length; row++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            (string syntax, string meaning) = ReplacementSyntax[row];

            Place(table, new TextBlock { Text = syntax, FontFamily = new FontFamily("Consolas") }, row, 0);
            Place(table, new TextBlock { Text = meaning, TextWrapping = TextWrapping.Wrap }, row, 1);
        }

        panel.Children.Add(table);

        panel.Children.Add(new TextBlock
        {
            Text = "Without it, the replacement is used exactly as typed.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        });

        return DialogFields.Hint(panel, "Replacement syntax", ReplacementSyntaxHelpText());
    }

    /// <summary>
    /// The same content as a sentence, for Narrator. Built from the list above rather than
    /// written out again, so the two cannot come to disagree.
    /// </summary>
    private static string ReplacementSyntaxHelpText() =>
        "Replacement syntax. With Regular expression on: "
        + string.Join("; ", ReplacementSyntax.Select(entry => $"{entry.Syntax} is {entry.Meaning}"))
        + ". Without it, the replacement is used exactly as typed.";

    /// <summary>
    /// The line under the search box: what was found, whether it still holds, and what to do
    /// about it.
    ///
    /// Everything here is at the window's ordinary size. It was a size smaller to begin with,
    /// which read as a footnote - and the one thing on this line that must not read as a
    /// footnote is the notice saying the results no longer match the documents.
    ///
    /// The notice and its buttons sit here rather than over the list because they are a
    /// statement about the results as a whole, and because a control that comes and goes is
    /// better off at the edge of the eye than in the middle of what is being read.
    /// </summary>
    private Grid BuildStatus()
    {
        var grid = new Grid { ColumnSpacing = 10, MinHeight = ControlHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.VerticalAlignment = VerticalAlignment.Center;

        _staleGlyph.FontSize = 15;
        _staleGlyph.VerticalAlignment = VerticalAlignment.Center;

        // The text can end in a folder's name, and the summary beside it needs room too.
        _stale.MaxWidth = 280;
        _stale.TextTrimming = TextTrimming.CharacterEllipsis;
        _stale.FontWeight = FontWeights.SemiBold;
        _stale.VerticalAlignment = VerticalAlignment.Center;

        _staleNotice.Orientation = Orientation.Horizontal;
        _staleNotice.Spacing = 6;
        _staleNotice.VerticalAlignment = VerticalAlignment.Center;
        _staleNotice.Visibility = Visibility.Collapsed;
        _staleNotice.Children.Add(_staleGlyph);
        _staleNotice.Children.Add(_stale);

        ApplyCautionTheme(_theme.Effective);

        // An ordinary command button, with the background one has. It was a quiet toolbar button
        // and was invisible in both themes until the pointer found it. Neutral rather than
        // accent: Find All is what this window commits, and a surface gets one accent.
        //
        // It is the only button on this line. There was a Refresh here as well, and it ran
        // exactly what Find All runs - the same method, off the same controls - so the window
        // offered two buttons for one action and no way to tell them apart. Find All is that
        // one action, F5 is its shortcut, and the notice above says when it is worth pressing.
        _clear.Content = "Clear";
        _clear.Style = MqStyles.CommandButton;
        _clear.Visibility = Visibility.Collapsed;
        _clear.Click += (_, _) => ClearResults();
        ToolTipService.SetToolTip(_clear, "Empty the search box and the results");

        Place(grid, _summary, 0, 0);
        Place(grid, _staleNotice, 0, 1);
        Place(grid, _clear, 0, 2);

        return grid;
    }

    /// <summary>
    /// The results, framed.
    ///
    /// The frame is drawn whether or not there is anything in it, so the window keeps its
    /// shape across a search and the area is visibly reserved rather than reading as the
    /// point where the window ran out of content. The hint sits behind the list and shows
    /// through whenever the list is empty.
    /// </summary>
    private Border BuildResults()
    {
        _results.Highlight = HighlightBrush(_theme.Effective);
        _results.HighlightForeground = HighlightForegroundBrush(_theme.Effective);
        _results.Background = null;
        _results.SelectionChanged += OnResultSelectionChanged;
        _results.ItemClick += OnResultClick;

        // Before the row hears it: with item clicks on, a row takes Enter as a click and marks it
        // handled, and KeyDown never sees it.
        _results.PreviewKeyDown += OnResultsKeyDown;
        _results.PreviewKeyUp += OnResultsKeyUp;

        // A double-click is reported on the second press, with the button still down. Handing the
        // keyboard over then loses it again on the release, which lands in this window and puts it
        // back on the row. So the press is noted and the release goes, as in the Bookmarks window.
        _results.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            _doubleTappedAt = Environment.TickCount64;
        };
        _results.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            bool go = Environment.TickCount64 - _doubleTappedAt < DoubleTapReleaseWindowMs;
            _doubleTappedAt = long.MinValue / 2;

            if (go)
            {
                ActivateSelectedMatch(focusEditor: true);
            }
        }), handledEventsToo: true);

        ShowEmptyState();
        _hint.Opacity = 0.55;
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.TextAlignment = TextAlignment.Center;

        // The replace-mode text is two sentences rather than three words, so it needs somewhere
        // to wrap and a width to wrap at - left alone it would run the full span of a wide
        // window and read as a banner rather than a note.
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.MaxWidth = 380;

        var layers = new Grid();
        layers.Children.Add(_hint);
        layers.Children.Add(_results);

        _frame.Child = layers;
        _frame.BorderThickness = new Thickness(1);
        _frame.CornerRadius = new CornerRadius(4);

        ApplyFrameTheme(_theme.Effective);

        return _frame;
    }

    private static void Place(Grid grid, FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private static CheckBox Option(CheckBox box, string label, bool initial, Action<bool> persist)
    {
        box.Content = label;
        box.IsChecked = initial;
        box.FontSize = 12.5;
        box.MinWidth = 0;

        // Click rather than Checked and Unchecked: one handler, both directions.
        box.Click += (_, _) => persist(box.IsChecked == true);

        return box;
    }

    private void AddAccelerators(FrameworkElement root)
    {
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Escape, VirtualKeyModifiers.None, Dismiss));
        root.KeyboardAccelerators.Add(Accelerator(VirtualKey.F5, VirtualKeyModifiers.None, Search));

        // The same keys the editor steps its own find with, over this window's list instead.
        // Which one they mean is decided by what has focus, exactly as Ctrl+F already is.
        root.KeyboardAccelerators.Add(Accelerator(
            VirtualKey.F3,
            VirtualKeyModifiers.None,
            () => StepMatch(forward: true)));

        root.KeyboardAccelerators.Add(Accelerator(
            VirtualKey.F3,
            VirtualKeyModifiers.Shift,
            () => StepMatch(forward: false)));

        // The shortcut that opened the window brings the keyboard back to the term when the
        // window already has focus, which is what every other search box does.
        root.KeyboardAccelerators.Add(Accelerator(
            VirtualKey.F,
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            FocusTerm));

        // And the same for the shortcut that opens it on a replace. Both live here as well as
        // in the main window because the main window's accelerators are on its own tree and the
        // shell's are inside the WebView: neither can be reached from a focused palette, so
        // without this the shortcut would be a dead key in the one window it is about.
        root.KeyboardAccelerators.Add(Accelerator(
            VirtualKey.H,
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            FocusReplace));
    }

    /// <summary>Opens the replace row if it is folded away, and puts the keyboard in it.</summary>
    private void FocusReplace()
    {
        SetReplaceMode(true);

        _replaceWith.Focus(FocusState.Programmatic);
        _replaceWith.SelectAll();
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

    /// <summary>
    /// Puts the keyboard in the search box, and says whether it got there.
    ///
    /// Focus is refused while the window is still coming up, so this keeps asking - from the
    /// dispatcher, from the search box as it loads, and again on activation - until one of
    /// them takes.
    /// </summary>
    private void FocusTerm()
    {
        if (!_term.Focus(FocusState.Programmatic))
        {
            return;
        }

        _focusPending = false;

        // Not before the template has been applied, which is why this is asked for here
        // rather than in the constructor, and kept once it answers.
        _termText ??= InnerTextBox(_term);
        _termText?.SelectAll();
    }

    /// <summary>The first TextBox in a control's template, which for an AutoSuggestBox is
    /// the one being typed into.</summary>
    private static TextBox? InnerTextBox(DependencyObject root)
    {
        int children = VisualTreeHelper.GetChildrenCount(root);

        for (int i = 0; i < children; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);

            if (child is TextBox box)
            {
                return box;
            }

            if (InnerTextBox(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Searches the tabs from now on, and remembers it.</summary>
    private void ChooseScope(FindScope scope)
    {
        _scopes.PickTabs(scope);
        StoreScope();
        ShowScope();
    }

    /// <summary>Searches the folder panel's folder from now on, and remembers it.</summary>
    private void ChooseFolder()
    {
        _scopes.PickRoot();
        StoreScope();
        ShowScope();
    }

    private void StoreScope() =>
        _settings.Update(s => s with { FindScope = _scopes.Tabs, FindInFolder = _scopes.InFolder });

    /// <summary>
    /// The folder panel's folder is in the settings, which is how this window follows it without
    /// knowing the panel. Its own event would not do: a folder restored at start raises none.
    /// </summary>
    private void OnSettingsChanged(object? sender, AppSettings settings) =>
        _ui.Post(() =>
        {
            if (!_isShuttingDown && _scopes.SetRoot(_settings.Current.FolderRoot))
            {
                ShowScope();
                ShowNotice();
            }
        });

    /// <summary>
    /// Puts the tick on the chosen scope and names it on the button.
    ///
    /// Every item is written every time, unconditionally: a ToggleMenuFlyoutItem flips its
    /// own IsChecked the moment it is clicked, so clicking the one already ticked would
    /// otherwise untick it and leave the menu claiming no scope at all.
    /// </summary>
    private void ShowScope()
    {
        string? folder = _scopes.Folder;
        string? subfolder = folder is null ? null : _scopes.Subfolder;

        _scopeAll.IsChecked = folder is null && _scopes.Tabs == FindScope.AllDocuments;
        _scopeActive.IsChecked = folder is null && _scopes.Tabs == FindScope.ActiveDocument;

        _scopeFolder.Text = _scopes.Root is { } root ? FolderLabel(root) : "Folder (none open)";
        _scopeFolder.IsEnabled = _scopes.Root is not null;
        _scopeFolder.IsChecked = folder is not null && subfolder is null;

        _scopeSubfolder.Text = subfolder is null ? string.Empty : FolderLabel(subfolder);
        _scopeSubfolder.IsChecked = subfolder is not null;
        _scopeSubfolder.Visibility = subfolder is null ? Visibility.Collapsed : Visibility.Visible;

        _scopeLabel.Text = folder is not null
            ? FolderLabel(folder)
            : _scopes.Tabs == FindScope.AllDocuments ? _scopeAll.Text : _scopeActive.Text;

        ToolTipService.SetToolTip(_scope, folder is null ? "Which documents to search" : $"Searching {folder}");
        AutomationProperties.SetName(_scope, $"Search in: {_scopeLabel.Text}");

        ShowReplaceState();
    }

    private static string FolderLabel(string folder) => $"Folder: {FolderPaths.NameOf(folder)}";

    /// <summary>Replace All is down while one is running, and while the scope is a folder, which it does not work on.</summary>
    private void ShowReplaceState()
    {
        bool folder = _scopes.Folder is not null;

        _replaceAll.IsEnabled = !_replacing && !folder;
        _replaceNote.Visibility = _replaceMode && folder ? Visibility.Visible : Visibility.Collapsed;
        ShowEmptyState();
    }

    // -------------------------------------------------------------------- search

    /// <summary>
    /// Runs the search and puts the results on screen.
    ///
    /// async void because every caller is an event: a button, a key and an accelerator. The
    /// failure path is handled here rather than left to the global handler.
    /// </summary>
    private async void Search()
    {
        try
        {
            await SearchAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The Find All search failed.");
            Display(null, "The search could not be completed.", EmptyState.BeforeSearch);
        }
    }

    /// <summary>
    /// Stops the search in flight, if there is one. True when there was. Whoever calls this owns
    /// the status line from here on; the search it stopped says nothing more.
    /// </summary>
    private bool StopSearch()
    {
        bool running = _isSearching;

        _search?.Cancel();
        _search?.Dispose();
        _search = null;
        _isSearching = false;

        return running;
    }

    /// <summary>
    /// Runs the search and puts the results on screen, reporting whether it got that far.
    /// </summary>
    /// <param name="goToFirstMatch">
    /// False to leave the selection alone whatever the preference says. Replace All passes it:
    /// going to the first match switches the active tab, can turn Preview into Side by side and
    /// persist that, and takes the keyboard into the list - none of which anyone asked for a
    /// moment before a confirmation appears.
    /// </param>
    /// <returns>
    /// True only when the search finished and put rows on screen.
    ///
    /// False covers three different things - nothing typed, nothing open, a pattern that would
    /// not compile, no matches, and a search overtaken by a newer one - which have in common
    /// that there is now nothing to replace and that the reason is already on screen, or belongs
    /// to whichever search took over. Replace All needs exactly that one bit: it must not go on
    /// to rewrite anything against a list this call did not just produce.
    /// </returns>
    private async Task<bool> SearchAsync(bool goToFirstMatch = true)
    {
        // Whatever was running is now answering a question nobody is asking.
        StopSearch();

        string? folder = _scopes.Folder;
        string? root = _scopes.Root;

        var query = new FindQuery
        {
            Term = _term.Text,
            MatchCase = _matchCase.IsChecked == true,
            WholeWord = _wholeWord.IsChecked == true,
            UseRegex = _useRegex.IsChecked == true,
            Scope = _scopes.Tabs,
        };

        // Nothing typed is not a complaint. The box says what it wants and the results area
        // says where the answer will go; saying it a third time on the status line was just
        // one more thing to read.
        if (string.IsNullOrEmpty(query.Term))
        {
            Display(null, string.Empty, EmptyState.BeforeSearch);
            return false;
        }

        // The documents are taken here, on the UI thread, so the search works from strings that
        // cannot change under it rather than from the live workspace.
        List<MarkdownDocument> tabs = folder is null ? Gather(query.Scope) : [.. _workspace.Documents];
        FolderFindSource? source = folder is null ? null : new FolderFindSource(folder, tabs);

        if (source is null && tabs.Count == 0)
        {
            Display(null, "There is nothing open to search.", EmptyState.BeforeSearch);
            return false;
        }

        Remember(query.Term);

        var mine = new CancellationTokenSource();
        _search = mine;
        _isSearching = true;

        CancellationToken cancellation = mine.Token;

        _summary.Text = source is null ? "Searching…" : Searching(source);

        // Only a folder takes long enough to watch.
        Microsoft.UI.Dispatching.DispatcherQueueTimer? progress = source is null ? null : DispatcherQueue.CreateTimer();

        if (progress is not null)
        {
            progress.Interval = TimeSpan.FromMilliseconds(250);
            progress.Tick += (_, _) =>
            {
                if (!cancellation.IsCancellationRequested)
                {
                    _summary.Text = Searching(source!);
                }
            };
            progress.Start();
        }

        FindResults results;

        try
        {
            IEnumerable<FindDocument> documents = source?.Documents(cancellation) ?? tabs.Select(Snapshot);

            results = await Task
                .Run(() => DocumentFinder.Find(query, documents, cancellation), cancellation)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Whoever canceled it owns the summary line now.
            return false;
        }
        finally
        {
            progress?.Stop();

            if (ReferenceEquals(_search, mine))
            {
                _isSearching = false;
            }
        }

        // Finished, and then overtaken before it got back here.
        if (cancellation.IsCancellationRequested)
        {
            return false;
        }

        _logger.LogInformation(
            "Find All: {Matches} matches for {Length} characters across {Documents} documents.",
            results.TotalMatches,
            query.Term.Length,
            source?.FilesSearched ?? tabs.Count);

        if (source is { IsMissing: true })
        {
            Display(null, FindSummary.Missing(FolderPaths.NameOf(source.Folder)), EmptyState.NothingFound);
            return false;
        }

        if (results.Error is { } error)
        {
            Display(null, error, EmptyState.NothingFound);
            return false;
        }

        var snapshot = new FindSnapshot(
            source?.Folder,
            source?.Searched ?? tabs.Select(tab => new SearchedDocument(tab.Id, tab.Path, tab, null)),
            results.Documents);

        // Tabs may have opened, closed or changed while it ran, with no snapshot yet to hear of it.
        bool stale = snapshot.Reconcile(_workspace.Documents);

        List<FindRow> rows = Rows(results);

        Display(
            rows,
            source is null ? FindSummary.Tabs(results) : FindSummary.Folder(results, source.Coverage),
            EmptyState.NothingFound,
            snapshot);

        // The panel may have moved on while it ran.
        _rootSearched = root;
        ShowNotice();

        if (stale)
        {
            MarkStale();
        }

        // Only while this window is in front. A folder can take long enough that whoever asked is
        // typing in the document again, and the keyboard is not this window's to take back.
        if (goToFirstMatch && _isActive && _settings.Current.FindSelectFirstResult)
        {
            SelectFirstMatch(rows);
        }

        // A search that found nothing ran perfectly well, but it leaves nothing to replace, and
        // "No matches." is already on the status line saying so.
        return rows.Count > 0;
    }

    private static string Searching(FolderFindSource source) =>
        $"Searching {FolderPaths.NameOf(source.Folder)}… {source.FilesSearched:N0} files";

    /// <summary>
    /// Picks the first match and hands the list the keyboard, which is what the preference
    /// asks for and what a click on that row would have done anyway.
    ///
    /// The selection is deliberately made outside <see cref="_isPopulating"/>: it is meant to
    /// be read as a pick, so <see cref="OnResultSelectionChanged"/> takes the editor there.
    /// That carries the whole of the behavior - activating the document the match is in,
    /// splitting the panes if the preview had them to itself, and selecting the match -
    /// rather than opening a second route to the same place that could drift from the first.
    /// One thing a click does that this does not: a file with no tab is selected and not opened.
    ///
    /// Focus goes to the row's own container rather than to the list, so the arrow keys walk
    /// on from this match rather than from wherever the list last had focus. A container
    /// exists only once the list has been laid out and the list was handed its items a moment
    /// ago, which is what the UpdateLayout is for; the list itself is the fallback for a row
    /// that still has none - virtualisation means one is not guaranteed.
    /// </summary>
    private void SelectFirstMatch(IReadOnlyList<FindRow> rows)
    {
        // The first row is a heading, always: Rows writes one per document before its
        // matches. A heading is not somewhere to be sent, so the first *match* is the target.
        if (rows.FirstOrDefault(row => row is FindMatchRow) is not { } first)
        {
            return;
        }

        _results.SelectedItem = first;
        _results.ScrollIntoView(first);
        _results.UpdateLayout();

        if (_results.ContainerFromItem(first) is Control container)
        {
            container.Focus(FocusState.Programmatic);
        }
        else
        {
            _results.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>The tabs a search of the tabs covers.</summary>
    private List<MarkdownDocument> Gather(FindScope scope) =>
        scope == FindScope.ActiveDocument
            ? _workspace.Active is { } active ? [active] : []
            : [.. _workspace.Documents];

    /// <summary>
    /// The documents the rows on screen came from, in tab order, holding the text they were
    /// found in.
    ///
    /// Deliberately not <see cref="Gather"/>. Gather reads the live workspace, and the live
    /// workspace is not what the list describes: with the scope on the active tab, searching one
    /// document and then clicking another tab would have Replace All rewrite the tab now in
    /// front - whose matches were never listed - and with the scope on every tab, a document
    /// opened since the search would be swept in unseen. Neither is something the user could
    /// have confirmed, because neither was ever on screen.
    ///
    /// A document closed since the search simply is not here, which is the right answer.
    ///
    /// The text is the one recorded at search time rather than the one there now. Replace All
    /// searches immediately before it calls this, so the two are the same string in every
    /// ordinary case; taking the recorded one means a document that moved in the gap fails the
    /// check at the point of writing rather than being rewritten against text nobody read.
    /// </summary>
    private List<FindDocument> SearchedDocuments() => SearchedDocuments(out _);

    /// <summary>
    /// The searched documents Replace All may write, and how many it had to leave behind.
    ///
    /// <paramref name="readOnlyWithMatches"/> counts only documents that were actually searched
    /// and are marked read-only - a marked document nobody searched is not something the
    /// confirmation has any business mentioning.
    /// </summary>
    private List<FindDocument> SearchedDocuments(out int readOnlyWithMatches)
    {
        var documents = new List<FindDocument>();

        readOnlyWithMatches = 0;

        foreach (MarkdownDocument document in _workspace.Documents)
        {
            // A document marked read-only is left out here rather than turned away later, and
            // the difference is what the confirmation says. Everything downstream counts from
            // this list - the matches, the document count, the sentence the user is asked to
            // agree to - so a marked document still in it would have the dialog promise twelve
            // documents and then quietly rewrite eleven.
            //
            // Only Replace All calls this. Searching a read-only document is exactly what one
            // is for, and the results list is built from somewhere else entirely.
            if (document.IsReadOnly)
            {
                // Counted only if it was searched, so the number means "had matches you can
                // see" rather than "happens to be open".
                if (_snapshot.TextOf(document.Id) is not null)
                {
                    readOnlyWithMatches++;
                }

                continue;
            }

            if (_snapshot.TextOf(document.Id) is { } text)
            {
                documents.Add(new FindDocument(
                    document.Id,
                    document.DisplayName,
                    document.DisplayPath,
                    text));
            }
        }

        return documents;
    }

    private static FindDocument Snapshot(MarkdownDocument document) =>
        new(document.Id, document.DisplayName, document.DisplayPath, document.Text);

    private static List<FindRow> Rows(FindResults results)
    {
        var rows = new List<FindRow>();

        foreach (FindDocumentMatches document in results.Documents)
        {
            rows.Add(new FindHeadingRow(
                document.DocumentId,
                document.Name,
                document.Path,
                document.Matches.Count));

            foreach (FindMatch match in document.Matches)
            {
                rows.Add(new FindMatchRow(document.DocumentId, match));
            }
        }

        return rows;
    }

    /// <summary>
    /// Puts rows and a summary on screen together, so the two never disagree, and starts the
    /// staleness watch over again: what is on screen has just been stated afresh.
    ///
    /// <paramref name="snapshot"/> is what the rows were found in, and null when there are no
    /// rows to go stale.
    /// </summary>
    private void Display(
        IReadOnlyList<FindRow>? rows,
        string summary,
        EmptyState empty,
        FindSnapshot? snapshot = null)
    {
        _empty = empty;

        _snapshot = snapshot ?? FindSnapshot.Empty;
        _results.Snapshot = _snapshot;

        _isStale = false;
        _rootSearched = _scopes.Root;

        _isPopulating = true;
        _results.ItemsSource = rows;
        _isPopulating = false;

        bool any = rows is { Count: > 0 };

        // Clear is about a list, so it arrives with one and leaves with it.
        _clear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        // The hint shows through the empty list, so it has to go when there are rows over it.
        ShowEmptyState();
        _hint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        _openHint.Visibility = any && _snapshot.IsFolder ? Visibility.Visible : Visibility.Collapsed;
        ShowOpenHint();

        ShowNotice();
        _summary.Text = summary;

        // A folder's summary can run past the end of a narrow line.
        ToolTipService.SetToolTip(_summary, summary.Length == 0 ? null : summary);
    }

    /// <summary>
    /// Writes the placeholder for the state the list is in and the mode the window is in.
    ///
    /// Only the before-search text differs by mode, and only because the replace row has
    /// something worth teaching: which button to press. "No matches" answers the same question
    /// either way.
    ///
    /// Computed rather than stored so that folding the replace row in and out changes the
    /// message under an empty list without a search having to run.
    /// </summary>
    private void ShowEmptyState() =>
        _hint.Text = _empty switch
        {
            EmptyState.BeforeSearch when _replaceMode && _scopes.Folder is null => BeforeFirstReplace,
            EmptyState.BeforeSearch => BeforeFirstSearch,
            _ => NothingFound,
        };

    /// <summary>
    /// Empties the box and the list, and hands the keyboard back to the box.
    ///
    /// Reachable two ways on purpose: this button, and the search box's own clear button
    /// through <see cref="OnTermTextChanged"/>. Whichever one is reached for, the term and
    /// the results go together.
    /// </summary>
    private void ClearResults()
    {
        StopSearch();
        _term.Text = string.Empty;
        Display(null, string.Empty, EmptyState.BeforeSearch);
        FocusTerm();
    }

    private void OnTermTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_term.Text.Length == 0)
        {
            // Or its results would land under an empty box.
            StopSearch();
            Display(null, string.Empty, EmptyState.BeforeSearch);
        }

        // Only what was typed. Choosing from the list writes the term into the box, and so
        // does the recent-searches menu; reopening the list over either would be answering a
        // question that has just been settled.
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        Suggest(_term.Text);
    }

    /// <summary>
    /// Drops the recent searches that start with what has been typed under the box.
    ///
    /// Every one of them, not the best one: the point of the list is that it can be read and
    /// picked from. Typing on narrows it, Up and Down walk it, Enter takes whichever is
    /// highlighted - or, if none is, whatever is in the box. Nothing is written into the box
    /// until a term is actually chosen, so the letters under the caret are only ever the ones
    /// that were typed there.
    ///
    /// The recent list is newest first and the filter keeps that order, so the term searched
    /// for most recently is the one at the top.
    /// </summary>
    private void Suggest(string typed)
    {
        // An empty box is not a term being typed, and every search ever made is not a
        // suggestion. The chevron is right there for the whole list.
        if (typed.Length == 0)
        {
            _term.IsSuggestionListOpen = false;

            return;
        }

        // Case-insensitively, whatever Match case is set to: the recent list is a memory of
        // what was typed, not a second place for the search options to be applied.
        List<string> matches =
        [
            .. _settings.Current.RecentSearches.Where(recent =>
                recent.StartsWith(typed, StringComparison.OrdinalIgnoreCase)),
        ];

        _term.ItemsSource = matches;
        _term.IsSuggestionListOpen = matches.Count > 0;
    }

    // ----------------------------------------------------------------- replacing

    /// <summary>
    /// Shows or hides the replace row.
    ///
    /// Nothing else moves. The term, the three switches, the scope and the results already on
    /// screen are the same question either way, which is what makes this a mode rather than a
    /// second window - and why switching into it does not re-run anything.
    /// </summary>
    private void SetReplaceMode(bool on)
    {
        _replaceMode = on;

        _replaceToggle.IsChecked = on;
        _replaceToggle.Content = ReplaceGlyph(on);
        _replaceRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

        // The placeholder under an empty list says something different in each mode, and the
        // mode has just changed without a search having run. So does the note about a folder.
        ShowReplaceState();
    }

    /// <summary>Chevron down while the row is showing, right while it is folded away.</summary>
    private static FontIcon ReplaceGlyph(bool open) =>
        new() { Glyph = open ? "" : "", FontSize = 11 };

    /// <summary>
    /// Works out what every match would become, and asks for it to be applied.
    ///
    /// async void because it is an event, like <see cref="Search"/>, and the failure path is
    /// handled here rather than left to the global handler. Nothing is written from this
    /// window: it owns the question, and whoever owns the editor owns the answer.
    /// </summary>
    private async void ReplaceAll()
    {
        if (_replacing)
        {
            return;
        }

        try
        {
            _replacing = true;

            // Down for the duration of something the user just started, which reads as work in
            // progress. That is the opposite of the button's old resting state, which was down
            // for a rule nothing on screen explained.
            ShowReplaceState();

            await ReplaceAllAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The Replace All failed.");
            _summary.Text = "The replacement could not be completed.";
        }
        finally
        {
            _replacing = false;
            ShowReplaceState();
        }
    }

    private async Task ReplaceAllAsync()
    {
        // The button is down for a folder. This is what makes sure of it: nothing below may ever
        // be handed files that nobody has open.
        if (_scopes.Folder is not null)
        {
            return;
        }

        var query = new ReplaceQuery
        {
            Find = new FindQuery
            {
                Term = _term.Text,
                MatchCase = _matchCase.IsChecked == true,
                WholeWord = _wholeWord.IsChecked == true,
                UseRegex = _useRegex.IsChecked == true,
                Scope = _scopes.Tabs,
            },
            Replacement = _replaceWith.Text,
        };

        // The one thing this button cannot do anything about. It says so and points at the box
        // rather than going quiet, and the message is written here rather than left to the
        // search, whose own empty-term path deliberately blanks the status line.
        if (string.IsNullOrEmpty(query.Find.Term))
        {
            _summary.Text = "Type what to find, then press Replace All.";
            FocusTerm();

            return;
        }

        /*
            Find first, always.

            Replace All used to be disabled until a search had been run, which meant pressing a
            different button first for reasons nothing on screen gave. Running the search here
            instead is what makes the button work on its own - and it is also what keeps the
            rows honest, because the list is rebuilt moments before the scan. Editing the term
            without searching, switching scope, or editing a document all used to leave the list
            describing one thing while a replace did another.

            The answer matters more than it looks. A false means there is nothing to replace -
            nothing open, no matches, a pattern that would not compile - or that a keystroke
            started a newer search that cancelled this one part-way. That last case is the
            dangerous one: the cancelled search returns quietly without touching the list, so
            going on would rewrite whatever the *previous* search happened to leave behind. In
            every case the reason is already on the status line, or belongs to the search that
            took over.
        */
        bool found;

        try
        {
            found = await SearchAsync(goToFirstMatch: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Search() carries this handling for its own callers; reaching SearchAsync directly
            // means owning it here too, or a search that fell over would be reported as a
            // replacement that did.
            _logger.LogError(ex, "The search inside Replace All failed.");
            Display(null, "The search could not be completed.", EmptyState.BeforeSearch);

            return;
        }

        if (!found)
        {
            return;
        }

        List<FindDocument> documents = SearchedDocuments(out int readOnly);

        if (documents.Count == 0)
        {
            // Named rather than left as "nothing to replace in", which would read as a bug to
            // somebody looking at a list of matches.
            _summary.Text = readOnly > 0
                ? "Nothing to replace in — every document with matches is read-only."
                : "There is nothing to replace in.";

            return;
        }

        ReplaceResults results = await Task
            .Run(() => DocumentReplacer.Replace(query, documents))
            .ConfigureAwait(true);

        if (results.Error is { } error)
        {
            _summary.Text = error;
            return;
        }

        // The ceiling stops the scan part-way through the documents, so what came back covers
        // an arbitrary part of the workspace. Listing that much is useful; rewriting that much
        // is not, because which part it covers is not something the user can see.
        if (results.Truncated)
        {
            _summary.Text = $"More than {DocumentFinder.MatchLimit} matches. "
                + "Narrow the search before replacing.";
            return;
        }

        if (results.IsEmpty)
        {
            _summary.Text = "No matches to replace.";
            return;
        }

        if (ReplaceAllRequested is not { } handler)
        {
            return;
        }

        var request = new ReplaceAllRequestedEventArgs(
            results.Documents,
            results.TotalMatches,
            isDeletion: string.IsNullOrEmpty(query.Replacement),
            readOnlyDocuments: readOnly);

        handler(this, request);

        _logger.LogInformation(
            "Replace All: offered {Matches} matches across {Documents} documents, "
                + "leaving out {ReadOnly} marked read-only.",
            results.TotalMatches,
            results.Documents.Count,
            readOnly);

        // Waited on so the button stays down until the whole thing is over, the confirmation
        // included. See ReplaceAllRequestedEventArgs.Completion.
        await request.Completion.Task.ConfigureAwait(true);
    }

    // ----------------------------------------------------------------- staleness

    /// <summary>
    /// Notices when a searched document moves on beneath the results.
    ///
    /// Nothing is re-run and nothing is thrown away. The list stays exactly as it was and
    /// says it may be out of date, because the alternative — reshuffling the rows under the
    /// cursor on every keystroke — would make it useless as a list to work through. Picking a
    /// row that has since moved still lands on the right text; the view model checks before
    /// it selects anything.
    /// </summary>
    private void OnWorkspaceChanged(object? sender, WorkspaceChangedEventArgs e) =>
        _ui.Post(() => NoteWorkspaceChange(e));

    private void NoteWorkspaceChange(WorkspaceChangedEventArgs e)
    {
        FindNote note = _snapshot.Note(e);

        if (note.Rows.Count > 0)
        {
            if (_snapshot.IsFolder)
            {
                foreach (Guid row in note.Rows)
                {
                    _results.RedrawHeading(row);
                }

                ShowOpenHint();
            }
            else
            {
                // A closed tab's matches fade along with its heading.
                Rebuild();
            }
        }

        if (note.IsStale)
        {
            MarkStale();
        }
    }

    private void MarkStale()
    {
        _isStale = true;
        ShowNotice();
    }

    /// <summary>
    /// Says why the rows may not be what they seem: the panel has gone to another folder since a
    /// folder was searched, or a document has changed.
    ///
    /// The rows of the earlier folder are kept, because they still open their files and somebody
    /// may be working through them. But the scope button names the new folder already, and the two
    /// must not be read together. That comes first when both are true: searching again answers
    /// both, and only this one says it will look somewhere else.
    /// </summary>
    private void ShowNotice()
    {
        bool elsewhere = _results.ItemsSource is IReadOnlyList<FindRow> { Count: > 0 }
            && _snapshot.IsFolder
            && _scopes.HasLeft(_rootSearched);

        _staleNotice.Visibility = elsewhere || _isStale ? Visibility.Visible : Visibility.Collapsed;

        _stale.Text = elsewhere
            ? $"These results are from {FolderPaths.NameOf(_snapshot.Folder!)}"
            : "Documents have changed";

        ToolTipService.SetToolTip(_staleNotice, elsewhere
            ? $"Found in {_snapshot.Folder}. The folder panel has changed since. F5 searches: {_scopeLabel.Text}"
            : "Search again (F5) to bring the results up to date");
    }

    private void Remember(string term) =>
        _settings.Update(s => s with
        {
            FindHistory =
            [
                .. new[] { term }
                    .Concat(s.RecentSearches.Where(recent => !string.Equals(recent, term, StringComparison.Ordinal)))
                    .Take(HistoryLimit),
            ],
        });

    private void ShowHistory()
    {
        var flyout = new MenuFlyout();

        foreach (string term in _settings.Current.RecentSearches)
        {
            var item = new MenuFlyoutItem { Text = term };

            item.Click += (_, _) =>
            {
                _term.Text = term;
                Search();
            };

            flyout.Items.Add(item);
        }

        if (flyout.Items.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "Nothing searched for yet", IsEnabled = false });
        }

        // Down from the chevron. Left to itself the flyout picks whichever side it has room
        // for, and near the top of a screen that is above the button the arrow points down
        // from - which reads as the wrong menu opening.
        flyout.Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;

        flyout.ShowAt(_history);
    }

    // ------------------------------------------------------------------- picking

    private void OnResultSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isPopulating)
        {
            return;
        }

        ShowOpenHint();

        // Moving through the list shows each match without taking the keyboard away from it,
        // so the arrow keys keep working. In a file with no tab it only moves: walking past forty
        // files must not open forty tabs. A click or Enter opens one.
        if (_results.SelectedItem is FindMatchRow row && !IsClosedFile(row))
        {
            Activate(row, focusEditor: false);
        }
    }

    /// <summary>
    /// A click on a match in a file with no tab opens it. Every other row has already been answered
    /// by the selection it moved, and one already selected has nothing left to show.
    /// </summary>
    private void OnResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FindMatchRow row && IsClosedFile(row))
        {
            Activate(row, focusEditor: false);
        }
    }

    /// <summary>Whether a row is in a file that is there to be opened and has no tab.</summary>
    private bool IsClosedFile(FindMatchRow row) =>
        _snapshot.IsFolder && _snapshot.StateOf(row.DocumentId) is { DocumentId: null };

    /// <summary>Says what the selected row will do, where the selection alone shows nothing.</summary>
    private void ShowOpenHint() =>
        _openHint.Text = _results.SelectedItem switch
        {
            FindMatchRow row when IsClosedFile(row) =>
                $"Enter opens {_snapshot.StateOf(row.DocumentId)!.Name}.",
            null => "Click a match, or press Enter on it, to open its file.",

            FindMatchRow => "Enter goes to the text.",

            // Kept rather than emptied, so the list does not change height as the selection moves.
            _ => " ",
        };

    /// <summary>
    /// Moves the selection to the next or previous match, stepping over the document headings.
    ///
    /// F3 means "next match", and a heading is not one: it is inert - selecting one shows
    /// nothing, because <see cref="ActivateSelectedMatch"/> only answers to a match row - so
    /// landing on one would spend a keystroke doing nothing at every document boundary. The
    /// arrow keys still walk every row, which is the difference between "next row" and "next
    /// match".
    ///
    /// Wraps at either end, the way the editor's own F3 does. Moving the selection is all this
    /// does; showing the match in the editor is <see cref="OnResultSelectionChanged"/>'s job
    /// already, and it deliberately leaves the keyboard where it is.
    /// </summary>
    private void StepMatch(bool forward)
    {
        if (_results.ItemsSource is not IReadOnlyList<FindRow> rows)
        {
            return;
        }

        List<int> matches = [.. Enumerable
            .Range(0, rows.Count)
            .Where(index => rows[index] is FindMatchRow)];

        if (matches.Count == 0)
        {
            return;
        }

        int selected = _results.SelectedIndex;

        // The first match after the selection, or the last one before it. A heading sitting
        // between the two counts as neither, which is the whole point. Nothing selected is -1,
        // and falls out as the first match going forward and the last going back.
        int at = forward
            ? matches.FindIndex(index => index > selected)
            : matches.FindLastIndex(index => index < selected);

        if (at < 0)
        {
            at = forward ? 0 : matches.Count - 1;
        }

        _results.SelectedIndex = matches[at];
        _results.ScrollIntoView(rows[matches[at]]);
    }

    private void OnResultsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;

        // Only noted here, and acted on when the key comes up. Going on the press moved the
        // keyboard to the text with the key still down, and a key that repeats then typed line
        // breaks over the match it had just selected.
        if (!e.KeyStatus.WasKeyDown)
        {
            _enterPressedOn = _results.SelectedItem as FindMatchRow;
        }
    }

    private void OnResultsKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;

        FindMatchRow? pressedOn = _enterPressedOn;
        _enterPressedOn = null;

        // Pressed and let go on the same row. Enter in the search box can move the keyboard here
        // before it comes up, and that release is not an answer to any row.
        if (pressedOn is not { } row || !ReferenceEquals(row, _results.SelectedItem))
        {
            return;
        }

        // In a file with no tab the first Enter only opens it, as a click does: the keyboard has no
        // other way to look at one and walk on down the list. Once it is open, Enter goes there.
        Activate(row, focusEditor: !IsClosedFile(row));
    }

    /// <summary>
    /// Enter in the search box, and a term picked out of the list, are the same instruction.
    ///
    /// The term comes from the event, not from the box. An AutoSuggestBox has not finished
    /// writing the picked term into itself when this runs, so reading Text here gives the
    /// letters that were typed before the pick - the very text the pick was meant to replace.
    /// ChosenSuggestion is the picked term, and is null when Enter was pressed without one;
    /// QueryText is what was typed. Between them they always name what was asked for.
    ///
    /// It is written back to the box before the search rather than left to the control, so
    /// that from here on there is one term: the one the box shows, the one searched for and
    /// the one remembered.
    /// </summary>
    private void OnQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        // Programmatic, so OnTermTextChanged does not read it as typing and drop the list
        // back open over the results that are about to arrive.
        _term.Text = args.ChosenSuggestion as string ?? args.QueryText;

        Search();
    }

    /// <summary>
    /// Reports the selected match, if the selection is one. A heading is selectable like any
    /// other row and picking one does nothing, which is the right answer for a heading.
    /// </summary>
    private void ActivateSelectedMatch(bool focusEditor)
    {
        if (_results.SelectedItem is FindMatchRow row)
        {
            Activate(row, focusEditor);
        }
    }

    /// <summary>
    /// Asks for a match to be shown. The document is named as it is now, not as it was searched: a
    /// file closed and opened again since has another id, and one with no tab goes by its path.
    /// </summary>
    private void Activate(FindMatchRow row, bool focusEditor)
    {
        FindRowState? state = _snapshot.IsFolder ? _snapshot.StateOf(row.DocumentId) : null;

        MatchActivated?.Invoke(this, new FindMatchActivatedEventArgs(
            state?.DocumentId ?? row.DocumentId,
            row.Match,
            focusEditor,
            state?.Path));
    }

    // -------------------------------------------------------------------- window

    /// <summary>
    /// The tint behind a match in the list.
    ///
    /// Dark is <see cref="MatchColors"/>, the same color the source pane selects a picked
    /// result with, so a match looks the same in the row as it does in the text the row
    /// points at. Light is Marqora's teal at about a third strength, which is all it has ever
    /// needed - the teal itself from <see cref="AccentColors"/>, where the preview gets it,
    /// rather than the copy of it that used to be written out here.
    ///
    /// A fixed color rather than a resource lookup, for the same reason
    /// <see cref="SurfaceBrush"/> is.
    /// </summary>
    private static SolidColorBrush HighlightBrush(AppTheme theme) =>
        new(theme == AppTheme.Dark
            ? MatchColors.Background
            : AccentColors.Tint(AppTheme.Light, 0x66));

    /// <summary>
    /// The text on the tint, in dark mode only: the light tint is translucent and the row's
    /// ordinary color still reads through it, while the dark one is chosen to be seen and
    /// needs text that can be seen on top of it. Null leaves the row as it was.
    /// </summary>
    private static SolidColorBrush? HighlightForegroundBrush(AppTheme theme) =>
        theme == AppTheme.Dark ? new SolidColorBrush(MatchColors.Foreground) : null;

    /// <summary>
    /// Paints the staleness notice in Windows' own caution color - amber, and the color
    /// this app uses for nothing else, so the notice cannot be mistaken for another line of
    /// status. Written out per theme for the reason <see cref="SurfaceBrush"/> gives.
    /// </summary>
    private void ApplyCautionTheme(AppTheme theme)
    {
        var caution = new SolidColorBrush(theme == AppTheme.Dark
            ? Rgb(0xFC, 0xE1, 0x00)
            : Rgb(0x9D, 0x5D, 0x00));

        _staleGlyph.Foreground = caution;
        _stale.Foreground = caution;
    }

    /// <summary>
    /// The frame around the results: a hairline and a surface a shade apart from the page, so
    /// the area reads as somewhere content goes rather than as blank window.
    /// </summary>
    private void ApplyFrameTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;

        _frame.Background = new SolidColorBrush(dark ? Rgb(0x2B, 0x2B, 0x2B) : Rgb(0xFF, 0xFF, 0xFF));
        _frame.BorderBrush = new SolidColorBrush(dark ? Rgb(0x3A, 0x3A, 0x3A) : Rgb(0xE1, 0xE1, 0xE1));
    }

    private void OnEffectiveThemeChanged(object? sender, AppTheme theme)
    {
        if (Content is Grid root)
        {
            root.RequestedTheme = theme == AppTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
            root.Background = SurfaceBrush(theme);
        }

        ApplyTitleBarTheme(theme);
        ApplyCautionTheme(theme);
        ApplyFrameTheme(theme);

        _results.Highlight = HighlightBrush(theme);
        _results.HighlightForeground = HighlightForegroundBrush(theme);
        Rebuild();
    }

    /// <summary>
    /// Redraws the rows in place, keeping the selection. The tint is baked into a row when it
    /// is built, so a theme change has to go back over them.
    /// </summary>
    private void Rebuild()
    {
        if (_results.ItemsSource is not { } rows)
        {
            return;
        }

        object? selected = _results.SelectedItem;

        _isPopulating = true;
        _results.ItemsSource = null;
        _results.ItemsSource = rows;
        _results.SelectedItem = selected;
        _isPopulating = false;
    }

    private void Dismiss()
    {
        CapturePlacement();

        // Nobody is waiting for it any more, and landing later it could move them to another tab.
        if (StopSearch())
        {
            _summary.Text = "The search was stopped. F5 runs it again.";
        }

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

    /// <summary>Closes the window for real, as the application exits.</summary>
    public void Shutdown()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        CapturePlacement();

        StopSearch();

        _theme.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _workspace.Changed -= OnWorkspaceChanged;
        _settings.SettingsChanged -= OnSettingsChanged;
        AppWindow.Changed -= OnAppWindowChanged;

        Close();
    }

    // ----------------------------------------------------------------- placement

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (args.DidVisibilityChange && sender.IsVisible)
        {
            EnsureOwned();

            // The window is placed before it is shown, and CapturePlacement ignores an
            // invisible window because its bounds are not yet meaningful. Without this, a
            // window the user never moved would have no remembered geometry.
            CapturePlacement();
        }

        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        CapturePlacement();
    }

    /// <summary>Where Find All was last left. See <see cref="AppSettings.FindAllPlacement"/>.</summary>
    protected override WindowPlacement SavedPlacement => _settings.Current.FindAllPlacement;

    protected override AppSettings StorePlacement(AppSettings settings, WindowPlacement placement) =>
        settings with { FindAllWindow = placement };
}
