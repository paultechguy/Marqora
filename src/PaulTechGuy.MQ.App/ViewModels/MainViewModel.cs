// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Abstractions.Analysis;
using PaulTechGuy.MQ.Abstractions.Editing;
using PaulTechGuy.MQ.Abstractions.Formatting;
using PaulTechGuy.MQ.Abstractions.Rendering;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Spelling;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Exporting;
using PaulTechGuy.MQ.Services;
using PaulTechGuy.MQ.Finding;
using PaulTechGuy.MQ.Folders;
using PaulTechGuy.MQ.Folio;
using PaulTechGuy.MQ.Formatting;
using PaulTechGuy.MQ.Markdown;
using PaulTechGuy.MQ.Rendering;
using PaulTechGuy.MQ.Themes;
using Windows.ApplicationModel.DataTransfer;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// Drives the main window.
///
/// It owns no file or rendering logic of its own: it coordinates the workspace, settings and
/// recent-file services, renders through <see cref="IMarkdownRenderer"/>, and pushes results
/// at whatever <see cref="IPreviewHost"/> is attached.
///
/// <see cref="Tabs"/> mirrors the workspace's document list. TabView both reads and writes
/// that collection, because drag-reordering moves items in the bound source directly.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IWorkspaceService _workspace;
    private readonly ISettingsService _settings;
    private readonly IRecentFilesService _recent;
    private readonly IMarkdownRenderer _renderer;
    private readonly IFileDialogService _fileDialogs;
    private readonly IDialogService _dialogs;
    private readonly IThemeService _themeService;
    private readonly ThemeLibrary _colorThemes;
    private readonly ColorThemeWatcher _colorThemeWatcher;
    private readonly IUiDispatcher _ui;
    private readonly HtmlExportJob _htmlJob;
    private readonly WordExportJob _wordJob;
    private readonly PdfExportJob _pdfJob;
    private readonly ExportRenderHost _exportRenderHost;
    private readonly RenderedHtmlPackager _packager;
    private readonly IExportDialogService _exportDialogs;
    private readonly IFolioDialogService _folioDialogs;
    private readonly FolioWriter _folioWriter;
    private readonly FolioPageJob _folioPageJob;
    private readonly FolioShrinker _folioShrinker;
    private readonly FolioFetcher _folioFetcher;
    private readonly IPrintDialogService _printDialogs;
    private readonly IMarkdownFormatter _formatter;
    private readonly IMarkdownEditor _editor;
    private readonly IMarkdownAnalyzer _analyzer;
    private readonly ISpellingAnalyzer _spelling;
    private readonly UserDictionaryService _dictionary;
    private readonly ISnippetCatalog _snippets;
    private readonly IFormatDialogService _formatDialogs;
    private readonly IPreferencesDialogService _preferencesDialogs;
    private readonly ICheatsheetService _cheatsheet;
    private readonly IDiagramWindowService _diagramWindows;
    private readonly IImageWindowService _imageWindows;
    private readonly IFindAllWindowService _findAll;
    private readonly IExportReportService _exportReports;
    private readonly IWelcomeDocumentService _welcome;
    private readonly IUpdateReminderService _updates;
    private readonly IDocumentAssetStore _assets;
    private readonly IPastedImageTracker _pastedImages;
    private readonly IDocumentLocks _locks;
    private readonly IDocumentPins _pins;
    private readonly IBookmarks _bookmarks;
    private readonly IBookmarksWindowService _bookmarksWindow;
    private readonly IRecycleBin _recycleBin;
    private readonly IAppPaths _paths;
    private readonly ILogger<MainViewModel> _logger;

    private IPreviewHost? _host;

    /// <summary>
    /// What every export renders through: the same preview, seen as the renderer it also is, so
    /// the exports ask of it only what marqora-cli asks of its headless host (CLI-ARC-04).
    /// </summary>
    private IDocumentRenderer? _documentRenderer;

    /// <summary>
    /// The welcome document waiting to be opened, or null when this version has already shown
    /// it. Decided during <see cref="InitializeAsync"/> - before the session is restored, so
    /// that a restored copy of it holds this release's text - and acted on afterwards by
    /// <see cref="ShowWelcomeAsync"/>.
    /// </summary>
    private string? _welcomePath;

    /// <summary>Set while this class is reordering Tabs, so the change is not echoed back.</summary>
    private bool _isSyncingTabs;

    /// <summary>
    /// Tabs closed most recently first, each remembering the path and the index it held in
    /// <see cref="Tabs"/> so Ctrl+Shift+T can put it back where it was. Untitled documents
    /// have no path to reopen from, so closing one is never pushed here - see
    /// <see cref="_lastCloseWasUntitled"/> for how that still disables the command.
    /// </summary>
    private readonly List<ClosedTabRecord> _closedTabs = [];

    /// <summary>Caps <see cref="_closedTabs"/> so the history cannot grow without bound.</summary>
    private const int MaxClosedTabHistory = 10;

    /// <summary>
    /// Whether the most recently closed tab of any kind - not only the ones recorded in
    /// <see cref="_closedTabs"/> - was untitled. Reopen Closed Tab answers "can I get back
    /// what I just closed", not "is there anything reopenable left further back", so this
    /// blocks the command even while an older, reopenable tab is still sitting in the stack.
    /// </summary>
    private bool _lastCloseWasUntitled;

    /// <summary>One entry in <see cref="_closedTabs"/>.</summary>
    private readonly record struct ClosedTabRecord(string Path, int Index);

    // Plain fields behind CanUndo and CanRedo rather than observable properties, because
    // neither is the whole answer on its own: what the shell reports is true only while a
    // document is open, and a closed tab takes its undo stack with it without the shell
    // having any caret left to say so from.
    private bool _shellCanUndo;
    private bool _shellCanRedo;

    /// <summary>
    /// How many replacements a dead link is offered. Three, because the menu also carries the
    /// escape hatches and a list long enough to scan is a list nobody reads.
    /// </summary>
    private const int MaximumLinkSuggestions = 3;

    /// <summary>
    /// The most files a folder listing will consider when working out what a dead link meant.
    ///
    /// A document saved into a home directory or the root of a drive has a great many
    /// neighbours, and this runs on the UI thread while a menu is opening.
    /// </summary>
    private const int MaximumLinkCandidates = 500;

    /// <summary>
    /// Every anchor the last render found - heading slugs and hand-written HTML ids alike.
    ///
    /// Kept because a dead anchor is answered from the document itself rather than from disk,
    /// and the menu opens long after the check that knew them has finished.
    /// </summary>
    private IReadOnlyList<string> _lastAnchors = [];

    /// <summary>The View menu's wording when this document has no blocked pictures, or is not being asked.</summary>
    private const string BlockedImagesMenuLabel = "Show Blocked Images";

    /// <summary>
    /// How many blocked pictures each open document has, so the menu can say so without
    /// re-checking.
    ///
    /// Per document rather than one number, because the menu is global and the count is not: a
    /// single figure would go stale the moment a tab was switched, and it would be wrong in the
    /// most visible way possible - showing the previous document's answer about this one. Every
    /// check fills this in for whichever document it ran on, and the label is worked out from
    /// whichever is active when anything moves.
    /// </summary>
    private readonly Dictionary<Guid, int> _blockedImageCounts = [];

    /// <summary>
    /// Which screen-clip wait is the current one. Bumped when a new clip starts, so an earlier
    /// wait can see it has been retired and stand down.
    ///
    /// A counter rather than a CancellationTokenSource: it is only ever a flag, and a disposable
    /// field would make this class owe a Dispose it has no other reason to have.
    /// </summary>
    private int _screenClipGeneration;

    // Partial properties rather than annotated fields: the generated WinRT marshalling is
    // correct for XAML binding, and it is the form the toolkit now expects. Partial
    // properties cannot carry initializers, so defaults are set in the constructor.

    // Save All is deliberately absent from this list: whether any tab is dirty is
    // HasDirtyTabs's question, and it is recomputed beside HasDocument on every change.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadFromDiskCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseTabCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseOtherTabsCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseAllTabsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevealInFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyPathCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportHtmlCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyAsRichTextCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatDocumentCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatAllDocumentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyMarkdownCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyColorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteAsTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConvertToTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableFromFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTable))]
    [NotifyPropertyChangedFor(nameof(CanCopyTableAtCaret))]
    [NotifyCanExecuteChangedFor(nameof(CopyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTableAsCsvCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFormatBrushCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenumberListCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleHeadingNumbersCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetHeadingNumbersCommand))]
    [NotifyPropertyChangedFor(nameof(CanFormat))]
    [NotifyPropertyChangedFor(nameof(CanCopyFormat))]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    [NotifyPropertyChangedFor(nameof(CanRedo))]
    [NotifyPropertyChangedFor(nameof(IsOutlineVisible))]
    [NotifyPropertyChangedFor(nameof(ShowsLandingPage))]
    [NotifyCanExecuteChangedFor(nameof(SetViewModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomInCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomResetCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomBothInCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomBothOutCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomBothResetCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleScrollSyncCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleReviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddCommentCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowStartScreenCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsStartupMessage))]
    public partial bool HasDocument { get; set; }
    /// <summary>
    /// True once startup has opened what it was going to open - a restored session, files
    /// named on the command line, the welcome document or a blank tab - or knows it will open
    /// nothing.
    ///
    /// False until then, so the landing page is held back from the first frame. Without it the
    /// landing page - the drop target and the recent files - showed for the moment before the
    /// session came back, then vanished under it. False is the property's own default rather
    /// than an initializer, so there is nothing for the generator to drop.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLandingPage))]
    [NotifyPropertyChangedFor(nameof(ShowsStartupMessage))]
    public partial bool IsStartupSettled { get; set; }

    /// <summary>
    /// The landing page: no document open, and none on its way. A launch that opens nothing
    /// shows it at once; one that is restoring a session never shows it at all.
    /// </summary>
    public bool ShowsLandingPage => !HasDocument && IsStartupSettled;

    /// <summary>
    /// Called once the settings are read. Settles startup at once when it will open nothing,
    /// so the landing page shows now; otherwise leaves it for <see cref="EndStartup"/>.
    /// </summary>
    /// <param name="filesNamed">Whether files were named on the command line.</param>
    public void BeginStartup(bool filesNamed)
    {
        AppSettings current = _settings.Current;

        bool opensSomething = filesNamed
            || WelcomeWasRequested
            || current.Startup != StartupBehavior.RestoreSession
            || current.DocumentsToRestore.Count > 0;

        if (!opensSomething)
        {
            IsStartupSettled = true;
            return;
        }

        _ = RevealStartupMessageAsync();
    }

    /// <summary>
    /// How long startup may take before it says what it is doing. A start that finishes inside
    /// this never shows the message, so a fast machine does not see it flicker.
    /// </summary>
    private static readonly TimeSpan StartupMessageDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>Lets the startup message show once startup has taken longer than <see cref="StartupMessageDelay"/>.</summary>
    private async Task RevealStartupMessageAsync()
    {
        await Task.Delay(StartupMessageDelay).ConfigureAwait(true);

        IsStartupSlow = true;

        // A bound on the message, so a shell that never says the document is up cannot leave
        // it over the document for good. Well past the second and a half startup takes.
        await Task.Delay(StartupMessageLimit).ConfigureAwait(true);

        FirstDocumentShown();
    }

    /// <summary>The longest the startup message stays up, whatever the shell says.</summary>
    private static readonly TimeSpan StartupMessageLimit = TimeSpan.FromSeconds(10);

    /// <summary>True once startup has run past <see cref="StartupMessageDelay"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStartupMessage))]
    public partial bool IsStartupSlow { get; set; }

    /// <summary>True once the first document is on screen - painted, not merely active.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStartupMessage))]
    public partial bool IsFirstDocumentShown { get; set; }

    /// <summary>The preview has painted its first document; the startup message can go.</summary>
    public void FirstDocumentShown() => IsFirstDocumentShown = true;

    /// <summary>
    /// "Opening your documents…", muted, in the middle of the window, while startup is still
    /// bringing the first document up and has taken long enough to be noticed. Until the
    /// preview has painted it - the document is active about a second before it is drawn, and
    /// taking the message down at activation left that second as a blank window. Never over the
    /// landing page: a startup whose documents all failed to open has nothing coming.
    /// </summary>
    public bool ShowsStartupMessage => IsStartupSlow && !IsFirstDocumentShown && !ShowsLandingPage;

    /// <summary>
    /// Startup has opened what it was going to, or given up; the landing page may show.
    ///
    /// Unless the workspace holds documents none of which is active yet. A restored document
    /// is open the moment it is read, but becomes the active one only once the preview shell
    /// is ready, about half a second later - and settling in that gap showed the landing page
    /// for exactly that half second. So it waits for the first active document instead
    /// (<see cref="UpdateActiveDocumentState"/>).
    /// </summary>
    public void EndStartup()
    {
        _newTabsOpenSideBySide = true;

        if (_workspace.HasDocuments && !HasDocument)
        {
            _settleWhenActive = true;
            return;
        }

        IsStartupSettled = true;
    }

    /// <summary>Startup ended with documents open but none active yet; see <see cref="EndStartup"/>.</summary>
    private bool _settleWhenActive;

    /// <summary>
    /// Whether a tab opened now switches the window to Side by Side; false until startup has
    /// opened what it was going to. The tabs startup brings back - the restored session, a file
    /// named on the command line, the welcome document, the startup preference's blank tab -
    /// come up in the view the user left the app in, or that saved mode would never be seen.
    /// See <see cref="OnWorkspaceChanged"/>.
    /// </summary>
    private bool _newTabsOpenSideBySide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadFromDiskCommand))]
    public partial bool IsDirty { get; set; }

    /// <summary>
    /// Whether the tab in front of the user is marked read-only.
    ///
    /// Mirrored onto the view model rather than reached through <c>ActiveTab</c> in each
    /// binding, because x:Bind only re-evaluates when something raises a change for the value
    /// it was given - a path through a property of a property would leave Cut, Paste and Format
    /// wearing whatever they had when the tab was selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAlterText))]
    [NotifyPropertyChangedFor(nameof(CanFormat))]
    [NotifyCanExecuteChangedFor(nameof(ApplyColorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteAsTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConvertToTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableFromFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTable))]
    [NotifyCanExecuteChangedFor(nameof(PasteFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFormatBrushCommand))]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    [NotifyPropertyChangedFor(nameof(CanRedo))]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleReadOnlyCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatDocumentCommand))]
    [NotifyCanExecuteChangedFor(nameof(NumberHeadingsCommand))]
    [NotifyPropertyChangedFor(nameof(CanSetDiagramLayout))]
    [NotifyCanExecuteChangedFor(nameof(SetDiagramLayoutCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveHeadingNumbersCommand))]
    public partial bool ActiveTabIsReadOnly { get; set; }

    /// <summary>
    /// Whether the active tab carries the mark, which is what the menu's tick shows.
    ///
    /// Separate from <see cref="ActiveTabIsReadOnly"/>, which also answers false for a marked
    /// document whose file has been deleted - saving is how that file comes back, so the mark
    /// stands down there. The tick still has to show where the user put it.
    /// </summary>
    [ObservableProperty]
    public partial bool ActiveTabIsLocked { get; set; }

    /// <summary>
    /// Whether the active tab is pinned, which is what the tab menu's tick shows.
    ///
    /// Unlike <see cref="ActiveTabIsLocked"/> there is no second, narrower answer to keep it
    /// apart from: a pin means one thing and never stands itself down.
    /// </summary>
    [ObservableProperty]
    public partial bool ActiveTabIsPinned { get; set; }

    /// <summary>
    /// Whether any open tab holds unsaved work, which is the whole of Save All's answer: it
    /// writes every dirty document, so which tab is being looked at has nothing to do with it.
    ///
    /// A flag recomputed on each workspace change rather than a walk of the document list on
    /// demand, because CanExecute is asked far more often than the answer moves.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveAllCommand))]
    public partial bool HasDirtyTabs { get; set; }

    /// <summary>
    /// Whether more than one document is open, which is what decides whether the strip's
    /// document list button is shown at all. With one tab - or none - the list can only name
    /// the tab already in front of you, and the button is a control that leads nowhere.
    ///
    /// Every tab counts, an untitled one included: a blank new document is still somewhere the
    /// list can take you, and it is already what the menu itself lists.
    /// </summary>
    [ObservableProperty]
    public partial bool HasMultipleTabs { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    public partial string DocumentName { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReloadFromDiskCommand))]
    [NotifyCanExecuteChangedFor(nameof(RevealInFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyPathCommand))]

    // Pinning is refused for a document with no path, and this is the property that answers
    // that - so the command is re-asked from here rather than from a neighbour that happens to
    // be assigned in the same pass.
    [NotifyCanExecuteChangedFor(nameof(ToggleTabPinCommand))]
    public partial string DocumentPath { get; set; }

    /// <summary>
    /// Where the active document stands with the file behind it.
    ///
    /// Held here so Reload from Disk can tell its three cases apart: nothing to reload
    /// (in sync), something worth reloading (changed), and nothing left to reload from
    /// (missing). The tab strip reads the same state from its own document snapshot.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReloadFromDiskCommand))]
    public partial ExternalState ActiveExternalState { get; set; }

    /// <summary>
    /// Whether the clipboard holds text right now, which is all New from Clipboard can act on.
    ///
    /// Pushed in by the shell rather than read on demand: CanExecute is asked on every menu
    /// open and every command notification, and opening the clipboard that often is both slow
    /// and rude to whatever else is using it. See <see cref="RefreshClipboardState"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewFromClipboardCommand))]
    public partial bool ClipboardHasText { get; set; }

    /// <summary>
    /// Whether the clipboard is carrying a picture, so the source pane's menu can offer to paste
    /// one. Refreshed alongside <see cref="ClipboardHasText"/> and by format only, for the same
    /// reason.
    /// </summary>
    [ObservableProperty]
    public partial bool ClipboardHasImage { get; set; }

    /// <summary>
    /// Whether Windows has a handler for screen clipping, which decides whether the menu item
    /// appears at all.
    ///
    /// Asked once when the shell comes up - it is a package query and the answer cannot change
    /// while the app runs - and observable only so the menu can be built before the answer
    /// arrives rather than waiting on it.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScreenClipCommand))]
    public partial bool ScreenClipAvailable { get; set; }

    /// <summary>The selected tab. TabView binds this two-way.</summary>
    ///
    /// Close Tabs to the Right is answered from where this one sits in the strip rather than
    /// from how many tabs there are, so it has to be re-asked whenever the selection moves and
    /// not only when the count does - the last tab can gain a right-hand neighbour without the
    /// count changing, by being dragged.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseTabsToTheRightCommand))]

    // Close Other Tabs counts the unpinned tabs that are not this one, so moving the selection
    // moves its answer too - on a strip of two where one is pinned, it depends entirely on which
    // of them is in front.
    [NotifyCanExecuteChangedFor(nameof(CloseOtherTabsCommand))]
    public partial DocumentTabViewModel? ActiveTab { get; set; }

    /// <summary>
    /// Only the active tab shows a close button, so the flag has to move with the selection.
    /// Generated by the toolkit and called on every change to <see cref="ActiveTab"/>.
    /// </summary>
    partial void OnActiveTabChanged(DocumentTabViewModel? oldValue, DocumentTabViewModel? newValue)
    {
        // The brush was armed over the text of the tab being left.
        IsFormatBrushArmed = false;

        if (oldValue is not null)
        {
            oldValue.IsActive = false;
        }

        if (newValue is not null)
        {
            newValue.IsActive = true;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSourceView))]
    [NotifyPropertyChangedFor(nameof(IsPreviewView))]
    [NotifyPropertyChangedFor(nameof(IsSplitView))]
    [NotifyPropertyChangedFor(nameof(CanToggleSourceSplit))]
    [NotifyPropertyChangedFor(nameof(CanGoToReference))]
    [NotifyPropertyChangedFor(nameof(CanFormat))]
    [NotifyPropertyChangedFor(nameof(CanCopyFormat))]
    [NotifyCanExecuteChangedFor(nameof(ApplyMarkdownCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyColorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteAsTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConvertToTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableFromFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTable))]
    [NotifyPropertyChangedFor(nameof(CanCopyTableAtCaret))]
    [NotifyCanExecuteChangedFor(nameof(CopyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveTableAsCsvCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFormatBrushCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenumberListCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBookmarkCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleScrollSyncCommand))]
    public partial ViewMode ViewMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemTheme))]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    [NotifyPropertyChangedFor(nameof(IsDarkTheme))]
    public partial AppTheme Theme { get; set; }

    [ObservableProperty]
    public partial bool ScrollSyncEnabled { get; set; }

    [ObservableProperty]
    public partial bool WordWrapEnabled { get; set; }

    [ObservableProperty]
    public partial bool LineNumbersEnabled { get; set; }

    [ObservableProperty]
    public partial bool ShowWhitespaceEnabled { get; set; }

    [ObservableProperty]
    public partial bool ShowWrapGlyphEnabled { get; set; }

    [ObservableProperty]
    public partial bool DiagnosticsEnabled { get; set; }

    [ObservableProperty]
    public partial bool BlockedImagesEnabled { get; set; }

    /// <summary>
    /// The View menu's wording for the blocked-image switch, carrying this document's count.
    ///
    /// The ruler ticks say where they are; this says whether there are any at all, which is the
    /// question you cannot answer by looking at one screenful. A document with none reads exactly
    /// as it did before, because "(0)" would be a different claim from silence - it would say the
    /// rule had looked and found nothing, which is only true when the rule is switched on.
    /// </summary>
    [ObservableProperty]
    public partial string BlockedImagesMenuText { get; set; } = BlockedImagesMenuLabel;

    [ObservableProperty]
    public partial bool SpellCheckEnabled { get; set; }

    /// <summary>
    /// How the document on screen is being numbered - which item the View menu's Heading
    /// Numbers submenu has checked.
    ///
    /// The effective answer for this one document rather than the preference, so a tab whose
    /// numbers have been switched off shows Off checked while the preference stays on. Moved
    /// by <see cref="UpdateActiveDocumentState"/> as tabs are switched, because the menu is
    /// global and this is not.
    ///
    /// A level rather than a yes or no, because the submenu has four rows and a bool could
    /// only tell three of them apart. See <see cref="_numberingOverrides"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHeadingNumbersOff))]
    [NotifyPropertyChangedFor(nameof(IsHeadingNumbersFromHeading1))]
    [NotifyPropertyChangedFor(nameof(IsHeadingNumbersFromHeading2))]
    [NotifyPropertyChangedFor(nameof(IsHeadingNumbersFromHeading3))]
    public partial HeadingNumbering ActiveHeadingNumbering { get; set; }

    // One property per row of the submenu, as the Theme submenu above it does, because
    // x:Bind takes a bool and the alternative is a converter that has to be told which
    // member it is comparing against in markup.
    public bool IsHeadingNumbersOff => ActiveHeadingNumbering == HeadingNumbering.Off;

    public bool IsHeadingNumbersFromHeading1 => ActiveHeadingNumbering == HeadingNumbering.FromHeading1;

    public bool IsHeadingNumbersFromHeading2 => ActiveHeadingNumbering == HeadingNumbering.FromHeading2;

    public bool IsHeadingNumbersFromHeading3 => ActiveHeadingNumbering == HeadingNumbering.FromHeading3;

    // What the formatting toolbar shows. Each of these says what its button would *do*
    // rather than what the text *is* -- see MarkdownMarkState for why the distinction
    // matters. They are pushed from the shell as the caret moves.

    [ObservableProperty]
    public partial bool IsBoldActive { get; set; }

    [ObservableProperty]
    public partial bool IsItalicActive { get; set; }

    [ObservableProperty]
    public partial bool IsStrikethroughActive { get; set; }

    [ObservableProperty]
    public partial bool IsInlineCodeActive { get; set; }

    [ObservableProperty]
    public partial bool IsBulletListActive { get; set; }

    [ObservableProperty]
    public partial bool IsNumberedListActive { get; set; }

    [ObservableProperty]
    public partial bool IsTaskListActive { get; set; }

    [ObservableProperty]
    public partial bool IsBlockquoteActive { get; set; }

    /// <summary>
    /// The heading dropdown's caption: the level the selection already is, or the plain
    /// word when it is not a heading or the lines disagree.
    /// </summary>
    [ObservableProperty]
    public partial string HeadingLabel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    public partial int ActiveZoomPercent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    public partial EditorPane ActivePane { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    /// <summary>
    /// The long form of <see cref="StatusText"/>, shown as a tooltip on it, or empty.
    ///
    /// Deliberately general rather than tied to any one message: the status bar has room for
    /// a sentence and no more, and this is where a message puts what would not fit. Cleared
    /// automatically whenever <see cref="StatusText"/> is replaced, so a stale detail cannot
    /// end up explaining a message it has nothing to do with.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusDetail))]
    public partial string StatusDetail { get; set; }

    public bool HasStatusDetail => !string.IsNullOrEmpty(StatusDetail);

    /// <summary>
    /// The glyph in front of the status message, or empty for the ordinary messages that have
    /// none.
    ///
    /// It outlives the highlight on purpose. If the icon went at the same moment the pill did,
    /// the text would slide left by the width of the icon while the user was reading it, for
    /// no reason they could see - a worse interruption than the one the highlight was for. It
    /// goes when the message itself is replaced, and by then the text has changed anyway, so
    /// nothing appears to move.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusIcon))]
    public partial string StatusIconGlyph { get; set; }

    public bool HasStatusIcon => !string.IsNullOrEmpty(StatusIconGlyph);

    /// <summary>
    /// Whether the status message is currently wearing its highlight.
    ///
    /// For the messages that report something the user did not ask for and gets told about
    /// only once. Plain caption text in the corner of the window is not enough for those -
    /// it has to survive being walked away from and still be noticed on the way back.
    /// </summary>
    [ObservableProperty]
    public partial bool IsStatusHighlighted { get; set; }

    [ObservableProperty]
    public partial int WordCount { get; set; }

    [ObservableProperty]
    public partial int CharacterCount { get; set; }

    [ObservableProperty]
    public partial int CursorLine { get; set; }

    [ObservableProperty]
    public partial int CursorColumn { get; set; }

    /// <summary>True while a file is being dragged over the window, so the view can react.</summary>
    [ObservableProperty]
    public partial bool IsDragOver { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>Reload a document automatically when its file changes and it holds no edits.</summary>
    [ObservableProperty]
    public partial bool ReloadOnExternalChangeEnabled { get; set; }

    /// <summary>
    /// What the change banner is showing.
    ///
    /// Only ever describes the active tab. Documents waiting behind it keep their tab markers
    /// and are counted in the status bar; each gets the banner as it is opened, which is what
    /// stops a branch switch from producing a queue of prompts.
    ///
    /// Never null - it holds <see cref="ExternalChangeNotice.None"/> while the banner is shut,
    /// so no binding in the markup walks through a null.
    /// </summary>
    [ObservableProperty]
    public partial ExternalChangeNotice ExternalNotice { get; set; }

    /// <summary>Whether the change banner is open. Separate from the notice it is showing.</summary>
    [ObservableProperty]
    public partial bool HasExternalNotice { get; set; }

    /// <summary>
    /// "3 other files changed on disk", or empty. Stands in the status bar for the tabs whose
    /// files changed while the user was looking at a different one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExternalPending))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateReminder))]
    public partial string ExternalPendingSummary { get; set; }

    public bool HasExternalPending => !string.IsNullOrEmpty(ExternalPendingSummary);

    /// <summary>
    /// The update reminder's text while it is standing, or empty.
    ///
    /// Set once when the reminder comes due and cleared when it is acted on, so it is a piece
    /// of standing state rather than a message - <see cref="StatusText"/> is overwritten by
    /// whatever the reader did a moment ago, and this must not be.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpdateReminder))]
    public partial string UpdateReminderText { get; set; }

    /// <summary>
    /// Whether the reminder has the status bar's middle to itself.
    ///
    /// The changed-on-disk summary shares that slot and outranks it, for the same reason the
    /// change banner outranks everything else: one is about the reader's own documents and the
    /// other is about the app. Suppressed rather than dropped - the reminder is still standing
    /// and reappears once those tabs have been visited.
    /// </summary>
    public bool ShowUpdateReminder => !string.IsNullOrEmpty(UpdateReminderText) && !HasExternalPending;

    /// <summary>
    /// Documents whose files changed underneath them, in the order the changes arrived.
    ///
    /// A list rather than a set: the banner's "1 of 4" counts a position in it, and that
    /// position should not jump around as tabs are visited.
    /// </summary>
    private readonly List<Guid> _pendingExternal = [];

    /// <summary>
    /// Tabs the user has waved away with the banner's close button.
    ///
    /// Kept apart from <see cref="_pendingExternal"/> so that dismissing is not the same as
    /// resolving: the tab marker stays, and the banner comes back the next time the tab is
    /// activated. Nothing is lost by clicking ✕.
    /// </summary>
    private readonly HashSet<Guid> _dismissedExternal = [];

    /// <summary>
    /// Documents whose files were reloaded without asking, and who have not been told yet.
    ///
    /// A clean buffer whose file changes is replaced in silence - which is the right thing to
    /// do, and the reason it needs saying afterwards. The user finds out when they arrive at
    /// the document: either it is the one already in front of them, or they switch to it. An
    /// id leaves this set the moment it is announced, so one reload is announced exactly once
    /// however they get there.
    ///
    /// Session state, not document state. Restarting reads every file fresh, so a reload
    /// remembered from last Tuesday would describe nothing.
    /// </summary>
    private readonly HashSet<Guid> _unannouncedReloads = [];

    /// <summary>How long the status highlight stays up once the user is there to see it.</summary>
    private static readonly TimeSpan StatusHighlightDuration = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Whether the window has the user's attention, as reported by the window itself.
    ///
    /// Assumed true until told otherwise: announcing a message nobody was there for is a much
    /// smaller failure than holding one forever because the first notification never arrived.
    /// </summary>
    private bool _windowIsActive = true;

    private CancellationTokenSource? _highlightExpiry;
    private DateTimeOffset _highlightResumedUtc;
    private TimeSpan _highlightRemaining;

    public MainViewModel(
        IWorkspaceService workspace,
        ISettingsService settings,
        IRecentFilesService recent,
        IMarkdownRenderer renderer,
        IFileDialogService fileDialogs,
        IDialogService dialogs,
        IThemeService theme,
        ThemeLibrary colorThemes,
        ColorThemeWatcher colorThemeWatcher,
        IUiDispatcher ui,
        HtmlExportJob htmlJob,
        WordExportJob wordJob,
        PdfExportJob pdfJob,
        ExportRenderHost exportRenderHost,
        RenderedHtmlPackager packager,
        IExportDialogService exportDialogs,
        IFolioDialogService folioDialogs,
        FolioWriter folioWriter,
        FolioPageJob folioPageJob,
        FolioShrinker folioShrinker,
        FolioFetcher folioFetcher,
        IPrintDialogService printDialogs,
        IMarkdownFormatter formatter,
        IMarkdownEditor editor,
        IMarkdownAnalyzer analyzer,
        ISpellingAnalyzer spelling,
        UserDictionaryService dictionary,
        ISnippetCatalog snippets,
        IFormatDialogService formatDialogs,
        IPreferencesDialogService preferencesDialogs,
        ICheatsheetService cheatsheet,
        IDiagramWindowService diagramWindows,
        IImageWindowService imageWindows,
        IFindAllWindowService findAll,
        IExportReportService exportReports,
        IWelcomeDocumentService welcome,
        IUpdateReminderService updates,
        IDocumentAssetStore assets,
        IPastedImageTracker pastedImages,
        IDocumentLocks locks,
        IDocumentPins pins,
        IBookmarks bookmarks,
        IBookmarksWindowService bookmarksWindow,
        FolderPanelViewModel folderPanel,
        GitStatusService git,
        IRecycleBin recycleBin,
        IAppPaths paths,
        ILogger<MainViewModel> logger)
    {
        _workspace = workspace;
        _settings = settings;
        _recent = recent;
        _renderer = renderer;
        _fileDialogs = fileDialogs;
        _dialogs = dialogs;
        _themeService = theme;
        _colorThemes = colorThemes;
        _colorThemeWatcher = colorThemeWatcher;
        _ui = ui;
        _htmlJob = htmlJob;
        _wordJob = wordJob;
        _pdfJob = pdfJob;
        _exportRenderHost = exportRenderHost;
        _packager = packager;
        _exportDialogs = exportDialogs;
        _folioDialogs = folioDialogs;
        _folioWriter = folioWriter;
        _folioPageJob = folioPageJob;
        _folioShrinker = folioShrinker;
        _folioFetcher = folioFetcher;
        _printDialogs = printDialogs;
        _formatter = formatter;
        _editor = editor;
        _analyzer = analyzer;
        _spelling = spelling;
        _dictionary = dictionary;
        _snippets = snippets;
        _formatDialogs = formatDialogs;
        _preferencesDialogs = preferencesDialogs;
        _cheatsheet = cheatsheet;
        _diagramWindows = diagramWindows;
        _imageWindows = imageWindows;
        _findAll = findAll;
        _exportReports = exportReports;
        _welcome = welcome;
        _updates = updates;
        _assets = assets;
        _pastedImages = pastedImages;
        _locks = locks;
        _pins = pins;
        _bookmarks = bookmarks;
        _bookmarksWindow = bookmarksWindow;
        FolderPanel = folderPanel;
        _git = git;
        _recycleBin = recycleBin;
        _paths = paths;
        _logger = logger;

        DocumentName = string.Empty;
        DocumentPath = string.Empty;

        // Starts true, and the shell corrects it the moment the window is first activated.
        // The optimistic default is the safe one: an offered command that reports an empty
        // clipboard is a smaller failure than a grayed-out one that would have worked.
        ClipboardHasText = true;

        ExternalNotice = ExternalChangeNotice.None;
        ExternalPendingSummary = string.Empty;
        UpdateReminderText = string.Empty;
        StatusText = "Ready";
        StatusDetail = string.Empty;
        StatusIconGlyph = string.Empty;
        StatusActionLabel = string.Empty;
        GitStatusText = string.Empty;
        HeadingLabel = "Heading";
        ViewMode = ViewMode.SideBySide;
        Theme = AppTheme.System;
        ScrollSyncEnabled = true;
        WordWrapEnabled = true;
        LineNumbersEnabled = true;
        ActiveZoomPercent = ZoomLevel.Default;

        // Where the keyboard goes until the user has been somewhere themselves. Every focus
        // restore asks this - the startup one included - and the source pane is the only
        // answer that puts a caret on screen: the preview is a focusable article with no
        // caret in it, so starting there looks exactly like focus having gone nowhere, and
        // stays that way, because nothing moves this until the editor is clicked in.
        //
        // Only decides anything side by side. With one pane showing, the shell overrides it
        // with the pane that is actually there - see focusPane in app.js - so the welcome
        // document still opens in the preview it asks for.
        ActivePane = EditorPane.Source;
        CursorLine = 1;
        CursorColumn = 1;

        _workspace.Changed += OnWorkspaceChanged;
        _recent.Changed += OnRecentFilesChanged;
        _themeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _cheatsheet.VisibilityChanged += (_, visible) => IsCheatsheetVisible = visible;
        _diagramWindows.OpenCountChanged += (_, count) => OpenDiagramWindowCount = count;
        _findAll.MatchActivated += OnFindMatchActivated;
        _findAll.ReplaceAllRequested += OnReplaceAllRequested;
        FolderPanel.PropertyChanged += OnFolderPanelChanged;
        _git.Changed += OnGitChanged;
        _settings.SettingsChanged += (_, s) => _git.SetEnabled(s.ShowGitStatus);

        Tabs.CollectionChanged += OnTabsCollectionChanged;
    }

    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];

    public ObservableCollection<RecentFileViewModel> RecentFiles { get; } = [];

    public bool HasRecentFiles => RecentFiles.Count > 0;

    public string WindowTitle =>
        HasDocument ? $"{(IsDirty ? "* " : string.Empty)}{DocumentName} - Marqora" : "Marqora";

    public bool IsSourceView => ViewMode == ViewMode.Source;

    public bool IsPreviewView => ViewMode == ViewMode.Preview;

    public bool IsSplitView => ViewMode == ViewMode.SideBySide;

    /// <summary>
    /// Whether the markdown commands apply right now: a document is open and the source
    /// pane is on screen to apply them to.
    ///
    /// Split view counts. What matters is that the pane is visible, not that it holds
    /// focus — clicking into the preview to scroll must not disable the toolbar, or it
    /// would flicker every time the user moved between panes.
    /// </summary>
    /// <remarks>
    /// The outline is the third condition for the same reason Preview view is the second:
    /// there is no caret the user can see to apply a format to. Bolding whatever the caret
    /// last sat on, in a pane they are not looking at, is the kind of silent edit the rest
    /// of this app exists to prevent - so the Format menu and the format bar gray out while
    /// the keyboard is in the panel.
    /// </remarks>
    public bool CanFormat => HasDocument
        && ViewMode is not ViewMode.Preview
        && !OutlineHasFocus
        && !FolderPanelHasFocus
        && !ActiveTabIsReadOnly;

    /// <summary>
    /// <see cref="CanFormat"/> without the focus terms, for an edit started from a side panel
    /// (P11): Insert Link in Source is picked with the keyboard in the folder panel, and writes at
    /// the caret the editor kept.
    /// </summary>
    public bool CanWriteFromChrome => HasDocument
        && ViewMode is not ViewMode.Preview
        && !ActiveTabIsReadOnly;

    /// <summary>
    /// <see cref="CanFormat"/> without the read-only term, for the format painter's copy: it
    /// reads the colors at the caret and writes nothing, so a read-only document is one it can
    /// copy from, as Copy can. It still needs the source pane and a
    /// caret the user can see.
    /// </summary>
    public bool CanCopyFormat => HasDocument
        && ViewMode is not ViewMode.Preview
        && !OutlineHasFocus
        && !FolderPanelHasFocus;

    /// <summary>
    /// Whether the Edit menu's caret-scoped commands - Cut, Paste, Select All - can do
    /// anything meaningful.
    ///
    /// Copy is deliberately not gated on this: with the keyboard in the outline it copies
    /// the selected heading instead of graying out. Undo, Redo and the Find family are not
    /// either - they are document-scoped, or they deliberately take the user back to the
    /// text, which is not a surprise when they asked to search.
    /// </summary>
    public bool CanEditText => HasContent && !OutlineHasFocus && !FolderPanelHasFocus;

    /// <summary>
    /// Whether a command that <em>removes</em> text at the caret is worth offering.
    ///
    /// Cut and Paste, and deliberately not Select All, which shares every other condition with
    /// them. Selecting all of a read-only document is exactly what somebody reading one wants -
    /// it is how the text gets copied out - and folding read-only into
    /// <see cref="CanEditText"/> would have taken that away as a side effect of guarding Cut.
    /// </summary>
    public bool CanAlterText => CanEditText && !ActiveTabIsReadOnly;

    /// <summary>
    /// Whether Undo has anything to take back, for the toolbar button and its Edit-menu
    /// twin. Reported by the shell as the document changes, and gated on a document being
    /// open at all: closing the last tab disposes the model and its history with it, which
    /// leaves the shell with no caret to report from and would otherwise strand this true.
    ///
    /// Read-only too. The history survives marking a document read-only - unmarking it hands
    /// the history straight back - but Monaco will not undo in a read-only editor, so a lit
    /// button there would do nothing at all.
    /// </summary>
    public bool CanUndo => _shellCanUndo && HasDocument && !ActiveTabIsReadOnly;

    /// <summary>The same, for Redo. See <see cref="CanUndo"/>.</summary>
    public bool CanRedo => _shellCanRedo && HasDocument && !ActiveTabIsReadOnly;

    /// <summary>
    /// Whether Find All has anywhere to look: a document, or the folder panel's folder, which it
    /// can search with nothing open at all.
    /// </summary>
    public bool CanFindAll => HasContent || FolderPanel.HasRoot;

    /// <summary>
    /// Whether Replace is worth offering: the Find family's <see cref="HasContent"/>, and not on
    /// a read-only document, where the editor opens its find widget without the replace row.
    ///
    /// Replace All is deliberately not gated on this. It opens the Find All window across every
    /// open document, which leaves read-only ones alone by itself, so a read-only tab in front
    /// says nothing about whether the others can be changed.
    /// </summary>
    public bool CanReplace => HasContent && !ActiveTabIsReadOnly;

    public bool IsSystemTheme => Theme == AppTheme.System;

    public bool IsLightTheme => Theme == AppTheme.Light;

    public bool IsDarkTheme => Theme == AppTheme.Dark;

    /// <summary>
    /// The color theme every document is drawn and exported in. One for the whole app - see
    /// <see cref="AppSettings.ColorTheme"/>. Always a theme that exists: an id the settings file
    /// names but the catalog no longer has reads as Default.
    /// </summary>
    public string ColorThemeId
    {
        get => _colorThemeId;
        private set => SetProperty(ref _colorThemeId, value);
    }

    private string _colorThemeId = ThemeCatalog.DefaultId;

    /// <summary>Every color theme: Default first, then by name.</summary>
    public IReadOnlyList<ColorTheme> ColorThemes => _colorThemes.Current.Themes;

    /// <summary>
    /// The themes the user made. Wherever themes are listed to choose from, these come first and
    /// apart, or they are lost among the ones that ship.
    /// </summary>
    public IEnumerable<ColorTheme> UserColorThemes => _colorThemes.Current.UserThemes;

    /// <summary>The themes that ship, Default first.</summary>
    public IEnumerable<ColorTheme> BuiltInColorThemes => _colorThemes.Current.BuiltInThemes;

    /// <summary>True for a theme the user made, rather than one that ships.</summary>
    public bool IsUserColorTheme(string themeId) => _colorThemes.Current.IsUserTheme(themeId);

    /// <summary>
    /// The theme the user named for exports, or null for the same theme as the screen - and for
    /// one that is not there. See <see cref="AppSettings.ExportColorTheme"/>.
    /// </summary>
    public string? ExportColorThemeChoice => Existing(_settings.Current.ExportColorTheme);

    /// <summary>The theme exports are drawn in: the one named for them, or else the screen's.</summary>
    public string ExportColorThemeId => ChosenColorThemes.Export.Id;

    /// <summary>
    /// The id saved for the screen when there is no such theme, or null. It stays saved until
    /// another is picked, so a theme that comes back is in force again.
    /// </summary>
    public string? MissingColorThemeId => Missing(_settings.Current.ColorTheme);

    /// <summary>As <see cref="MissingColorThemeId"/>, for the export theme.</summary>
    public string? MissingExportColorThemeId => Missing(_settings.Current.ExportColorTheme);

    private ThemeChoice ChosenColorThemes =>
        ThemeChoice.Resolve(_colorThemes.Current, _settings.Current.ColorTheme, _settings.Current.ExportColorTheme);

    private string? Existing(string? themeId) => _colorThemes.Current.Contains(themeId) ? themeId : null;

    private string? Missing(string? themeId) =>
        string.IsNullOrEmpty(themeId) || _colorThemes.Current.Contains(themeId) ? null : themeId;

    public string ZoomLabel => $"{ActiveZoomPercent}%";

    /// <summary>Raised when the user chooses File, Exit.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised when the user chooses Help, About.</summary>
    public event EventHandler? AboutRequested;

    /// <summary>Raised when the user chooses Help, Support the Project.</summary>
    public event EventHandler? SupportRequested;

    /// <summary>
    /// A menu should be opened from the keyboard. Raised only for the shell's own
    /// forwarding, because MenuBarItem belongs to the window rather than to this class.
    /// </summary>
    public event EventHandler<string>? MenuRequested;

    // ------------------------------------------------------------------ startup

    /// <summary>Loads persisted state. Called once, before the preview host is attached.</summary>
    public async Task InitializeAsync()
    {
        await _settings.InitializeAsync().ConfigureAwait(true);
        await _recent.InitializeAsync().ConfigureAwait(true);
        await _recent.PruneMissingAsync().ConfigureAwait(true);

        // Reads the word list and starts watching it. Before any document is checked, so the
        // first pass already knows every word the user has accepted.
        await _dictionary.InitializeAsync().ConfigureAwait(true);

        // Subscribed after the first read, so the load itself does not trigger a re-check of
        // documents that have not been opened yet.
        _dictionary.Changed += OnDictionaryChanged;

        AppSettings current = _settings.Current;

        ViewMode = current.ViewMode;
        Theme = current.Theme;
        ColorThemeId = ChosenColorThemes.Screen.Id;
        _colorThemes.Changed += OnColorThemesChanged;
        _colorThemeWatcher.EnsureWatching();
        ScrollSyncEnabled = current.ScrollSyncEnabled;

        // A name the palette no longer has, or one typed into the settings file, falls back.
        LastTextColor = IsPaletteColor(ColorKind.Text, current.LastTextColor) ? current.LastTextColor : AppSettings.DefaultTextColor;
        LastFillColor = IsPaletteColor(ColorKind.Fill, current.LastFillColor) ? current.LastFillColor : AppSettings.DefaultFillColor;
        WordWrapEnabled = current.WordWrapEnabled;
        LineNumbersEnabled = current.ShowLineNumbers;
        ShowWhitespaceEnabled = current.ShowWhitespace;
        DiagnosticsEnabled = current.ShowDiagnostics;
        BlockedImagesEnabled = current.ShowBlockedImages;
        SpellCheckEnabled = current.SpellCheckEnabled;
        ShowWrapGlyphEnabled = current.ShowWrapGlyph;
        ReloadOnExternalChangeEnabled = current.ReloadOnExternalChange;
        ActiveZoomPercent = current.PreviewZoomPercent;

        // Assigned before ShowOutline so the first rebuild already knows the limit and the
        // panel does not list levels it is about to drop.
        OutlineMaxDepth = current.OutlineMaxDepth;
        _chosenOutlineWidth = Math.Max(AppSettings.MinimumOutlineWidth, current.OutlineWidth);
        OutlineWidth = _chosenOutlineWidth;
        ShowOutline = current.ShowOutline;

        RestoreFolderPanel(current);

        _themeService.Apply(current.Theme);

        RefreshRecentFiles();

        // Before the session is restored rather than after it. The welcome document may
        // already be among the tabs to reopen, and refreshing the file underneath a tab that
        // had just loaded the previous release's copy would either flash a reload past the
        // user or, with unsaved edits in it, stop to ask about a document they did not write.
        _welcomePath = await _welcome.PrepareAsync().ConfigureAwait(true);

        // The clock is started before the heartbeat that reads it, so a fresh install records
        // today rather than being found a month overdue by the first tick a minute from now.
        _updates.Start(DateTimeOffset.UtcNow);

        // Deliberately not awaited: it runs for the life of the session. See the heartbeat
        // itself for why this is a loop rather than a timer set for the interval.
        _ = RunUpdateReminderAsync();
    }

    /// <summary>
    /// Connects the WebView bridge. Everything the shell needs is pushed once it reports
    /// ready, so state set before the page loaded is not lost.
    /// </summary>
    public void AttachPreviewHost(IPreviewHost host, IDocumentRenderer renderer)
    {
        _host = host;
        _documentRenderer = renderer;

        // Before the page is up, so the host already knows the theme when it hands the page
        // every palette on ready - the first document is drawn in it rather than in Default.
        _ = host.SetColorThemeAsync(ColorThemeId);
        _ = host.SetExportColorThemeAsync(ExportColorThemeId);

        host.Ready += OnHostReady;
        host.FontsResolved += (_, _) => FontsResolved?.Invoke(this, EventArgs.Empty);
        host.EditorTextChanged += OnEditorTextChanged;
        host.ZoomChanged += OnHostZoomChanged;
        host.SplitterMoved += OnSplitterMoved;
        host.CommandInvoked += OnHostCommand;
        host.ImagePasteRequested += OnImagePasteRequested;
        host.ExternalLinkActivated += OnExternalLinkActivated;
        host.LocalLinkActivated += OnLocalLinkActivated;
        host.SelectionCopied += OnSelectionCopied;

        AttachReviewHost(host);
        AttachBookmarksHost(host);
        AttachSourceSplitHost(host);
    }

    /// <summary>
    /// Ctrl+V with a picture on the clipboard, forwarded by the shell.
    ///
    /// Falls through to the ordinary text paste when there turns out to be no image after all -
    /// the shell decides from what the browser tells it, and a clipboard that advertises a
    /// bitmap it cannot then produce is common enough to plan for.
    /// </summary>
    private async void OnImagePasteRequested(object? sender, EventArgs e)
    {
        try
        {
            await PasteFromClipboardAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Raised from an event the shell fired; nothing above this catches for it.
            _logger.LogError(ex, "Could not paste an image.");
        }
    }

    private async void OnHostReady(object? sender, EventArgs e)
    {
        try
        {
            // Asked here rather than in the constructor: it is an async package query, and the
            // menu item it gates is not reachable until there is a window anyway.
            ScreenClipAvailable = await ScreenClipLauncher.IsAvailableAsync().ConfigureAwait(true);


            await PushAllStateAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize the preview shell.");
        }
    }

    private async Task PushAllStateAsync()
    {
        if (_host is null)
        {
            return;
        }

        AppSettings current = _settings.Current;

        await _host.SetThemeAsync(_themeService.Effective).ConfigureAwait(true);
        await _host.SetViewModeAsync(ViewMode).ConfigureAwait(true);
        await _host.SetScrollSyncAsync(ScrollSyncEnabled).ConfigureAwait(true);
        await _host.SetOutlineTrackingAsync(ShowOutline).ConfigureAwait(true);
        await _host.SetWordWrapAsync(WordWrapEnabled).ConfigureAwait(true);
        await _host.SetLineNumbersAsync(LineNumbersEnabled).ConfigureAwait(true);
        await _host.SetShowWhitespaceAsync(ShowWhitespaceEnabled).ConfigureAwait(true);
        await _host.SetWrapGlyphAsync(ShowWrapGlyphEnabled).ConfigureAwait(true);
        await _host.ApplyPreferencesAsync(PreviewPreferences.FromSettings(current)).ConfigureAwait(true);
        await _host.SetSplitterPositionAsync(current.SplitterPosition).ConfigureAwait(true);
        await _host.SetZoomAsync(EditorPane.Source, new ZoomLevel(current.SourceZoomPercent)).ConfigureAwait(true);
        await _host.SetZoomAsync(EditorPane.Preview, new ZoomLevel(current.PreviewZoomPercent)).ConfigureAwait(true);

        // A shell that restarted after a crash has forgotten its tabs, and which documents it was
        // told not to take typing for, so what was sent is forgotten here too and each is told
        // again. See ForgetLostPage.
        ForgetLostPage();

        // Documents the page does not have yet need their tabs created: every one, after a
        // crash, and any opened before the host was attached.
        //
        // Not the ones already sent to this page. The restored session is opened before the
        // first page is ready, so its tabs wait in the host's queue and arrive just ahead of
        // this - and opening them all again here rendered every restored document a second
        // time, ran its spelling and link checks a second time, and redrew the front tab's
        // diagrams while the first drawing was still under way.
        foreach (MarkdownDocument document in _workspace.Documents)
        {
            if (_shellTabs.Contains(document.Id))
            {
                continue;
            }

            RenderedMarkdown rendered = await RenderAsync(document.Id, document.Text).ConfigureAwait(true);
            await OpenShellTabAsync(document.Id, document.Text, rendered).ConfigureAwait(true);
            await PublishChecksAsync(document.Id, document.Text, document.Path, rendered).ConfigureAwait(true);
            await ApplyEditorReadOnlyAsync(document).ConfigureAwait(true);
        }

        if (_workspace.Active is { } active)
        {
            await _host.ActivateTabAsync(active.Id, active.Path).ConfigureAwait(true);
            await PublishLinkTargetsAsync(active.Id, active.Path).ConfigureAwait(true);
        }

        await RestoreReviewAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Reopens the previous session. Called once, after the host is attached.
    ///
    /// Skipped entirely when the user has asked for something else at startup. The document
    /// list is still written on the way out either way, so switching the preference back
    /// picks the session up again rather than starting from an empty one.
    /// </summary>
    /// <summary>
    /// Reads the read-only marks, before anything is opened.
    ///
    /// Order matters and is the whole reason this is its own call: the workspace asks whether a
    /// path is marked as it opens each document, and a document opened before the marks are in
    /// memory would come up writable. That covers the restored session, a file named on the
    /// command line and the welcome document alike, so it has to run ahead of all three.
    ///
    /// Marks whose file has since been deleted are dropped as they are read, and saying so is
    /// the point: a guard that quietly stops guarding is worse than one that was never there.
    /// </summary>
    public async Task LoadDocumentMarksAsync()
    {
        await _locks.LoadAsync().ConfigureAwait(true);

        // Both before the session is restored, and that ordering is load-bearing for the pins in
        // a way it is not for the marks: a document opened before the pins are in memory comes up
        // unpinned, so it lands wherever it was appended rather than at the front of the strip,
        // and nothing afterwards would move it. The pins say nothing, because a lapsed pin is not
        // worth interrupting anybody for - see DocumentPinsService.
        await _pins.LoadAsync().ConfigureAwait(true);

        // Before the session too: a document's bookmarks are put back as its tab is made.
        await LoadBookmarksAsync().ConfigureAwait(true);

        if (_locks.DroppedOnLoad is var dropped and > 0)
        {
            // Highlighted for the same reason a silent reload is: it reports something that
            // happened without being asked for, and it is said once. A guard that has stopped
            // guarding is worth more than a line of caption text that fades on the first
            // keystroke.
            ShowReadOnlyStatus(dropped == 1
                ? "A read-only mark was dropped; its file is gone"
                : $"{dropped} read-only marks were dropped; their files are gone");
        }
    }

    public async Task RestoreSessionAsync()
    {
        AppSettings current = _settings.Current;

        if (current.Startup != StartupBehavior.RestoreSession)
        {
            return;
        }

        IReadOnlyList<string> paths = current.DocumentsToRestore;

        if (paths.Count == 0)
        {
            return;
        }

        await _workspace.RestoreAsync(paths, current.ActiveDocumentIndex).ConfigureAwait(true);
    }

    /// <summary>
    /// Whatever the startup preference asks for beyond the restored session, once the files
    /// named on the command line have been opened.
    ///
    /// Runs last so it cannot take the front tab from a file the user actually double-clicked,
    /// and does nothing at all on the default setting.
    /// </summary>
    public async Task ApplyStartupBehaviorAsync(bool openedFromCommandLine)
    {
        switch (_settings.Current.Startup)
        {
            case StartupBehavior.EmptyTab when !HasDocument:
                // Only when nothing else got there first. A command-line file is what the
                // user asked for, and a blank tab beside it would be clutter.
                _workspace.CreateUntitled();
                break;

            case StartupBehavior.WelcomeDocument when !openedFromCommandLine:
                await OpenWelcomeAtStartupAsync().ConfigureAwait(true);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Opens the welcome document as an ordinary file, for the startup preference.
    ///
    /// Deliberately not ShowWelcomeAsync: that refreshes the copy from the shipped master as
    /// it opens it, which is right once per release and wrong for a document somebody has
    /// chosen to see every day - it would throw away their edits on each launch.
    /// </summary>
    private async Task OpenWelcomeAtStartupAsync()
    {
        string path = _welcome.DocumentPath;

        // Already in front, because this release's introduction has just been shown or the
        // restored session had it open. Opening it twice would only make a duplicate tab.
        if (_workspace.Documents.Any(d =>
            string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            await _workspace.OpenAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A startup preference that cannot be honoured is not worth a dialog in front of
            // an app that has otherwise started perfectly well.
            _logger.LogWarning(ex, "Could not open the welcome document at startup.");
        }
    }

    /// <summary>
    /// True when this launch held Shift and is asking for the welcome document outright.
    /// The shell reads it to decide what opens last, which is what decides the active tab.
    /// </summary>
    public bool WelcomeWasRequested => _welcome.WasRequested;

    /// <summary>
    /// Opens the welcome document, on the first launch of each new release. Does nothing on
    /// every other launch. Called after the previous session has been restored, so it lands
    /// as the last tab and the one in front.
    /// </summary>
    /// <param name="takeFocus">
    /// Whether this document is what the user should be looking at. False when files were
    /// named on the command line: the document they double-clicked is what they asked for, so
    /// it opens afterwards and keeps both the focus and the view mode. The welcome document is
    /// still opened, in a tab beside it.
    ///
    /// A launch that held Shift overrides this. That is someone asking for the document in as
    /// many words, and an explicit request outranks a guess about which tab matters.
    /// </param>
    public async Task ShowWelcomeAsync(bool takeFocus)
    {
        if (_welcomePath is not { } path)
        {
            return;
        }

        takeFocus |= _welcome.WasRequested;

        // Once per install of a version, whether or not the tab could be opened. Retrying on
        // the next launch would mean a document that could not be read reappearing forever.
        _welcomePath = null;

        await OpenPathAsync(path).ConfigureAwait(true);

        if (takeFocus && _workspace.Active?.Path is { } opened
            && string.Equals(opened, path, StringComparison.OrdinalIgnoreCase))
        {
            // Preview only, because this document is written to be read rather than edited.
            // Deliberately not persisted: the view mode is the user's, and a choice the app
            // made on their behalf should not survive into their next session.
            await ApplyViewModeAsync(ViewMode.Preview, persist: false, takeFocus: false).ConfigureAwait(true);
        }
    }

    // ------------------------------------------------------------------ opening

    /// <summary>
    /// File, Open. One file takes the route it always has, unless it is a web page; several
    /// are sorted by name, so the first by name is the tab that ends active as it is for Open
    /// Folder, and then opened the way a drop of the same files would be.
    /// </summary>
    [RelayCommand]
    private async Task OpenAsync()
    {
        IReadOnlyList<string> paths = await _fileDialogs.PickOpenFilesAsync().ConfigureAwait(true);

        if (paths.Count == 1)
        {
            await OpenPickedAsync(paths[0]).ConfigureAwait(true);
        }
        else if (paths.Count > 1)
        {
            await OpenSeveralAsync(
                [.. paths.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)],
                picked: true).ConfigureAwait(true);
        }

        // On a cancelled picker too: nothing opened, but the menu that was walked to get
        // here still has the keyboard and will not give it back on its own.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// One file chosen in File, Open. A review page is resumed, as a drop resumes it, so a page
    /// picked alone and a page picked beside another document agree. Checked here rather than
    /// in <see cref="OpenPathAsync"/>, which the command line and Recent share: a page is
    /// resumed only when someone hands it over, and choosing it in the dialog is that.
    ///
    /// Any other web page is refused rather than opened as text. The dialog offers .html for
    /// Folios and review pages, and a page that is neither is not a document Marqora edits.
    /// </summary>
    private async Task OpenPickedAsync(string path)
    {
        if (LooksLikeReviewPage(path))
        {
            await ResumeReviewAsync(path).ConfigureAwait(true);
        }
        else if (LooksLikeLegacyReviewPage(path))
        {
            await ExplainLegacyReviewPageAsync(path).ConfigureAwait(true);
        }
        else if (IsHtml(path) && File.Exists(path) && !LooksLikeFolio(path))
        {
            await _dialogs.ShowMessageAsync(
                "Not a Marqora page",
                $"{Path.GetFileName(path)} is a web page, but not a Folio or a shared review. "
                + "Marqora opens markdown files: " + string.Join(", ", MarkdownFileTypes.Extensions))
                .ConfigureAwait(true);
        }
        else
        {
            await OpenPathAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task OpenRecentAsync(string? path) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : OpenPathAsync(path);

    /// <summary>
    /// Above this many files, opening a folder asks first. Each tab carries an editor model,
    /// so a large folder is a real cost rather than a cosmetic one.
    /// </summary>
    private const int ManyFilesThreshold = 25;

    /// <summary>
    /// Open All in Tabs: every markdown file directly inside a folder, each in its own tab.
    ///
    /// What File, Open Folder did before the folder panel; the panel's folder right-click
    /// offers it (WP-7), because Replace All and Format All work on open tabs.
    /// </summary>
    public async Task OpenFolderInTabsAsync(string folder)
    {
        await OpenFolderFilesAsync(folder).ConfigureAwait(true);

        // Every way out ends here, including the several that open nothing at all - an
        // unreadable folder, a folder with no markdown in it, a declined "open all of them".
        RestoreDocumentFocusAfterChrome();
    }

    private async Task OpenFolderFilesAsync(string folder)
    {
        IReadOnlyList<string> files;

        try
        {
            files = MarkdownFileTypes.EnumerateInFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read {Folder}.", folder);
            await _dialogs.ShowMessageAsync("Could not read folder", ex.Message).ConfigureAwait(true);
            return;
        }

        if (files.Count == 0)
        {
            await _dialogs.ShowMessageAsync(
                "No markdown files",
                $"{Path.GetFileName(folder)} contains no markdown files.\n\nMarqora looks for "
                + string.Join(", ", MarkdownFileTypes.FolderExtensions)
                + " directly inside the folder, not in subfolders.")
                .ConfigureAwait(true);
            return;
        }

        if (files.Count > ManyFilesThreshold)
        {
            ConfirmResult confirm = await _dialogs.ConfirmAsync(
                "Open every file?",
                $"{Path.GetFileName(folder)} contains {files.Count} markdown files. "
                + "Opening them all will create that many tabs.",
                primaryText: $"Open all {files.Count}").ConfigureAwait(true);

            if (confirm != ConfirmResult.Primary)
            {
                return;
            }
        }

        await OpenManyAsync(files, $"Opened {files.Count} files from {Path.GetFileName(folder)}")
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Opens a batch of files, keeping the first one active. Without that the last file
    /// opened would win, which is not what a folder full of documents should land on.
    /// </summary>
    /// <returns>The paths that could not be read, which the batch went on without.</returns>
    private async Task<IReadOnlyList<string>> OpenManyAsync(IReadOnlyList<string> paths, string status)
    {
        Guid firstId = Guid.Empty;
        List<string> skipped = [];

        try
        {
            IsBusy = true;

            foreach (string path in paths)
            {
                try
                {
                    MarkdownDocument document = await _workspace.OpenAsync(path).ConfigureAwait(true);

                    if (firstId == Guid.Empty)
                    {
                        firstId = document.Id;
                    }

                    await _recent.AddAsync(path).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // One unreadable file should not abandon the rest of the batch.
                    _logger.LogWarning(ex, "Skipped {Path} while opening a batch.", path);
                    skipped.Add(path);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (firstId != Guid.Empty)
        {
            _workspace.Activate(firstId);
        }

        StatusText = status;

        // Once for the batch, not once per file: the restore chains behind the activation
        // above, and the whole point of that activation is that the first file is the one
        // the keyboard should land in. See OpenPathAsync for why this is needed at all.
        RestoreDocumentFocusAfterChrome();

        return skipped;
    }

    /// <summary>
    /// Adds an empty in-memory document as a new tab, ready to be typed into.
    ///
    /// The restore is queued rather than awaited: creating the document raises the workspace
    /// changes that open and activate it, and RestoreDocumentFocus chains itself behind them,
    /// so the shell is told to focus the tab only once it has been given it. It belongs here
    /// rather than on the add button, because the same command is on the File menu and on
    /// Ctrl+N, and only one of those three surfaces used to hand the keyboard back.
    ///
    /// Like every new tab it opens in Side by Side (<see cref="OpenNewTabSideBySideAsync"/>),
    /// but switched here rather than left to the workspace queue, because this command owes
    /// the keyboard back and the switch is what places it: the active pane becomes the editor
    /// first, so coming from Preview the keyboard lands in the source rather than in a
    /// preview with nothing to read.
    /// </summary>
    [RelayCommand]
    private async Task NewTabAsync()
    {
        _workspace.CreateUntitled();
        StatusText = "New document";

        await ApplyViewModeAsync(ViewMode.SideBySide, persist: false, takeFocus: true).ConfigureAwait(true);
    }

    /// <summary>
    /// Opens the clipboard as a new document and puts the keyboard in it - whether or not
    /// there turned out to be anything to open. A command that decided to do nothing has
    /// still taken focus from the menu it was picked from, so it owes it back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanNewFromClipboard))]
    private async Task NewFromClipboardAsync()
    {
        await CreateFromClipboardAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Opens whatever text is on the clipboard as a new untitled document.
    ///
    /// The text is taken as it stands. Copying from a rendered page therefore gives its
    /// visible text rather than markdown; turning HTML back into markdown is a different
    /// feature and a heavier one.
    ///
    /// Nothing is created when there is nothing to paste. A blank tab would be indis-
    /// tinguishable from New document, which is not what was asked for, so the reason is
    /// reported instead - the command is gated on <see cref="ClipboardHasText"/>, but that
    /// is a snapshot, and the clipboard can empty between the menu opening and the click.
    /// </summary>
    private async Task CreateFromClipboardAsync()
    {
        string text;

        try
        {
            DataPackageView view = Clipboard.GetContent();

            if (!view.Contains(StandardDataFormats.Text))
            {
                StatusText = "The clipboard has no text to open";
                return;
            }

            text = await view.GetTextAsync();
        }
        catch (Exception ex)
        {
            // The clipboard is shared and can be held open by another process.
            _logger.LogWarning(ex, "Could not read the clipboard.");
            StatusText = "The clipboard could not be read";
            return;
        }

        if (string.IsNullOrEmpty(text))
        {
            StatusText = "The clipboard has no text to open";
            return;
        }

        _workspace.CreateUntitled(text);

        _logger.LogInformation("Created a document from {Length} characters of clipboard text.", text.Length);
        StatusText = "New document from clipboard";
    }

    private bool CanNewFromClipboard() => ClipboardHasText;

    /// <summary>
    /// Re-reads whether the clipboard holds text, for <see cref="ClipboardHasText"/>.
    ///
    /// Called when the window is activated and whenever Windows reports the clipboard has
    /// changed, which between them cover both ways it moves: copied elsewhere and switched
    /// back to, or copied from a pane of this window.
    ///
    /// Only the format list is asked for, never the text itself. Contains is a peek at the
    /// formats on offer; GetTextAsync would make whatever is holding the clipboard render its
    /// content, which is far too much work to do on every alt-tab.
    /// </summary>
    public void RefreshClipboardState() => _ui.Post(() =>
    {
        try
        {
            DataPackageView view = Clipboard.GetContent();

            ClipboardHasText = view.Contains(StandardDataFormats.Text);

            // Formats only, like the line above: asking what the image actually is would make
            // whichever app owns the clipboard render it, and this runs on every alt-tab.
            ClipboardHasImage = ClipboardImage.IsAvailable(view);
        }
        catch (Exception ex)
        {
            // Shared resource: another process can have it open, and a clipboard that cannot
            // be read is not a clipboard that is empty. Left as it was rather than guessed at.
            _logger.LogWarning(ex, "Could not check the clipboard for text.");
        }
    });

    /// <summary>
    /// Asks whether every open document's file is still on disk, for the one way of losing it
    /// the watchers cannot see: its folder moved or renamed. Called when the window comes back
    /// to the front and when a tab's menu opens. Never throws; a check that fails leaves every
    /// tab as it was.
    /// </summary>
    public async Task RecheckOpenFilesAsync()
    {
        try
        {
            await _workspace.RecheckFilesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not check whether the open documents are still on disk.");
        }
    }

    /// <summary>
    /// Whether a document's file is known to be gone. Asked of the workspace rather than of a
    /// tab, which hears of the change a dispatcher hop later: the tab menu asks the moment a
    /// recheck finishes.
    /// </summary>
    public bool IsMissingFromDisk(Guid documentId) =>
        _workspace.Find(documentId)?.External == ExternalState.Missing;

    /// <summary>
    /// Opens a file, reporting failures to the user rather than throwing. Called from the
    /// menu, the recent list, drag and drop, and the command line.
    /// </summary>
    public async Task OpenPathAsync(string path)
    {
        // Ahead of anything that asks what the extension is, because a Folio is an .html file
        // and the answer would be "not a markdown document". What it is is a bag of them.
        if (File.Exists(path) && LooksLikeFolio(path))
        {
            await UnpackFolioAsync(path).ConfigureAwait(true);

            return;
        }

        if (!File.Exists(path))
        {
            await _dialogs.ShowMessageAsync(
                "File not found",
                $"{path} is no longer there. It has been removed from the recent list.")
                .ConfigureAwait(true);

            await _recent.RemoveAsync(path).ConfigureAwait(true);

            // Nothing opened, but the gesture is over and the keyboard is still on whatever
            // made it. See the finally below.
            RestoreDocumentFocusAfterChrome();
            return;
        }

        try
        {
            IsBusy = true;

            MarkdownDocument document = await _workspace.OpenAsync(path).ConfigureAwait(true);
            await _recent.AddAsync(path).ConfigureAwait(true);

            StatusText = $"Opened {document.DisplayName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not open {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not open file", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;

            // Opening a document puts the keyboard in it, whichever surface asked. Nothing
            // else does it for them: a MenuBarItem takes focus back from its own flyout as
            // that flyout closes, so File, Open Recent used to leave the arrow keys walking
            // the menu bar rather than the text. A start page card and a drop keep focus in
            // the same way. Queued behind the workspace chain rather than sent now, so it
            // lands after the shell has been given the tab it is being asked to focus.
            RestoreDocumentFocusAfterChrome();
        }
    }

    /// <summary>
    /// Opens files named on the command line, whether they arrived with this launch or were
    /// redirected here by a later one.
    ///
    /// A single file takes the same route as the menu, so a file that has since been deleted
    /// still says so; a batch - which is what selecting several files in Explorer produces -
    /// is opened the way a drop is, skipping quietly over anything unreadable.
    /// </summary>
    public async Task OpenActivatedAsync(IReadOnlyList<string> paths)
    {
        // A folder named on the command line becomes the folder panel's root - so
        // "Marqora.exe ." in a terminal shows that folder - and the first folder is the one that
        // counts (P9, P22). Files beside it open as they always have.
        string? folder = paths.FirstOrDefault(Directory.Exists);
        List<string> files = [.. paths.Where(p => !Directory.Exists(p))];

        if (folder is not null)
        {
            await UseFolderAsRootAsync(folder).ConfigureAwait(true);
        }

        await (files.Count switch
        {
            0 => Task.CompletedTask,
            1 => OpenPathAsync(files[0]),
            _ => OpenManyAsync(files, $"Opened {files.Count} files"),
        }).ConfigureAwait(true);
    }

    /// <summary>
    /// Opens everything supported in a drop, each in its own tab. A dropped folder becomes the
    /// folder panel's root, as File, Open Folder makes one, so both gestures agree (P22).
    /// </summary>
    public Task OpenDroppedAsync(IReadOnlyList<string> paths)
    {
        IsDragOver = false;

        return OpenSeveralAsync(paths, picked: false);
    }

    /// <summary>
    /// What a drop and a several-file Open have in common: each path is sorted into what it
    /// is - a folder, a Folio, a review page, a document - and what is left is opened as one
    /// batch, asking first above <see cref="ManyFilesThreshold"/>.
    ///
    /// The two differ only in what they say. A drop skips an unreadable file quietly, while a
    /// picked one is named afterwards, because a person who chose each file by hand would
    /// otherwise be left looking for a tab that never opened.
    /// </summary>
    private async Task OpenSeveralAsync(IReadOnlyList<string> paths, bool picked)
    {
        List<string> supported = [];
        List<string> folders = [];
        string? legacyReview = null;

        foreach (string path in paths)
        {
            // A folder becomes the folder panel's root rather than a tab per file in it (P22).
            // One root at a time, so only the first counts; the files in the same drop still
            // open beside it.
            if (Directory.Exists(path))
            {
                folders.Add(path);
            }
            else if (LooksLikeFolio(path))
            {
                // A dropped Folio is unpacked rather than opened. It is the one .html the app
                // has anything to say about, and it is several documents rather than one.
                await UnpackFolioAsync(path).ConfigureAwait(true);

                return;
            }
            else if (LooksLikeReviewPage(path))
            {
                // A shared review page, dropped back in: the review is taken up again, on the
                // text the page holds. Like a Folio, it is the whole of what the drop meant.
                await ResumeReviewAsync(path).ConfigureAwait(true);

                return;
            }
            else if (LooksLikeLegacyReviewPage(path))
            {
                legacyReview ??= path;
            }
            else if (MarkdownFileTypes.IsSupported(path))
            {
                supported.Add(path);
            }
        }

        if (folders.Count > 0)
        {
            await UseFolderAsRootAsync(folders[0]).ConfigureAwait(true);

            if (folders.Count > 1)
            {
                StatusText = $"Opened the folder {FolderPanel.RootName}; only the first folder dropped is used";
            }

            if (supported.Count == 0 && legacyReview is null)
            {
                return;
            }
        }

        // Said after whatever else the drop opens, rather than instead of it.
        if (legacyReview is not null && supported.Count == 0)
        {
            await ExplainLegacyReviewPageAsync(legacyReview).ConfigureAwait(true);
            return;
        }

        if (supported.Count == 0)
        {
            StatusText = "Nothing there to open";
            await _dialogs.ShowMessageAsync(
                "Nothing to open",
                "Marqora opens markdown files: " + string.Join(", ", MarkdownFileTypes.Extensions)
                + (picked
                    ? string.Empty
                    : "\n\nA dropped folder opens in the folder panel."))
                .ConfigureAwait(true);
            return;
        }

        if (supported.Count > ManyFilesThreshold)
        {
            ConfirmResult confirm = await _dialogs.ConfirmAsync(
                "Open every file?",
                $"That {(picked ? "selection" : "drop")} contains {supported.Count} markdown files. "
                + "Opening them all will create that many tabs.",
                primaryText: $"Open all {supported.Count}").ConfigureAwait(true);

            if (confirm != ConfirmResult.Primary)
            {
                return;
            }
        }

        string status = supported.Count == 1
            ? $"Opened {Path.GetFileName(supported[0])}"
            : $"Opened {supported.Count} files";

        IReadOnlyList<string> skipped = await OpenManyAsync(supported, status).ConfigureAwait(true);

        if (picked && skipped.Count > 0)
        {
            StatusText = $"Opened {supported.Count - skipped.Count} of {supported.Count} files";

            // One message for the lot, after the batch, so a locked file does not stop the
            // rest opening while its dialog waits.
            await _dialogs.ShowMessageAsync(
                skipped.Count == 1 ? "Could not open a file" : $"Could not open {skipped.Count} files",
                "These could not be read, so they were not opened:\n\n"
                + string.Join("\n", skipped.Select(Path.GetFileName)))
                .ConfigureAwait(true);
        }

        if (legacyReview is not null)
        {
            await ExplainLegacyReviewPageAsync(legacyReview).ConfigureAwait(true);
        }
    }

    // ------------------------------------------------------------------- saving

    /// <summary>
    /// Throws away the buffer and takes what is on disk.
    ///
    /// The workspace already reloads by itself when a file changes underneath an unmodified
    /// document; this is the deliberate version, and the only route to it once the document
    /// is dirty - which is exactly when that automatic path stands back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReloadFromDisk))]
    private async Task ReloadFromDiskAsync()
    {
        await ReloadActiveFromDiskAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task ReloadActiveFromDiskAsync()
    {
        if (_workspace.Active is not { } document || document.Path is null)
        {
            return;
        }

        // Only worth asking when there is something to lose. Cancel is the default, so a
        // stray Enter on this dialog cannot discard an afternoon's work.
        if (document.IsDirty)
        {
            ConfirmResult answer = await _dialogs.ConfirmAsync(
                "Reload from disk",
                $"\"{document.DisplayName}\" has unsaved changes. Reloading replaces them with "
                    + "the version on disk, and they cannot be recovered.",
                "Discard changes and reload",
                destructivePrimary: true).ConfigureAwait(true);

            if (answer != ConfirmResult.Primary)
            {
                return;
            }
        }

        try
        {
            if (!await _workspace.ReloadAsync(document.Id).ConfigureAwait(true))
            {
                ShowReadOnlyStatus($"{ReadOnlyWord(document)} — {document.DisplayName} was not reloaded");
                return;
            }

            StatusText = $"Reloaded {document.DisplayName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not reload {Path} from disk.", document.Path);

            await _dialogs
                .ShowMessageAsync("Reload failed", $"{document.DisplayName} could not be read. {ex.Message}")
                .ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Whether there is anything to reload, and anywhere to reload it from.
    ///
    /// An untitled document has nothing on disk to go back to, and a missing one has nothing
    /// left there either - its buffer is all that survives, so offering to replace it with the
    /// file could only ever fail. What remains is the case the command exists for: a buffer
    /// that differs from the file, either because it was edited here or because the file was
    /// rewritten elsewhere. A clean document that is in sync would re-read identical text.
    /// </summary>
    private bool CanReloadFromDisk() =>
        HasDocument
        && !string.IsNullOrWhiteSpace(DocumentPath)
        && ActiveExternalState != ExternalState.Missing
        && (IsDirty || ActiveExternalState == ExternalState.Changed);

    /// <summary>
    /// Whether the active document can carry a mark at all.
    ///
    /// Only untitled documents cannot: there is no file yet for a mark to protect, and the mark
    /// is remembered by path. Everything else is offered, including a document that already has
    /// unsaved edits - taking the offer away there would be a blocking question in an app that
    /// does not ask them, and the edits survive the mark perfectly well.
    /// </summary>
    private bool CanToggleReadOnly() => HasDocument && !string.IsNullOrWhiteSpace(DocumentPath);

    /// <summary>
    /// Marks the active document read-only, or takes the mark off.
    ///
    /// Marking a document that has unsaved edits is allowed, and says so once. The alternative
    /// - refusing until the user saves or discards - would put a blocking question in the way of
    /// something they asked for plainly, in an app whose whole habit is to say so and carry on.
    /// The edits stay, the file stays untouched, and Save As is the way to keep both.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanToggleReadOnly))]
    private async Task ToggleReadOnlyAsync()
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        bool marking = !document.IsLocked;

        if (!await _workspace.SetLockedAsync(document.Id, marking).ConfigureAwait(true))
        {
            return;
        }

        if (!marking)
        {
            StatusText = $"{document.DisplayName} is no longer read-only";
            return;
        }

        // Marking a clean document is a plain confirmation of something that worked. Marking one
        // with unsaved edits in it is not: the user has just put those edits somewhere they
        // cannot be written from, which is worth the highlight even though they asked for it.
        if (document.IsDirty)
        {
            ShowReadOnlyStatus(
                $"{document.DisplayName} is read-only — unmark it or Save As to reach its unsaved edits");

            return;
        }

        StatusText = $"{document.DisplayName} is read-only";
    }

    /// <summary>
    /// A pin is remembered by path, so there has to be one. The same condition Read-Only takes,
    /// and for the same reason.
    /// </summary>
    private bool CanToggleTabPin() => HasDocument && !string.IsNullOrWhiteSpace(DocumentPath);

    /// <summary>
    /// Pins the active document to the left of the tab strip, or takes the pin off.
    ///
    /// Named for the tab rather than just "pin" because this view model already has a
    /// <c>TogglePinCommand</c>, which pins a file to the top of the recent list. Two unrelated
    /// things called pinning, and the one place they could be confused is here.
    ///
    /// Moves nothing itself. The workspace raises PinChanged, and the case handling it does the
    /// reposition - so the tab arrives at its new place already wearing the glyph, rather than
    /// sliding first and being relabeled a moment later.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanToggleTabPin))]
    private async Task ToggleTabPinAsync()
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        bool pinning = !document.IsPinned;

        if (!await _workspace.SetPinnedAsync(document.Id, pinning).ConfigureAwait(true))
        {
            return;
        }

        StatusText = pinning
            ? $"{document.DisplayName} is pinned to the left"
            : $"{document.DisplayName} is no longer pinned";
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_workspace.Active is { } document)
        {
            await SaveDocumentAsync(document.Id).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Writes one document, whether or not it is the one on screen.
    ///
    /// Addressed by id rather than read off the active document, because Save All comes
    /// through here too: switching tabs to write each one would be a lot of flicker for
    /// something asked for precisely so it could happen in one go.
    /// </summary>
    private async Task SaveDocumentAsync(Guid id)
    {
        if (_workspace.Find(id) is not { } document)
        {
            return;
        }

        // A document that has never been saved needs a location first.
        if (document.IsUntitled)
        {
            await SaveDocumentAsAsync(id).ConfigureAwait(true);
            return;
        }

        // Ahead of FormatBeforeSaveAsync, which would otherwise rewrite the buffer of a document
        // that is about to refuse to be written - leaving it reformatted, unsaved and unsaveable.
        //
        // This is the guard that counts, rather than CanSave: the accelerators call Execute
        // directly and ICommand.Execute does not consult CanExecute, so a grayed menu item says
        // nothing about what Ctrl+S will do.
        if (document.IsReadOnly)
        {
            ShowReadOnlyStatus($"{ReadOnlyWord(document)} — {document.DisplayName} was not saved");
            return;
        }

        await FormatBeforeSaveAsync(id).ConfigureAwait(true);

        // Re-read: formatting replaced the document's text.
        if (_workspace.Find(id) is not { } current)
        {
            return;
        }

        document = current;

        try
        {
            // Announced only on the workspace's say-so. It answers rather than throwing when it
            // declines to write, and "Saved notes.md" over a file nothing touched is the one
            // thing this whole feature must never do.
            if (await _workspace.SaveAsync(id).ConfigureAwait(true))
            {
                StatusText = $"Saved {document.DisplayName}";
            }
        }
        catch (DirectoryNotFoundException ex)
        {
            // The usual way here is a document whose file was deleted along with its folder,
            // where saving is the offered way back. Reporting a failure the user cannot act on
            // would leave them holding text with nowhere to put it, so ask for somewhere else.
            _logger.LogWarning(ex, "The folder holding {Path} is gone; falling back to Save As.", document.DisplayPath);

            await _dialogs.ShowMessageAsync(
                "That folder no longer exists",
                $"{document.DisplayName} cannot be written back because the folder it came from is gone. "
                    + "Choose somewhere else to save it.").ConfigureAwait(true);

            await SaveDocumentAsAsync(id).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not save {Path}.", document.DisplayPath);

            await _dialogs
                .ShowMessageAsync("Could not save", DescribeSaveFailure(document, ex))
                .ConfigureAwait(true);
        }
    }

    /// <summary>
    /// What the shell was last told about each document's editor, so it is only told again when
    /// the answer moves. Edited fires on every keystroke and the answer almost never changes.
    /// </summary>
    private readonly Dictionary<Guid, bool> _editorReadOnly = [];

    /// <summary>
    /// The documents the shell's current page has been sent a tab for, and which page that is.
    /// A tab sent to a page a crash has since lost is not on the page in front of us.
    /// </summary>
    private readonly HashSet<Guid> _shellTabs = [];

    private int _shellTabsPage;

    /// <summary>
    /// Drops what was sent to a page the shell no longer has. Everything sent to the current
    /// page is still there, including what waited in the host's queue for it to be ready.
    /// </summary>
    private void ForgetLostPage()
    {
        if (_host is null || _host.PageGeneration == _shellTabsPage)
        {
            return;
        }

        _shellTabsPage = _host.PageGeneration;
        _shellTabs.Clear();
        _editorReadOnly.Clear();
    }

    /// <summary>Creates the document's tab in the shell, and remembers that this page has it.</summary>
    private async Task OpenShellTabAsync(Guid documentId, string text, RenderedMarkdown rendered)
    {
        if (_host is null)
        {
            return;
        }

        ForgetLostPage();

        await _host.OpenTabAsync(documentId, text, rendered).ConfigureAwait(true);
        _shellTabs.Add(documentId);

        await RestoreBookmarksAsync(documentId, text).ConfigureAwait(true);
    }

    /// <summary>
    /// Tells the editor whether to take typing for this document.
    ///
    /// Sent on the same predicate the buffer enforces - <c>MarkdownDocument.IsReadOnly</c> - so
    /// the two cannot disagree about a keystroke. Monaco's readOnly switches off undo and redo
    /// along with typing, so a marked document holding unsaved edits has neither until the mark
    /// comes off; <c>IsReadOnly</c> says why that is the safer of the two answers.
    /// </summary>
    private async Task ApplyEditorReadOnlyAsync(MarkdownDocument document)
    {
        if (_host is null)
        {
            return;
        }

        bool wanted = document.IsReadOnly;

        if (_editorReadOnly.TryGetValue(document.Id, out bool sent) && sent == wanted)
        {
            return;
        }

        _editorReadOnly[document.Id] = wanted;

        await _host.SetReadOnlyAsync(document.Id, wanted).ConfigureAwait(true);
    }

    /// <summary>
    /// Whether this document is marked read-only, saying so once if it is.
    ///
    /// Called at the head of every command that would change text. The workspace refuses those
    /// changes too, but it refuses them silently and in one place, which is the wrong shape for
    /// telling somebody why the thing they just clicked did nothing - and a command that pushed
    /// its result into the editor and had only the buffer refuse it would leave the two holding
    /// different documents. So the commands ask first, and the workspace is what makes the
    /// promise true for anything that forgets to.
    ///
    /// <paramref name="what"/> names the command rather than scolding: the reader knows they
    /// marked it, and what they want to know is which of the things they just asked for did
    /// not happen.
    /// </summary>
    private bool RefuseIfReadOnly(Guid id, string what)
    {
        if (_workspace.Find(id) is not { IsReadOnly: true } document)
        {
            return false;
        }

        ShowReadOnlyStatus($"{ReadOnlyWord(document)} — {what} did nothing");
        return true;
    }

    /// <summary>
    /// The same question about whichever document is in front, for the commands that act on it
    /// rather than on a document they were handed.
    /// </summary>
    private bool RefuseActiveIfReadOnly(string what) =>
        _workspace.Active is { } active && RefuseIfReadOnly(active.Id, what);

    /// <summary>
    /// What to say about a save that did not happen.
    ///
    /// <see cref="UnauthorizedAccessException"/> arrives both for a file carrying the read-only
    /// attribute and for one the user has no permission to write, and the framework's message
    /// names neither - it reports the path and the word "denied" and leaves the reader to guess
    /// which. The attribute is the one of the two that the user can see and undo, so it is worth
    /// naming outright. Anything else keeps the original text, which is more use than a guess.
    /// </summary>
    private static string DescribeSaveFailure(MarkdownDocument document, Exception exception)
    {
        if (exception is UnauthorizedAccessException
            && document.Path is { } path
            && IsMarkedReadOnlyOnDisk(path))
        {
            return $"{document.DisplayName} is marked read-only on disk, so it cannot be written back. "
                + "Clear the read-only tick in the file's properties, or use Save As to write a copy "
                + "somewhere else.";
        }

        return exception.Message;
    }

    /// <summary>
    /// Whether the file carries the read-only attribute, asked only to describe a failure that
    /// has already happened. A file that cannot even be asked keeps the original message rather
    /// than trading one failure for another.
    /// </summary>
    private static bool IsMarkedReadOnlyOnDisk(string path)
    {
        try
        {
            return new FileInfo(path).IsReadOnly;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs the formatter before a save, when the user has asked for that.
    ///
    /// Always the whole document, never just a selection: the file being written is the whole
    /// file, and formatting only part of it on the way out would be a strange thing to do.
    /// </summary>
    private async Task FormatBeforeSaveAsync(Guid documentId)
    {
        if (!_settings.Current.Formatting.FormatOnSave)
        {
            return;
        }

        if (_workspace.Find(documentId) is not { } document)
        {
            return;
        }

        await ApplyFormatAsync(documentId, document.Text, null, announce: false).ConfigureAwait(true);
    }

    /// <summary>
    /// Whether Save has anything to write.
    ///
    /// A document that matches what is on disk does not, and writing it again would touch the
    /// file's timestamp for no gain - which the external-change watcher would then have to
    /// explain away. Save As stays open for the other reason to write a clean document, which
    /// is wanting a second copy of it somewhere else.
    ///
    /// A missing file counts as dirty, so Save stays within reach for the one case where
    /// rewriting an unedited buffer is exactly the point: putting back a file that has been
    /// deleted underneath it.
    ///
    /// A document marked read-only has nothing Save can do either - but this is not where that
    /// is enforced, and the difference matters. The accelerators call Execute directly and
    /// ICommand.Execute does not consult CanExecute, so all this grays is the menu item and the
    /// toolbar button. SaveDocumentAsync holds the guard that Ctrl+S actually meets.
    /// </summary>
    private bool CanSave() => HasDocument && IsDirty && !ActiveTabIsReadOnly;

    /// <summary>
    /// Writes every open document that has unsaved changes.
    ///
    /// Each one goes through the same path a single save does, so format-on-save applies, an
    /// untitled tab is asked where it should go, and a folder that has since been deleted is
    /// offered somewhere else. Anything that goes wrong has already said so on its own, so
    /// the count at the end is the only report needed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveAll))]
    private async Task SaveAllAsync()
    {
        await SaveEveryDirtyAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task SaveEveryDirtyAsync()
    {
        // Ids rather than documents, and a copy of them: every save replaces the record it
        // wrote, and a Save As can reorder the list under the loop.
        List<Guid> dirty =
            [.. _workspace.Documents.Where(d => d.IsDirty && !d.IsReadOnly).Select(d => d.Id)];

        // Counted apart rather than left in the list to fail. A marked document is not a save
        // that went wrong, it is one that was never asked for, and letting it be the gap in
        // "Saved 4 of 6" would read as a failure the user has to go and investigate.
        int marked = _workspace.Documents.Count(d => d.IsDirty && d.IsReadOnly);

        if (dirty.Count == 0)
        {
            if (marked > 0)
            {
                // Save All reached nothing at all because everything it would have written is
                // marked. That is the same "you asked and it did not happen" as a single save.
                ShowReadOnlyStatus($"Nothing to save — {Documents(marked)} read-only");
            }
            else
            {
                StatusText = "Nothing to save";
            }

            return;
        }

        // Save As makes its document active so its dialog names something the user can see.
        // Put the tab they were on back afterwards.
        Guid? returnTo = _workspace.Active?.Id;
        int saved = 0;

        foreach (Guid id in dirty)
        {
            await SaveDocumentAsync(id).ConfigureAwait(true);

            // Still dirty means a cancelled Save As or a write that failed. Closed means the
            // document went away mid-run, which is nobody's idea of a save.
            if (_workspace.Find(id) is { IsDirty: false })
            {
                saved++;
            }
        }

        if (returnTo is { } previous && _workspace.Find(previous) is not null)
        {
            _workspace.Activate(previous);
        }
        else if (returnTo is null)
        {
            // Asked for from the start screen, so that is what to put back.
            _workspace.Deactivate();
        }

        string written = saved == dirty.Count
            ? $"Saved {Documents(saved)}"
            : $"Saved {saved} of {Documents(dirty.Count)}";

        // Highlighted only when something was left behind. Some documents were written, so this
        // is not a plain failure - but the part the user needs to notice is the part that was
        // not, and that is what the highlight is for.
        if (marked > 0)
        {
            ShowReadOnlyStatus($"{written} — {Documents(marked)} read-only");
        }
        else
        {
            StatusText = written;
        }
    }

    /// <summary>
    /// Whether Save All has anything to write, anywhere in the workspace. Not gated on a
    /// document being active as well: from the start screen there is none, and the open tabs
    /// can still hold unsaved work. The flag is false whenever no tab is open.
    /// </summary>
    private bool CanSaveAll() => HasDirtyTabs;

    /// <summary>"1 document" or "4 documents", for status text that reads as a sentence.</summary>
    private static string Documents(int count) => count == 1 ? "1 document" : $"{count} documents";

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task SaveAsAsync()
    {
        if (_workspace.Active is { } document)
        {
            await SaveDocumentAsAsync(document.Id).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();
    }

    private async Task SaveDocumentAsAsync(Guid id)
    {
        if (_workspace.Find(id) is not { } document)
        {
            return;
        }

        // Save As would carry the review to a new path and then offer to move the images, and
        // that step rewrites the text through the editor - which a review has to hold still.
        if (document.IsUnderReview)
        {
            ShowReadOnlyStatus($"Commenting — end the review before saving {document.DisplayName} somewhere else");
            return;
        }

        // Make the document visible first. Reached through Save All this can be an untitled
        // tab the user is not looking at, and a picker naming a document they cannot see is
        // a question they have no way to answer.
        _workspace.Activate(id);

        // A review resumed from its page is labeled "notes.md (review)"; the file it is a copy
        // of was "notes.md", and that is the name to offer.
        _snapshots.TryGetValue(id, out ReviewSnapshot? snapshot);

        string suggested = snapshot is { IsResumed: true } ? snapshot.FileName : document.DisplayName;
        // An untitled document made by New Document Here starts its first Save As in that folder (P13).
        string? path = await _fileDialogs.PickSaveFileAsync(suggested, document.SaveFolder).ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        // Worked out before the save, while the document still knows where it lives. Asking
        // afterwards would mean resolving its images against a folder they were never in.
        IReadOnlyList<AssetMove> moves = document.Path is { } from
            ? AssetRelocation.Plan(from, path, document.Text, _settings.Current.ImageFolder)
            : [];

        try
        {
            await _workspace.SaveAsAsync(id, path).ConfigureAwait(true);
            await _recent.AddAsync(path).ConfigureAwait(true);

            StatusText = $"Saved as {Path.GetFileName(path)}";

            // Now a file of its own, with a folder its pictures resolve against. A resumed
            // review's pictures were only ever in its page, and are not written beside it.
            if (snapshot is { IsResumed: true, Assets.Count: > 0 } resumed)
            {
                StatusText = resumed.Assets.Count == 1
                    ? $"Saved as {Path.GetFileName(path)} — 1 image stayed in the review page and wasn't saved beside it"
                    : $"Saved as {Path.GetFileName(path)} — {resumed.Assets.Count} images stayed in the review page and weren't saved beside it";
            }

            ForgetSnapshotOf(id);

            await CarryAssetsAsync(id, moves).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not save as {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not save", ex.Message).ConfigureAwait(true);
        }
    }

    private bool CanActOnDocument() => HasDocument;

    /// <summary>
    /// Whether the active document has a file behind it, for the commands that can only talk
    /// about one: showing it in Explorer, and copying its path. Both used to be offered on an
    /// untitled document, where one silently did nothing and the other explained itself in the
    /// status bar - a grayed item says the same thing before the click rather than after it.
    /// </summary>
    private bool CanActOnFile() => HasDocument && !string.IsNullOrWhiteSpace(DocumentPath);

    /// <summary>
    /// True when there is a document and it holds something other than whitespace.
    ///
    /// Gates the commands that can only produce a meaningless result on an empty file:
    /// exporting a blank page, formatting nothing, searching for text that cannot be there.
    /// Kept separate from <see cref="CanActOnDocument"/>, which only asks whether a document
    /// exists - saving and closing an empty document are perfectly reasonable.
    /// </summary>
    private bool CanActOnContent() => HasContent;

    /// <summary>
    /// Whether a command that rewrites the active document's text is worth offering: there is
    /// something to rewrite, and the document is not marked read-only.
    ///
    /// The write path refuses a read-only document anyway, and says so in the status bar - but
    /// a grayed item says it before the click rather than after, which is the same reasoning
    /// <see cref="CanFormat"/> applies to the Format menu.
    /// </summary>
    private bool CanRewriteContent() => HasContent && !ActiveTabIsReadOnly;

    /// <summary>
    /// Whether Format All has any open document it could change. Every tab rather than the
    /// active one: a read-only tab in front does not stop the others being tidied, and a
    /// writable tab in front does not mean there is more than it to reach.
    /// </summary>
    private bool CanFormatAll() =>
        _workspace.Documents.Any(d => !d.IsReadOnly && !string.IsNullOrWhiteSpace(d.Text));

    /// <summary>Whether the active document holds anything but whitespace.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportHtmlCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyAsRichTextCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatDocumentCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatAllDocumentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(NumberHeadingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveHeadingNumbersCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScrollToTopCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScrollToBottomCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBookmarkCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextBookmarkCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousBookmarkCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditText))]
    [NotifyPropertyChangedFor(nameof(CanFindAll))]
    [NotifyPropertyChangedFor(nameof(CanReplace))]
    [NotifyPropertyChangedFor(nameof(CanToggleSourceSplit))]
    [NotifyCanExecuteChangedFor(nameof(ExportWordCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShareFolioCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowFormatOptionsCommand))]
    [NotifyPropertyChangedFor(nameof(CanGoToReference))]
    public partial bool HasContent { get; set; }

    // ------------------------------------------------------------------ closing

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task CloseTabAsync()
    {
        if (ActiveTab is { } tab)
        {
            await CloseTabAsync(tab).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>Closes one tab, offering to save first. Used by the close button and menu.</summary>
    public async Task CloseTabAsync(DocumentTabViewModel tab)
    {
        if (!await ConfirmDiscardAsync(tab).ConfigureAwait(true))
        {
            return;
        }

        RecordClosedTab(tab);
        _workspace.Close(tab.Id);
    }

    /// <summary>
    /// Remembers a tab just before it closes, for Ctrl+Shift+T / Reopen Closed Tab. Called at
    /// every site that calls <see cref="IWorkspaceService.Close"/> - one tab, Close Other
    /// Tabs, or Close All - since each tab in any of those really did just close.
    /// </summary>
    private void RecordClosedTab(DocumentTabViewModel tab)
    {
        _lastCloseWasUntitled = tab.IsUntitled;

        if (tab.Path is { } path)
        {
            if (_closedTabs.Count == MaxClosedTabHistory)
            {
                _closedTabs.RemoveAt(0);
            }

            _closedTabs.Add(new ClosedTabRecord(path, Tabs.IndexOf(tab)));
        }

        ReopenLastClosedTabCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCloseOthers))]
    private async Task CloseOtherTabsAsync()
    {
        await CloseTabsOtherThanActiveAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Closes everything after the active tab, leaving it and everything before it alone.
    ///
    /// The one bulk close people actually reach for: a chain of documents opened while
    /// following something through, finished with, and wanted gone without taking the tabs to
    /// the left that the chain started from. Close Other Tabs is the blunt version of the same
    /// intent and keeps its place beside this - it is the right answer when the tab worth
    /// keeping is in the middle.
    ///
    /// Strip order rather than the order they were opened in, because the tabs can be dragged
    /// and what "to the right" means is whatever the user is looking at.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCloseTabsToTheRight))]
    private async Task CloseTabsToTheRightAsync()
    {
        if (ActiveTab is not { } keep)
        {
            return;
        }

        int from = Tabs.IndexOf(keep);

        if (from < 0)
        {
            return;
        }

        await CloseEachAsync(ToTheRightOf(from)).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// The tabs a bulk close would actually take: everything after <paramref name="from"/>,
    /// less the pinned ones.
    /// </summary>
    private List<DocumentTabViewModel> ToTheRightOf(int from) =>
        [.. Tabs.Skip(from + 1).Where(tab => !tab.IsPinned)];

    /// <summary>
    /// Enabled only when there is something to the right this would really close. A run of
    /// pinned tabs to the right is not a reason to offer a command that would do nothing.
    /// </summary>
    private bool CanCloseTabsToTheRight() =>
        ActiveTab is { } active
        && Tabs.IndexOf(active) is int index and >= 0
        && ToTheRightOf(index).Count > 0;

    private Task CloseTabsOtherThanActiveAsync() =>
        ActiveTab is { } keep
            ? CloseEachAsync(OtherThan(keep))
            : Task.CompletedTask;

    /// <summary>Every tab but this one, less the pinned ones.</summary>
    private List<DocumentTabViewModel> OtherThan(DocumentTabViewModel keep) =>
        [.. Tabs.Where(tab => tab.Id != keep.Id && !tab.IsPinned)];

    private bool CanCloseOthers() => ActiveTab is { } active && OtherThan(active).Count > 0;

    /// <summary>
    /// Closes every tab a bulk command is allowed to take - which is every unpinned one.
    ///
    /// The pinned filter lives here, in the command, and must never move down into
    /// <see cref="CloseAllAsync"/>. That one is what the window's closing handler calls, and a
    /// shutdown that skipped pinned documents would either refuse to close or close without
    /// prompting for unsaved work in them. The same reason the focus restore below is here.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCloseAllTabs))]
    private async Task CloseAllTabsAsync()
    {
        await CloseEachAsync([.. Tabs.Where(tab => !tab.IsPinned)]).ConfigureAwait(true);

        // Not in CloseAllAsync itself: the window's closing handler calls that one, and a
        // window on its way out has no document left to put the keyboard in.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Offered only when an unpinned tab exists. Without this the command is live on a strip of
    /// nothing but pinned documents and silently does nothing when picked.
    /// </summary>
    private bool CanCloseAllTabs() => Tabs.Any(tab => !tab.IsPinned);

    /// <summary>
    /// Closes every tab, prompting for each dirty one. Returns false if the user cancelled,
    /// which the window's closing handler uses to abort shutdown.
    ///
    /// Takes pinned documents too, unlike every command above. A pin keeps a tab out of a bulk
    /// close the user asked for; it is not a reason to leave a document unwritten when the
    /// application is going away.
    /// </summary>
    public Task<bool> CloseAllAsync() => CloseEachAsync([.. Tabs]);

    /// <summary>
    /// Closes a given set of tabs, prompting for each dirty one, and stops at the first refusal.
    ///
    /// The one loop all four close commands share; what differs between them is only which tabs
    /// they hand it. Cancel stops the run where it stands rather than skipping one and carrying
    /// on - answering "no" to a document means "stop closing things", which is what the same
    /// prompt means everywhere else in this file.
    ///
    /// The list is materialized by every caller before it arrives, because closing a tab removes
    /// it from the collection they were all built from.
    /// </summary>
    private async Task<bool> CloseEachAsync(List<DocumentTabViewModel> tabs)
    {
        foreach (DocumentTabViewModel tab in tabs)
        {
            if (!await ConfirmDiscardAsync(tab).ConfigureAwait(true))
            {
                return false;
            }

            RecordClosedTab(tab);
            _workspace.Close(tab.Id);
        }

        return true;
    }

    [RelayCommand(CanExecute = nameof(CanReopenLastClosedTab))]
    private async Task ReopenLastClosedTabAsync()
    {
        if (_closedTabs.Count > 0)
        {
            ClosedTabRecord record = _closedTabs[^1];
            _closedTabs.RemoveAt(_closedTabs.Count - 1);
            ReopenLastClosedTabCommand.NotifyCanExecuteChanged();

            bool alreadyOpen = Tabs.Any(
                t => string.Equals(t.Path, record.Path, StringComparison.OrdinalIgnoreCase));

            await OpenPathAsync(record.Path).ConfigureAwait(true);

            // Already-open means OpenPathAsync just activated the existing tab, which stays
            // where it was. Only a tab this call actually created gets moved back to the
            // index it was closed from.
            if (!alreadyOpen
                && Tabs.FirstOrDefault(
                    t => string.Equals(t.Path, record.Path, StringComparison.OrdinalIgnoreCase)) is { } tab)
            {
                int oldIndex = Tabs.IndexOf(tab);
                int newIndex = Math.Clamp(record.Index, 0, Tabs.Count - 1);

                if (newIndex != oldIndex)
                {
                    _workspace.Move(tab.Id, newIndex);

                    _isSyncingTabs = true;
                    Tabs.Move(oldIndex, newIndex);
                    _isSyncingTabs = false;

                    // OpenPathAsync already made this tab ActiveTab, at the index it was
                    // appended to. Moving it afterwards does not change that reference, so
                    // no PropertyChanged follows and MainWindow never re-applies
                    // TabView.SelectedItem to the tab's new spot - the strip goes on
                    // showing the old one highlighted. Re-raising it is what makes that
                    // resync happen.
                    if (ReferenceEquals(ActiveTab, tab))
                    {
                        OnPropertyChanged(nameof(ActiveTab));
                    }
                }
            }
        }

        // Menu and accelerator both land here; same reason OpenAsync and CloseTabAsync
        // restore focus unconditionally - nothing else gives it back when there was nothing
        // to reopen.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Disabled while there is nothing eligible to reopen, including right after closing an
    /// untitled tab - see <see cref="_lastCloseWasUntitled"/>.
    /// </summary>
    private bool CanReopenLastClosedTab() => !_lastCloseWasUntitled && _closedTabs.Count > 0;

    /// <summary>
    /// Offers to save a tab before it is closed. Returns false when the user cancels, in
    /// which case the caller must abandon what it was doing.
    ///
    /// A document marked read-only is offered Save As rather than Save, and that is a deadlock
    /// fix rather than a nicety. This calls <c>SaveAsync</c> directly rather than through the
    /// command, so <c>CanSave</c> never runs; the save would be refused, the document would stay
    /// dirty, this would return false, and the tab would refuse to close. Every tab goes through
    /// here when the window closes - a false answer there cancels the shutdown - so the app
    /// could not be exited at all.
    /// </summary>
    private async Task<bool> ConfirmDiscardAsync(DocumentTabViewModel tab)
    {
        // Comments first, and as a question of their own: see ConfirmEndReviewForCloseAsync.
        if (!await ConfirmEndReviewForCloseAsync(tab).ConfigureAwait(true))
        {
            return false;
        }

        if (!tab.IsDirty)
        {
            return true;
        }

        // Make the tab in question visible, or the prompt names a document the user cannot see.
        _workspace.Activate(tab.Id);

        bool readOnly = tab.IsReadOnly;

        ConfirmResult result = await _dialogs.ConfirmAsync(
            "Save changes?",
            readOnly
                ? $"{tab.Title} is read-only and has unsaved changes. They can be kept by saving "
                    + "a copy somewhere else."
                : $"{tab.Title} has unsaved changes.",
            primaryText: readOnly ? "Save As..." : "Save",
            secondaryText: "Discard").ConfigureAwait(true);

        switch (result)
        {
            case ConfirmResult.Primary:

                // Straight to Save As for a read-only document. Going through SaveAsync would
                // be refused, leave it dirty, and take the tab - and the window - with it.
                if (readOnly)
                {
                    await SaveDocumentAsAsync(tab.Id).ConfigureAwait(true);
                }
                else
                {
                    await SaveAsync().ConfigureAwait(true);
                }

                // A cancelled Save As leaves the document dirty; do not close it.
                return _workspace.Find(tab.Id) is not { IsDirty: true };

            case ConfirmResult.Secondary:
                return true;

            default:
                return false;
        }
    }

    // --------------------------------------------------------- external changes

    /// <summary>
    /// Brings the banner into line with the pending set and whichever tab is in front.
    ///
    /// Called after anything that could change either. Cheap enough to run unconditionally,
    /// which is worth more than working out when it is needed and being wrong once.
    /// </summary>
    private void RefreshExternalNotice()
    {
        // A document that resolved itself - reloaded, saved, or the file came back - is no
        // longer pending, whatever put it in the list.
        _pendingExternal.RemoveAll(id => _workspace.Find(id) is not { HasExternalChange: true });
        _dismissedExternal.RemoveWhere(id => !_pendingExternal.Contains(id));

        // Closing, saving and reloading by hand all end a document's claim to be announced,
        // and all three clear AutoReloadedUtc or take the document away entirely - so one
        // sweep against it covers them without a case each. Without this, closing a tab
        // before its message fires leaves a ghost in the next "N more were reloaded" count,
        // and saving one has the user told later about a file they have since written.
        _unannouncedReloads.RemoveWhere(
            id => _workspace.Find(id) is not { AutoReloadedUtc: not null });

        UpdateExternalStatus();

        if (_workspace.Active is not { HasExternalChange: true } active
            || _dismissedExternal.Contains(active.Id)
            // A review says so in its own banner, and offers nothing: reloading is what it holds back.
            || active.IsUnderReview)
        {
            HasExternalNotice = false;
            ExternalNotice = ExternalChangeNotice.None;
            return;
        }

        int position = _pendingExternal.IndexOf(active.Id) + 1;

        // A document already reloaded once is not worth offering to reload again, so the
        // sweep counts only what it would actually act on.
        int dirty = _pendingExternal.Count(id =>
            _workspace.Find(id) is { } d && !string.Equals(d.Text, d.SavedText, StringComparison.Ordinal));

        ExternalNotice = ExternalChangeNotice.For(
            active,
            Math.Max(position, 1),
            _pendingExternal.Count,
            dirty);

        HasExternalNotice = true;
    }

    /// <summary>
    /// Counts the tabs waiting behind this one.
    ///
    /// Without it, a file that changed under a tab the user never goes back to is announced
    /// by a marker on a tab they are not looking at, and nothing else.
    ///
    /// A standing indicator of its own rather than a line of <see cref="StatusText"/>: it
    /// describes a condition that lasts until the tabs are visited, and writing it there put
    /// it in a fight with the messages that report what the user just did - "Kept your version
    /// of notes.md" was replaced by the count in the same breath.
    /// </summary>
    private void UpdateExternalStatus()
    {
        int others = _pendingExternal.Count(id => id != _workspace.Active?.Id);

        ExternalPendingSummary = others switch
        {
            0 => string.Empty,
            1 => "1 other file changed on disk",
            _ => $"{others} other files changed on disk",
        };
    }

    // ------------------------------------------- announcing a silent reload

    /// <summary>
    /// Says that a document was replaced from disk without being asked, if that has not been
    /// said already.
    ///
    /// Called from the three places the user can find out: the reload landing on the document
    /// they are already looking at, them switching to a document it landed on earlier, and
    /// them coming back to the window. Announcing takes the id out of
    /// <see cref="_unannouncedReloads"/>, so whichever of the three happens first is the only
    /// one that speaks.
    /// </summary>
    /// <returns>Whether there was anything to say.</returns>
    private bool AnnounceReloadIfPending(MarkdownDocument? document)
    {
        if (document is null || !_unannouncedReloads.Remove(document.Id))
        {
            return false;
        }

        // Whatever is left is waiting on a tab the user has not been to yet. Naming those in
        // the tooltip costs nothing and saves opening each one to find out which changed.
        List<string> waiting =
        [
            .. _unannouncedReloads
                .Select(id => _workspace.Find(id)?.DisplayName)
                .OfType<string>()
                .Order(StringComparer.CurrentCultureIgnoreCase),
        ];

        // "more were reloaded", not "other files changed on disk". The center of this same bar
        // says the latter for tabs waiting on a decision, and the two must not read as the
        // same sentence: one is work the user still has to do, this one is already done.
        string text = waiting.Count switch
        {
            0 => $"Reloaded {document.DisplayName} from disk",
            1 => $"Reloaded {document.DisplayName} from disk — 1 more was reloaded",
            _ => $"Reloaded {document.DisplayName} from disk — {waiting.Count} more were reloaded",
        };

        string detail = waiting.Count == 0
            ? string.Empty
            : "Reloaded from disk:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, waiting.Prepend(document.DisplayName));

        ShowHighlightedStatus(text, ReloadedGlyph, detail);

        return true;
    }

    /// <summary>
    /// Segoe Fluent's refresh arrow, in front of a reload message.
    ///
    /// A glyph from the icon font rather than a character like ⟳: several Windows font stacks
    /// render symbol characters as color emoji, at the wrong size and weight and immune to
    /// being recolored, which is the same reason the tab strip's missing-file marker is a
    /// plain exclamation mark.
    /// </summary>
    private const string ReloadedGlyph = "\uE72C";

    /// <summary>
    /// Segoe Fluent's padlock, in front of a message about a read-only document. From the icon
    /// font for the reason the reload arrow above gives.
    /// </summary>
    private const string ReadOnlyGlyph = "\uE72E";

    /// <summary>
    /// Puts a read-only message up wearing the same highlight a silent reload gets.
    ///
    /// These are the messages that report something the user asked for and did not get. Plain
    /// caption text in the corner is not enough for that: pressing Ctrl+S and walking away
    /// believing the file is written is exactly the outcome the mark exists to prevent, and a
    /// gray line that fades on the next keystroke would let it happen anyway.
    /// </summary>
    private void ShowReadOnlyStatus(string text) => ShowHighlightedStatus(text, ReadOnlyGlyph);

    /// <summary>
    /// Told by the window whether it has the user's attention.
    ///
    /// Two things hang off it. A reload that lands while Marqora is behind another window is
    /// held rather than announced, because there is nobody there to read it - that is the
    /// whole "stepped away for lunch" case. And a highlight already showing stops counting
    /// down, so it is still lit when they come back rather than having expired to an empty
    /// desk.
    /// </summary>
    public void SetWindowActive(bool isActive)
    {
        if (_windowIsActive == isActive)
        {
            return;
        }

        _windowIsActive = isActive;
        _git.SetWindowActive(isActive);

        if (!isActive)
        {
            PauseStatusHighlight();

            if (_settings.Current.AutoSave == AutoSaveMode.OnFocusLoss)
            {
                _ = AutoSaveAsync();
            }

            return;
        }

        // A fresh announcement arms its own countdown, so only pick the old one back up when
        // there was nothing waiting to be said.
        if (!AnnounceReloadIfPending(_workspace.Active))
        {
            ResumeStatusHighlight();
        }
    }

    /// <summary>
    /// Puts a message in the status bar wearing the highlight, for the things the user did not
    /// ask for and only gets told about once.
    /// </summary>
    private void ShowHighlightedStatus(string text, string glyph, string detail = "")
    {
        // Text first, deliberately. Assigning it runs OnStatusTextChanged, which takes down
        // any highlight already showing along with its glyph, its detail and its timer;
        // everything below then applies to the message that has just replaced it.
        StatusText = text;
        StatusIconGlyph = glyph;
        StatusDetail = detail;
        _highlightRemaining = StatusHighlightDuration;
        IsStatusHighlighted = true;

        // Unconditional, and it has to be. Two reloads of the same document produce the same
        // string, which raises no change notification at all - but the second one still
        // deserves its full eight seconds.
        ResumeStatusHighlight();
    }

    /// <summary>
    /// Any other message replacing this one takes the highlight down with it.
    ///
    /// Without this the pill would stay lit around whatever came next - "Saved notes.md"
    /// wearing the color that belonged to a reload notice two seconds earlier, which reads
    /// as the save having gone strangely rather than as a leftover.
    /// </summary>
    partial void OnStatusTextChanged(string value)
    {
        PauseStatusHighlight();

        IsStatusHighlighted = false;
        StatusIconGlyph = string.Empty;
        StatusDetail = string.Empty;
        StatusActionLabel = string.Empty;
        StatusActionCommand = null;
        _highlightRemaining = TimeSpan.Zero;
    }

    /// <summary>
    /// Starts, or picks back up, the countdown that takes the highlight off the message.
    ///
    /// The first timer in the app, so it is worth saying what it is not: there is no clock
    /// running unless a highlight is up and the window has focus. The countdown is armed
    /// afresh each time rather than left running and consulted, which is the same
    /// cancel-then-replace idiom as the file watcher's debounce and the shell's zoom badge.
    /// </summary>
    private void ResumeStatusHighlight()
    {
        PauseStatusHighlight();

        if (!IsStatusHighlighted || !_windowIsActive || _highlightRemaining <= TimeSpan.Zero)
        {
            return;
        }

        var expiry = new CancellationTokenSource();
        TimeSpan wait = _highlightRemaining;

        _highlightExpiry = expiry;
        _highlightResumedUtc = DateTimeOffset.UtcNow;

        _ = ExpireAsync();

        async Task ExpireAsync()
        {
            try
            {
                await Task.Delay(wait, expiry.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // How a countdown normally ends early - another message arrived, or the
                // window lost focus. Not a failure, and nothing to log.
                return;
            }

            _ui.Post(() =>
            {
                // Only if this is still the countdown in charge. One that was replaced while
                // its delay was in flight must not take down the highlight that replaced it.
                if (ReferenceEquals(_highlightExpiry, expiry))
                {
                    IsStatusHighlighted = false;
                    _highlightRemaining = TimeSpan.Zero;
                }
            });
        }
    }

    /// <summary>Stops the countdown, keeping what is left of it for when the window returns.</summary>
    private void PauseStatusHighlight()
    {
        if (_highlightExpiry is not { } expiry)
        {
            return;
        }

        _highlightExpiry = null;
        expiry.Cancel();
        expiry.Dispose();

        TimeSpan elapsed = DateTimeOffset.UtcNow - _highlightResumedUtc;

        _highlightRemaining = _highlightRemaining > elapsed
            ? _highlightRemaining - elapsed
            : TimeSpan.Zero;
    }

    /// <summary>Takes what is on disk, discarding whatever the buffer holds.</summary>
    [RelayCommand]
    private async Task ReloadExternalAsync()
    {
        if (ExternalNotice.DocumentId == Guid.Empty)
        {
            return;
        }

        await ReloadOneAsync(ExternalNotice.DocumentId).ConfigureAwait(true);
        RefreshExternalNotice();
    }

    /// <summary>
    /// Keeps the buffer and clears the marker: the user has looked and decided.
    ///
    /// Different from dismissing the banner, which only defers. This resolves, so the tab
    /// stops carrying a question that has been answered.
    /// </summary>
    [RelayCommand]
    private void KeepMine()
    {
        if (ExternalNotice.DocumentId == Guid.Empty)
        {
            return;
        }

        Guid id = ExternalNotice.DocumentId;
        string name = _workspace.Find(id)?.DisplayName ?? string.Empty;

        _workspace.ResolveExternalChange(id);

        StatusText = $"Kept your version of {name}";
        RefreshExternalNotice();
    }

    /// <summary>
    /// Hides the banner without deciding anything. The tab keeps its marker and the banner
    /// returns the next time this tab is opened.
    /// </summary>
    [RelayCommand]
    private void DismissExternalNotice()
    {
        // Reads the notice rather than HasExternalNotice, which the InfoBar has usually
        // already cleared through its two-way binding by the time this runs. Missing the
        // record of the dismissal would let the banner reopen on the very next change.
        if (ExternalNotice.DocumentId != Guid.Empty)
        {
            _dismissedExternal.Add(ExternalNotice.DocumentId);
        }

        HasExternalNotice = false;
        ExternalNotice = ExternalChangeNotice.None;
    }

    /// <summary>
    /// Writes the buffer beside the original as "name.local.md" and opens it.
    ///
    /// Marqora has no diff view, and building one is a feature rather than a button. Putting
    /// both versions on screen as ordinary tabs lets them be compared in whatever tool the
    /// user already has, and costs one method.
    /// </summary>
    [RelayCommand]
    private async Task SaveMineAsAsync()
    {
        if (_workspace.Find(ExternalNotice.DocumentId) is not { Path: { } path } document)
        {
            return;
        }

        string folder = Path.GetDirectoryName(path) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);

        string candidate = Path.Combine(folder, $"{stem}.local{extension}");

        // Never overwrite: a second conflict on the same file must not quietly replace the
        // copy taken during the first one.
        for (int n = 2; File.Exists(candidate); n++)
        {
            candidate = Path.Combine(folder, $"{stem}.local{n}{extension}");
        }

        try
        {
            await File.WriteAllTextAsync(candidate, document.Text).ConfigureAwait(true);
            await _workspace.OpenAsync(candidate).ConfigureAwait(true);

            StatusText = $"Saved your version as {Path.GetFileName(candidate)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write a local copy beside {Path}.", path);

            await _dialogs
                .ShowMessageAsync("Could not save a copy", ex.Message)
                .ConfigureAwait(true);
        }
    }

    /// <summary>Reloads every pending document that holds no edits, and says what it left alone.</summary>
    [RelayCommand]
    private Task ReloadAllUnmodifiedAsync() => ReloadPendingAsync(includeDirty: false);

    /// <summary>Reloads every pending document, edits and all.</summary>
    [RelayCommand]
    private Task ReloadAllDiscardingAsync() => ReloadPendingAsync(includeDirty: true);

    private async Task ReloadPendingAsync(bool includeDirty)
    {
        // Copied first: reloading mutates the pending list as each document resolves.
        List<Guid> targets = [.. _pendingExternal];

        int reloaded = 0;
        int skipped = 0;

        foreach (Guid id in targets)
        {
            if (_workspace.Find(id) is not { } document)
            {
                continue;
            }

            // Nothing to reload from; a missing file can only be written back.
            if (document.External == ExternalState.Missing)
            {
                skipped++;
                continue;
            }

            if (!includeDirty && !string.Equals(document.Text, document.SavedText, StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }

            if (await ReloadOneAsync(id).ConfigureAwait(true))
            {
                reloaded++;
            }
        }

        RefreshExternalNotice();

        StatusText = skipped == 0
            ? $"Reloaded {reloaded} {(reloaded == 1 ? "file" : "files")}"
            : $"Reloaded {reloaded} {(reloaded == 1 ? "file" : "files")}; left {skipped} alone";
    }

    /// <summary>Reloads one document, reporting a failure rather than letting it pass silently.</summary>
    private async Task<bool> ReloadOneAsync(Guid id)
    {
        if (_workspace.Find(id) is not { } document)
        {
            return false;
        }

        try
        {
            // A document under review answers false: counting it as reloaded would put a number
            // in the sweep's message for a file nothing was taken from.
            return await _workspace.ReloadAsync(id).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not reload {Path}.", document.DisplayPath);

            await _dialogs
                .ShowMessageAsync("Reload failed", $"{document.DisplayName} could not be read. {ex.Message}")
                .ConfigureAwait(true);

            return false;
        }
    }

    // ------------------------------------------------------------- tab movement

    [RelayCommand(CanExecute = nameof(CanCycleTabs))]
    private void NextTab() => CycleTab(1);

    [RelayCommand(CanExecute = nameof(CanCycleTabs))]
    private void PreviousTab() => CycleTab(-1);

    private bool CanCycleTabs() => Tabs.Count > 1;

    private void CycleTab(int direction)
    {
        if (Tabs.Count == 0)
        {
            return;
        }

        if (ActiveTab is null)
        {
            // From the start screen: back to the tab it was asked for from, if that is still open.
            DocumentTabViewModel back = _tabBeforeStartScreen is { } before && Tabs.Contains(before)
                ? before
                : Tabs[0];

            _workspace.Activate(back.Id);
        }
        else
        {
            int index = Tabs.IndexOf(ActiveTab);
            int next = ((index + direction) % Tabs.Count + Tabs.Count) % Tabs.Count;

            _workspace.Activate(Tabs[next].Id);
        }

        // Moving to another document takes the keyboard with it. Ctrl+Tab from the editor
        // already has it there and this costs nothing; the View menu route is the one that
        // would otherwise leave it on the menu bar.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>Selects a tab by its 1-based position, for Ctrl+1 to Ctrl+8.</summary>
    public void ActivateTabByNumber(int oneBasedIndex)
    {
        if (oneBasedIndex >= 1 && oneBasedIndex <= Tabs.Count)
        {
            _workspace.Activate(Tabs[oneBasedIndex - 1].Id);
        }
    }

    /// <summary>Selects the last tab, for Ctrl+9.</summary>
    public void ActivateLastTab()
    {
        if (Tabs.Count > 0)
        {
            _workspace.Activate(Tabs[^1].Id);
        }
    }

    /// <summary>
    /// Mirrors a Move back into the workspace, for the callers that really do raise one -
    /// <see cref="ReopenLastClosedTabAsync"/> and <see cref="KeepPinnedTabsFirst"/> both go
    /// through <c>Tabs.Move</c>, though both suppress this with <c>_isSyncingTabs</c> and tell
    /// the workspace themselves.
    ///
    /// **A drag does not arrive here.** TabView reorders through IList, which an
    /// ObservableCollection reports as a Remove and an Add rather than a Move, so this method
    /// sits out the one case its name suggests it exists for. <see cref="OnTabDragged"/> is
    /// where a reorder is actually handled; this is kept because a Move from anywhere else
    /// would otherwise leave the workspace's own order stale.
    ///
    /// Nothing here may move a tab. <see cref="Tabs"/> has more than one CollectionChanged
    /// subscriber, which is exactly when ObservableCollection refuses a mutation raised from
    /// inside its own notification - and <c>_isSyncingTabs</c> is no help, because it suppresses
    /// this handler rather than the collection's reentrancy guard.
    /// </summary>
    private void OnTabsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingTabs || e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Move)
        {
            return;
        }

        if (e.NewItems?.Count is not > 0 || e.NewItems[0] is not DocumentTabViewModel moved)
        {
            return;
        }

        _workspace.Move(moved.Id, e.NewStartingIndex);
        PersistSession();
    }

    /// <summary>
    /// A drag of one tab has finished. Bring the workspace's order into line, and decide what
    /// the drop did to the tab's pin.
    ///
    /// Driven from TabView's own TabDragCompleted rather than from the collection notification
    /// next door, and that is not a preference. A reorder reaches <see cref="Tabs"/> through
    /// IList, which on an ObservableCollection raises Remove and then Add - not Move - so the
    /// branch above never runs for a drag and cannot be where this decision lives. The workspace
    /// mirror there has the same problem, which is why it is repeated here.
    ///
    /// Safe to move things from: this arrives as an ordinary event, not from inside a
    /// CollectionChanged dispatch, so nothing here is fighting the collection's reentrancy
    /// guard the way a correction in that handler would be.
    /// </summary>
    public void OnTabDragged(DocumentTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        int landed = Tabs.IndexOf(tab);

        if (landed < 0)
        {
            return;
        }

        _workspace.Move(tab.Id, landed);
        PersistSession();

        int othersPinned = PinnedCountExcluding(tab);
        bool wanted = PinnedAfterDrop(landed, othersPinned, tab.IsPinned);

        // Debug rather than Information: this is every drag, and it is noise until the day the
        // boundary does the wrong thing. Kept because the inputs are the only way to tell a
        // wrong rule from a wrong index without attaching a debugger to a drag.
        _logger.LogDebug(
            "Tab {Tab} dropped at {Landed} with {Others} other pinned tab(s); was {Was}, wants {Wants}.",
            tab.Title,
            landed,
            othersPinned,
            tab.IsPinned,
            wanted);

        if (wanted == tab.IsPinned)
        {
            return;
        }

        // An untitled document cannot be pinned - a pin is remembered by path - so a drop that
        // asks for one has to be undone rather than honored.
        if (tab.Path is null)
        {
            BounceFromPinnedBlock(tab);

            return;
        }

        _ = ApplyPinFromDragAsync(tab, wanted);
    }

    /// <summary>
    /// Whether a tab should be pinned after being dropped at <paramref name="landed"/>, given
    /// that <paramref name="othersPinned"/> of the other tabs are pinned.
    ///
    /// Pure, and separated out because it is the whole of the drag rule and there is no test
    /// project for this assembly - so the worked cases below are the only check it gets. Read
    /// them before changing the expression.
    ///
    /// The rule: you have to *cross* the boundary, not merely reach it. A tab dropped on the
    /// boundary slot keeps the state it had. Without that, dropping a tab immediately after the
    /// last pinned one would pin it, and that is exactly where somebody drops a tab they meant
    /// to put first among the unpinned ones.
    ///
    /// <code>
    /// [P0 P1 A B], drag A (unpinned) to 0 -> othersPinned 2, 0 &lt; 2            -> pinned
    /// [P0 P1 A B], drag A (unpinned) to 2 -> othersPinned 2, 2 == 2, not pinned -> unpinned
    /// [P0 P1 A],   drag P1 to 2           -> othersPinned 1, 2 &gt; 1            -> unpinned
    /// [P0 P1 A],   drag P1 to 1           -> othersPinned 1, 1 == 1, pinned     -> pinned
    /// [P0 P1 A],   drag P0 to 1           -> othersPinned 1, 1 == 1, pinned     -> pinned
    /// [A B C],     drag C to 0            -> othersPinned 0, 0 == 0, not pinned -> unpinned
    /// </code>
    ///
    /// That last case is why the comparison is strict. With nothing pinned the boundary is zero
    /// and no drop can pin anything - which is correct rather than a gap, because there is no
    /// block to drag into yet and the tab menu is how the first pin is made. A non-strict
    /// comparison would silently pin a tab dragged to the front of an ordinary strip, which is
    /// the most common reorder in the app.
    /// </summary>
    private static bool PinnedAfterDrop(int landed, int othersPinned, bool wasPinned) =>
        landed < othersPinned || (wasPinned && landed == othersPinned);

    /// <summary>
    /// Puts a tab back on the unpinned side of the boundary, next turn.
    ///
    /// Posted rather than done here, and that is not tidiness. <see cref="Tabs"/> has more than
    /// one CollectionChanged subscriber - this class and the strip's own binding - which is
    /// exactly the condition under which ObservableCollection refuses a mutation raised from
    /// inside its own notification. A synchronous Move here throws, and <c>_isSyncingTabs</c>
    /// does not help: that flag suppresses this handler, not the collection's reentrancy guard.
    /// </summary>
    private void BounceFromPinnedBlock(DocumentTabViewModel tab) =>
        _ui.Post(() =>
        {
            KeepPinnedTabsFirst(tab);

            StatusText = $"{tab.Title} has to be saved before it can be pinned";
        });

    /// <summary>
    /// Applies the pin a drop asked for, and repairs the order if it is refused.
    ///
    /// Nothing moves on the way through. The workspace raises PinChanged, which reaches the tab
    /// through the usual queue and calls <see cref="KeepPinnedTabsFirst"/> - and that finds the
    /// tab already where the drop left it, so it returns without touching the collection. The
    /// repair only does anything when the pin did not take.
    /// </summary>
    private async Task ApplyPinFromDragAsync(DocumentTabViewModel tab, bool pinned)
    {
        try
        {
            if (await _workspace.SetPinnedAsync(tab.Id, pinned).ConfigureAwait(true))
            {
                return;
            }
        }
        catch (Exception ex)
        {
            // Nothing above this catches: the call is fire-and-forget off a collection
            // notification, so a failure would otherwise reach the global handler with no
            // useful context at all.
            _logger.LogWarning(ex, "Could not change the pin on {Tab} after a drag.", tab.Title);
        }

        // The pin was refused or threw, so the tab is sitting on the wrong side of a boundary it
        // no longer qualifies for. Same posting rule as the bounce above.
        _ui.Post(() => KeepPinnedTabsFirst(tab));
    }

    // ------------------------------------------------------------- workspace sync

    /// <summary>
    /// The tail of the workspace-change queue. Changes are applied strictly one after
    /// another; see <see cref="OnWorkspaceChanged"/>.
    /// </summary>
    private Task _workspaceChain = Task.CompletedTask;

    /// <summary>
    /// Queues a workspace change behind the previous one.
    ///
    /// The ordering matters more than it looks. Opening a document raises Opened and then
    /// Activated back to back, and handling Opened has to await a render before it can tell
    /// the shell about the new tab. Posting each change independently let the Activated
    /// continuation overtake that await: the shell was asked to activate a tab it had not
    /// been given yet, ignored the request as it must, and the document then sat in a tab
    /// that was never made current - a blank window with no error anywhere.
    ///
    /// Chaining is enough to fix it because every change is applied on the UI thread, so the
    /// assignment below cannot race with itself.
    ///
    /// Whether an opened tab switches to Side by Side is decided here, as the change is raised,
    /// and not when the queue gets to it. Startup awaits each of its opens but not the queue, so
    /// a restored document can still be waiting in it after startup has ended, and asking then
    /// would split a view the user had left in Source or Preview.
    /// </summary>
    private void OnWorkspaceChanged(object? sender, WorkspaceChangedEventArgs e)
    {
        FollowGit(e.Change);

        bool sideBySide = _newTabsOpenSideBySide && e.Change == WorkspaceChange.Opened;

        _ui.Post(() => _workspaceChain = ApplyAfterAsync(_workspaceChain, e, sideBySide));
    }

    private async Task ApplyAfterAsync(Task previous, WorkspaceChangedEventArgs e, bool sideBySide)
    {
        // ApplyWorkspaceChangeAsync swallows its own failures, so the chain never faults and
        // one bad change cannot stall every change after it.
        await previous.ConfigureAwait(true);
        await ApplyWorkspaceChangeAsync(e).ConfigureAwait(true);

        if (sideBySide)
        {
            await OpenNewTabSideBySideAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Every tab opened once startup is over comes up in Side by Side: New, Open, the recent
    /// list, a link, a Find All jump, the folder panel, the clipboard, a reopened closed tab.
    /// Switching to a tab that is already open does not count; only a new one does.
    ///
    /// Not persisted, so the app still starts in the mode the user picked. The keyboard is not
    /// taken: each route into a new tab places it already, and Find All in particular has to
    /// keep it in its results list. Coming from Preview the active pane becomes the source,
    /// so wherever that route puts the keyboard in the document, it is the editor - a focused
    /// preview in split view shows no caret and looks like focus went nowhere.
    /// </summary>
    private async Task OpenNewTabSideBySideAsync()
    {
        if (ViewMode == ViewMode.SideBySide)
        {
            return;
        }

        if (ViewMode == ViewMode.Preview)
        {
            ActivePane = EditorPane.Source;
        }

        await ApplyViewModeAsync(ViewMode.SideBySide, persist: false, takeFocus: false).ConfigureAwait(true);
    }

    private async Task ApplyWorkspaceChangeAsync(WorkspaceChangedEventArgs e)
    {
        try
        {
            switch (e.Change)
            {
                case WorkspaceChange.Opened when e.Document is { } opened:

                    // Before the tab is added, because adding it renders: a document that
                    // numbers its own headings has to arrive already standing Marqora's numbers
                    // down, or the first frame the reader sees is "1  1.2  Scope".
                    ApplyDocumentNumberingDefault(opened, reloaded: false);

                    await AddTabAsync(opened).ConfigureAwait(true);

                    // After the tab exists in the shell: the option is stored against it, so
                    // sending this any earlier would arrive at a tab the page had not made yet.
                    // A document restored from the previous session comes up marked here.
                    await ApplyEditorReadOnlyAsync(opened).ConfigureAwait(true);
                    break;

                case WorkspaceChange.Closed:
                    // Leaves every file the document wrote where it is, and puts back anything
                    // currently recycled. Closing a tab is not a way to lose a picture.
                    _pastedImages.Forget(e.DocumentId);
                    _blockedImageCounts.Remove(e.DocumentId);
                    _editorReadOnly.Remove(e.DocumentId);
                    _shellTabs.Remove(e.DocumentId);
                    await RemoveTabAsync(e.DocumentId).ConfigureAwait(true);
                    RefreshExternalNotice();
                    break;

                case WorkspaceChange.Activated when e.Document is { } activated:
                    await SelectTabAsync(activated).ConfigureAwait(true);

                    // Opening a tab is asking to see it, which includes anything waiting on
                    // it. A banner dismissed earlier comes back here rather than staying gone.
                    _dismissedExternal.Remove(activated.Id);
                    RefreshExternalNotice();

                    // Arriving at a document is the moment to mention that it was replaced
                    // from disk while the user was elsewhere. Activate is the one chokepoint
                    // every route runs through - the tab strip, the document list, Ctrl+Tab,
                    // Ctrl+1..9, a Find All jump - so this catches all of them at once.
                    if (_windowIsActive)
                    {
                        AnnounceReloadIfPending(activated);
                    }

                    break;

                case WorkspaceChange.Deactivated:
                    LeaveActiveTab();
                    break;

                case WorkspaceChange.Edited when e.Document is { } edited:
                    FindTab(edited.Id)?.Update(edited);
                    UpdateActiveDocumentState();

                    // A marked document that has just gone dirty gives its editor back, and one
                    // undone all the way to its saved text takes it away again. Only sent when
                    // the answer actually moves, which for an unmarked document is never.
                    await ApplyEditorReadOnlyAsync(edited).ConfigureAwait(true);
                    break;

                case WorkspaceChange.Saved when e.Document is { } saved:
                {
                    // Read before Update, while the tab still holds the path the document had
                    // a moment ago. Whether that folder moved is the whole question below.
                    DocumentTabViewModel? tab = FindTab(saved.Id);
                    string? wasFolder = FolderOf(tab?.Path);

                    tab?.Update(saved);
                    UpdateActiveDocumentState();
                    RefreshExternalNotice();
                    PersistSession();

                    // A marked document is clean again once it has been written somewhere, so
                    // its editor closes back up. Reached by Save As, which is the way out.
                    await ApplyEditorReadOnlyAsync(saved).ConfigureAwait(true);

                    // Save As moves a document to a different folder, and always does for an
                    // untitled one, which had none. Relative images resolve against that
                    // folder, so does link checking, and so does the name a print job is filed
                    // under - and nothing else tells any of them.
                    //
                    // Activating cannot be left to the workspace: SaveDocumentAsAsync does call
                    // Activate before the picker, but DocumentWorkspace.Activate returns early
                    // for the document that is already active, which is exactly the one being
                    // saved. So a Save As on the tab you are looking at re-pointed nothing.
                    //
                    // Gated on the folder rather than run on every save. Re-activating resets
                    // lastHtml and redraws the whole preview - highlighting, math and diagrams
                    // with it - and autosave runs on a timer, so an ungated version would pay
                    // that continuously for a move that happens once.
                    if (_host is not null
                        && !string.Equals(wasFolder, FolderOf(saved.Path), StringComparison.OrdinalIgnoreCase))
                    {
                        await _host.ActivateTabAsync(saved.Id, saved.Path).ConfigureAwait(true);
                        await PublishLinkTargetsAsync(saved.Id, saved.Path).ConfigureAwait(true);

                        RenderedMarkdown rendered = await RenderAsync(saved.Id, saved.Text).ConfigureAwait(true);
                        await PublishChecksAsync(saved.Id, saved.Text, saved.Path, rendered).ConfigureAwait(true);
                    }

                    break;
                }

                case WorkspaceChange.Renamed when e.Document is { } renamed:
                {
                    // Renamed in the folder panel, or beneath a folder that was (WP-7). The tab
                    // takes the new name and path, and the session is written with it.
                    DocumentTabViewModel? tab = FindTab(renamed.Id);

                    tab?.Update(renamed);
                    UpdateActiveDocumentState();
                    RefreshExternalNotice();
                    PersistSession();

                    // The "folder moved" tail of Saved, for the active document only (P4):
                    // re-activating re-points the preview's relative images and the link checks,
                    // but it also switches the shell to that tab, so a background document gets
                    // its new path when it is next activated instead.
                    if (_host is not null && _workspace.Active?.Id == renamed.Id)
                    {
                        await _host.ActivateTabAsync(renamed.Id, renamed.Path).ConfigureAwait(true);
                        await PublishLinkTargetsAsync(renamed.Id, renamed.Path).ConfigureAwait(true);

                        RenderedMarkdown rendered = await RenderAsync(renamed.Id, renamed.Text).ConfigureAwait(true);
                        await PublishChecksAsync(renamed.Id, renamed.Text, renamed.Path, rendered).ConfigureAwait(true);
                    }

                    break;
                }

                case WorkspaceChange.LockChanged when e.Document is { } marked:

                    // The tab for its tooltip, the active state for the menus and commands, and
                    // the editor because a marked document stops taking typing. Nothing about
                    // the text moved, so nothing here re-renders or re-checks it.
                    FindTab(marked.Id)?.Update(marked);
                    UpdateActiveDocumentState();

                    await ApplyEditorReadOnlyAsync(marked).ConfigureAwait(true);
                    break;

                case WorkspaceChange.PinChanged when e.Document is { } repinned:
                {
                    // The tab first, so it knows its own answer before it is asked to move -
                    // KeepPinnedTabsFirst reads IsPinned off the snapshot this installs.
                    DocumentTabViewModel? tab = FindTab(repinned.Id);

                    tab?.Update(repinned);

                    if (tab is not null)
                    {
                        KeepPinnedTabsFirst(tab);
                    }

                    UpdateActiveDocumentState();

                    // The close commands answer about how many tabs are closable rather than how
                    // many there are, and a pin changes that without changing the count.
                    NotifyTabCountChanged();

                    // No ApplyEditorReadOnlyAsync, unlike LockChanged: a pin decides where a tab
                    // sits and nothing whatever about whether its text can be typed into.
                    break;
                }

                case WorkspaceChange.ExternalStateChanged when e.Document is { } stale:
                    FindTab(stale.Id)?.Update(stale);
                    UpdateActiveDocumentState();

                    if (stale.HasExternalChange && !_pendingExternal.Contains(stale.Id))
                    {
                        _pendingExternal.Add(stale.Id);
                    }

                    RefreshExternalNotice();

                    // A marked document whose file has gone stands its mark down, because
                    // saving is how that file comes back - so the editor has to open again to
                    // let the buffer be written. The reverse when the file returns.
                    await ApplyEditorReadOnlyAsync(stale).ConfigureAwait(true);
                    break;

                case WorkspaceChange.ReloadedFromDisk when e.Document is { } reloaded:

                    // Listed before the shell round-trip below, not after it. Those awaits are
                    // a cross-process call that can take a while, and the window coming back to
                    // the front runs on the UI thread outside this chain: if the document were
                    // not on the list by then, the user's return would find nothing to say and
                    // the announcement would turn up later, at a moment they did not cause.
                    //
                    // A reload the user asked for clears AutoReloadedUtc, so the null check is
                    // all it takes to leave those alone. They already know.
                    if (reloaded.AutoReloadedUtc is not null)
                    {
                        _unannouncedReloads.Add(reloaded.Id);
                    }

                    FindTab(reloaded.Id)?.Update(reloaded);
                    UpdateActiveDocumentState();

                    // The file is not the one that was read a moment ago, so whether it numbers
                    // its own headings is asked again - unless the reader has since answered it
                    // themselves, in which case their answer stands.
                    ApplyDocumentNumberingDefault(reloaded, reloaded: true);

                    if (_host is not null)
                    {
                        // Before the render, for the reason given in OnEditorTextChanged: the
                        // text has just been replaced wholesale, so an image this session pasted
                        // may have stopped being referenced, and the preview about to be drawn
                        // will go looking for every image the new text does mention.
                        await ReviewPastedImagesAsync(reloaded.Id, reloaded.Text).ConfigureAwait(true);

                        RenderedMarkdown rendered = await RenderAsync(reloaded.Id, reloaded.Text).ConfigureAwait(true);

                        // ReplaceTextAsync rather than SetTabTextAsync, which resets the Monaco
                        // model and takes the undo history and the caret with it. As a single
                        // edit instead, the caret and scroll position survive a reload - and
                        // Ctrl+Z takes one back, which is what makes reloading without asking
                        // something the user can recover from.
                        await _host.ReplaceTextAsync(reloaded.Id, reloaded.Text, rendered).ConfigureAwait(true);
                        await PublishChecksAsync(reloaded.Id, reloaded.Text, reloaded.Path, rendered)
                            .ConfigureAwait(true);
                    }

                    RefreshExternalNotice();

                    // Said now only when the user is here to read it. Otherwise it waits on the
                    // list for them to arrive at the tab, or for the window to come back to the
                    // front. Announcing regardless, as this used to, wrote a line about a
                    // document they were not looking at and let the next keystroke wipe it.
                    //
                    // The membership check is not redundant: coming back to the window while
                    // the awaits above were in flight will already have said this.
                    if (_windowIsActive
                        && _workspace.Active?.Id == reloaded.Id
                        && _unannouncedReloads.Contains(reloaded.Id))
                    {
                        AnnounceReloadIfPending(reloaded);
                    }

                    break;

                case WorkspaceChange.Reordered:
                    PersistSession();
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply a {Change} change.", e.Change);
        }
    }

    private async Task AddTabAsync(MarkdownDocument document)
    {
        if (FindTab(document.Id) is not null)
        {
            return;
        }

        var tab = new DocumentTabViewModel(document);

        _isSyncingTabs = true;
        Tabs.Add(tab);
        _isSyncingTabs = false;

        // Appended and then put in its place, rather than inserted at the right index outright.
        // Every route into this method appends - New, Open, the recent list, a link, a Find All
        // jump, the restored session, the welcome document - and only some of them can produce a
        // pinned document. Letting them all append and normalizing once is one rule instead of
        // seven, and it is the same rule that repairs the order after a drag.
        KeepPinnedTabsFirst(tab);

        NotifyTabCountChanged();

        if (_host is not null)
        {
            RenderedMarkdown rendered = await RenderAsync(document.Id, document.Text).ConfigureAwait(true);
            await OpenShellTabAsync(document.Id, document.Text, rendered).ConfigureAwait(true);
            await PublishChecksAsync(document.Id, document.Text, document.Path, rendered).ConfigureAwait(true);
        }

        PersistSession();
    }

    /// <summary>
    /// How many of the <em>other</em> tabs are pinned, which is where the pinned block ends as
    /// far as one tab being placed is concerned.
    ///
    /// Counted over the others deliberately. A pin arrives through the workspace queue, so at
    /// the moment a destination is worked out this tab's own snapshot may or may not have caught
    /// up - and leaving it out of the count means the answer is the same either way, so the flag
    /// and the move cannot disagree about which order they happened in.
    ///
    /// Counted rather than taken as the leading run. A run stops at the first unpinned tab, so
    /// one tab in the wrong place would report a boundary of one and strand every pinned tab
    /// behind it, with nothing that ever put them back. A count cannot drift from the flags it
    /// is counting.
    /// </summary>
    private int PinnedCountExcluding(DocumentTabViewModel tab) =>
        Tabs.Count(other => other.IsPinned && !ReferenceEquals(other, tab));

    /// <summary>
    /// Puts one tab on the correct side of the pinned boundary, and leaves every other tab where
    /// it is.
    ///
    /// Idempotent, which is what lets it be called from everywhere without anyone having to know
    /// whether it is needed: a tab already in a legal place is not touched at all, so this is
    /// both the mechanism that moves a newly pinned tab and the repair that runs after a drag.
    ///
    /// A pinned tab is legal anywhere at or before the boundary, so it only moves when it is
    /// past it - and then only as far as the end of the pinned block, which keeps the order of
    /// the pins already there. An unpinned tab is the mirror image. <see cref="ObservableCollection{T}.Move"/>
    /// removes before it inserts, so the boundary is already the post-removal index in both
    /// directions and needs no adjusting.
    /// </summary>
    private void KeepPinnedTabsFirst(DocumentTabViewModel tab)
    {
        int at = Tabs.IndexOf(tab);

        if (at < 0)
        {
            return;
        }

        int boundary = PinnedCountExcluding(tab);
        int target = tab.IsPinned ? Math.Min(at, boundary) : Math.Max(at, boundary);

        if (target == at)
        {
            return;
        }

        _isSyncingTabs = true;
        Tabs.Move(at, target);
        _isSyncingTabs = false;

        // The workspace keeps its own list in tab order, and the echo this move would normally
        // produce was just suppressed - so it is told directly, exactly as the reopen path does.
        _workspace.Move(tab.Id, target);

        // Moving a tab does not change which object ActiveTab points at, so nothing notifies the
        // strip that the selected item is now somewhere else and it keeps the old slot
        // highlighted. The same raise ReopenLastClosedTabAsync makes after its own move.
        if (ReferenceEquals(ActiveTab, tab))
        {
            OnPropertyChanged(nameof(ActiveTab));
        }

        PersistSession();
    }

    private async Task RemoveTabAsync(Guid id)
    {
        // The document is going, and so are its headings. Left behind, they would keep a
        // closed document's outline alive for as long as the app ran.
        _outlines.Remove(id);
        _collapsedSections.Remove(id);

        // And so is anything said about how it was numbered. The override is a reading
        // convenience for one sitting with one document - see _numberingOverrides - so
        // closing the tab is where it ends; a new tab for the same file starts from the
        // preference, as every other document does.
        _numberingOverrides.Remove(id);
        _renderedNumbering.Remove(id);

        // A review of it, too: the comments were about a document that is no longer open. And
        // what it knew about its review pages, with the pictures a resumed one was shown with.
        ForgetReviewOf(id);
        ForgetSnapshotOf(id);

        if (FindTab(id) is { } tab)
        {
            _isSyncingTabs = true;
            Tabs.Remove(tab);
            _isSyncingTabs = false;

            NotifyTabCountChanged();
        }

        if (_host is not null)
        {
            await _host.CloseTabAsync(id).ConfigureAwait(true);

            if (Tabs.Count == 0)
            {
                await _host.ClearAsync().ConfigureAwait(true);
            }
        }

        UpdateActiveDocumentState();
        PersistSession();
    }

    /// <summary>
    /// File > Start Screen: the landing page where the document was, with every tab still open
    /// and none of them selected. Picking a tab, or opening anything, ends it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private void ShowStartScreen() => _workspace.Deactivate();

    /// <summary>
    /// Asks the window to put the keyboard on the start screen, since the pane that had it is
    /// hidden.
    /// </summary>
    public event EventHandler? StartScreenFocusRequested;

    /// <summary>
    /// The tab the start screen was asked for from: where Ctrl+Tab goes back to, and the one
    /// the next launch puts in front. Read only while no tab is active.
    /// </summary>
    private DocumentTabViewModel? _tabBeforeStartScreen;

    /// <summary>
    /// No document is active any more. The shell is not told: it keeps the tab it was showing,
    /// behind a hidden pane, so coming back to that tab finds its caret and scroll untouched.
    /// </summary>
    private void LeaveActiveTab()
    {
        _tabBeforeStartScreen = ActiveTab;

        // Neither the pane nor the outline can hold the keyboard once they are off screen.
        OutlineHasFocus = false;
        FolderPanelHasFocus = false;

        if (SlidOutPanel == SidePanel.Outline)
        {
            SlidOutPanel = SidePanel.None;
        }

        ActiveTab = null;

        UpdateActiveDocumentState();
        RefreshExternalNotice();

        // After the menu has closed and handed the keyboard back, as every menu command does.
        _ui.PostAfterRender(() =>
        {
            if (!HasDocument)
            {
                StartScreenFocusRequested?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private async Task SelectTabAsync(MarkdownDocument document)
    {
        if (FindTab(document.Id) is { } tab)
        {
            ActiveTab = tab;
        }

        UpdateActiveDocumentState();

        if (_host is not null)
        {
            await _host.ActivateTabAsync(document.Id, document.Path).ConfigureAwait(true);
            await PublishLinkTargetsAsync(document.Id, document.Path).ConfigureAwait(true);
        }

        PersistSession();
    }

    /// <summary>Called by the view when the user picks a different tab in the strip.</summary>
    public void OnTabSelectedByUser(DocumentTabViewModel? tab)
    {
        if (tab is not null)
        {
            _workspace.Activate(tab.Id);
        }
    }

    /// <summary>
    /// Puts the keyboard back in the document after the chrome has taken it.
    ///
    /// Clicking a tab gives XAML focus to the tab, which is the control doing what it has
    /// always done — but the keyboard was in the text, and the tab strip is not where the
    /// next keystroke belongs. Clicking the tab that is already selected changes nothing
    /// else at all, so without this it is a gesture whose only effect is to stop the caret
    /// working. The pane is whichever one last had the keyboard, so returning to a document
    /// being read in the preview does not silently move to the source.
    ///
    /// Queued behind the workspace chain rather than sent straight away, for the reason
    /// <see cref="OnWorkspaceChanged"/> gives: a new tab is opened and activated by two
    /// changes that each await the shell, and focus asked for ahead of them would land on a
    /// document the shell has not been given yet. Nothing is queued when the click did not
    /// open anything, because the chain is already complete by then.
    /// </summary>
    public void RestoreDocumentFocus() =>
        _ui.Post(() => _workspaceChain = RestoreFocusAfterAsync(_workspaceChain));

    /// <summary>
    /// The same restore, one turn later. What a command picked from a menu or a toolbar
    /// button must use.
    ///
    /// A MenuFlyout holds focus while it is open and hands it back to whatever opened it as
    /// it closes, so a restore that runs inside the click is undone a moment afterwards.
    /// That is not hypothetical for a command: several finish without ever awaiting -
    /// closing a tab with nothing unsaved in it, copying a path - and their restore would
    /// land while the menu was still up. Deferring past the render pass puts it after the
    /// flyout has finished with the keyboard, the same way the startup focus is placed.
    ///
    /// The commands that do await are covered by the same call. They finish once their
    /// dialog has been answered, so by then there is nothing left to take the keyboard
    /// from - which is why this is safe to use on all of them rather than only some.
    /// </summary>
    public void RestoreDocumentFocusAfterChrome() => _ui.PostAfterRender(RestoreDocumentFocus);

    /// <param name="keepPreviewSelection">
    /// Leaves the keyboard in the preview when something is selected there. See
    /// <see cref="IPreviewHost.FocusPaneAsync"/>.
    /// </param>
    private async Task RestoreFocusAfterAsync(Task previous, bool keepPreviewSelection = false)
    {
        await previous.ConfigureAwait(true);

        // Nothing to focus once the last tab has gone: the WebView is collapsed and the
        // empty state is what is on screen.
        if (_host is null || !HasDocument)
        {
            return;
        }

        // The outline is somewhere to work, not chrome to pass through. A command picked
        // from a menu while browsing it belongs to that browsing, so the keyboard goes back
        // to the panel rather than into a pane the user had left.
        if (OutlineHasFocus)
        {
            OutlineFocusRequested?.Invoke(this, EventArgs.Empty);

            return;
        }

        // The folder panel is somewhere to work in the same way. A file opened from it clears
        // the latch first, so that one case leaves the keyboard in the editor (C8).
        if (FolderPanelHasFocus)
        {
            FolderPanelFocusRequested?.Invoke(this, EventArgs.Empty);

            return;
        }

        try
        {
            await _host.FocusPaneAsync(ActivePane, keepPreviewSelection).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Swallowed like every other link in the chain: a lost focus is not worth
            // faulting the queue that every later workspace change waits on.
            _logger.LogWarning(ex, "Could not put focus back in the document.");
        }
    }

    private DocumentTabViewModel? FindTab(Guid id) => Tabs.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// The folder a document lives in, or null for one that has never been saved.
    ///
    /// Comparing the folder before a save with the folder after it is how a Save As that
    /// actually moved the file is told from an ordinary Ctrl+S, which is the difference
    /// between needing to re-point the preview and having nothing to do.
    /// </summary>
    private static string? FolderOf(string? documentPath) =>
        string.IsNullOrWhiteSpace(documentPath)
            ? null
            : Path.GetDirectoryName(Path.GetFullPath(documentPath));

    /// <summary>
    /// Puts this document's blocked-picture count on the View menu, or takes it off.
    ///
    /// Three things have to be true before a number is shown, and each of them stops a different
    /// lie. The switch must be on, or "(0)" would claim the rule had looked; underlining must be
    /// on, or the count would describe marks that are not being drawn; and the count must be
    /// above zero, because a document with nothing wrong should read exactly as it always did.
    /// </summary>
    private void RefreshBlockedImagesMenuText()
    {
        int count = BlockedImagesEnabled
            && DiagnosticsEnabled
            && _workspace.Active is { } document
            && _blockedImageCounts.TryGetValue(document.Id, out int found)
                ? found
                : 0;

        BlockedImagesMenuText = count > 0
            ? $"{BlockedImagesMenuLabel} ({count})"
            : BlockedImagesMenuLabel;
    }

    private void UpdateActiveDocumentState()
    {
        MarkdownDocument? document = _workspace.Active;

        HasDocument = document is not null;

        // Startup was waiting for this: the first active document, or the last document
        // gone before any became active. Either way the landing page may now decide.
        if (_settleWhenActive && (HasDocument || !_workspace.HasDocuments))
        {
            _settleWhenActive = false;
            IsStartupSettled = true;
        }

        // The menu is global and the count is per document, so switching tab has to move it.
        RefreshBlockedImagesMenuText();

        // The same is true of the numbering check mark, for the same reason: a tab that has
        // been stood down must not leave the menu claiming the tab beside it is numbered too.
        RefreshHeadingNumbersState();

        // Whitespace-only counts as empty: there is nothing to export, format or search for
        // in a file of blank lines, and offering those commands only invites a no-op.
        HasContent = !string.IsNullOrWhiteSpace(document?.Text);

        // Clear Bookmarks in Document asks about the document in front.
        RefreshBookmarkCommands();

        DocumentName = document?.DisplayName ?? string.Empty;
        DocumentPath = document?.Path ?? string.Empty;
        IsDirty = document?.IsDirty ?? false;
        ActiveTabIsReadOnly = document?.IsReadOnly ?? false;
        ActiveTabIsLocked = document?.IsLocked ?? false;
        ActiveTabIsPinned = document?.IsPinned ?? false;
        ActiveExternalState = document?.External ?? ExternalState.InSync;

        // Every tab, not just this one: Save All writes the whole workspace, and a document
        // can go dirty - or come back clean - while another tab is the one on screen. This
        // runs on each workspace change, which is the only thing that can move the answer.
        // Read-only documents are excluded, so Save All is not offered when everything it would
        // reach refuses to be written.
        HasDirtyTabs = _workspace.Documents.Any(d => d.IsDirty && !d.IsReadOnly);

        if (document is not null)
        {
            FindTab(document.Id)?.Update(document);
        }

        RefreshReviewState();

        RefreshOutlineForActiveDocument();

        FocusOutlineCommand.NotifyCanExecuteChanged();

        // Asked of every tab, like HasDirtyTabs above: a background tab marked or unmarked
        // read-only moves the answer without anything about the active one changing.
        FormatAllDocumentsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Points the panel at whatever document is now on screen.
    ///
    /// A tab switch is told apart from every other workspace change because only it makes
    /// the followed line meaningless: it belongs to the document being left, and applying it
    /// to the new one would highlight a section chosen by nothing but a coincidence of line
    /// numbers, for the moment it takes the new tab's caret to report.
    /// </summary>
    private void RefreshOutlineForActiveDocument()
    {
        Guid? id = _workspace.Active?.Id;

        if (id == _outlinedDocumentId)
        {
            RebuildOutlineRows();

            return;
        }

        _outlinedDocumentId = id;
        _followedLine = -1;
        OutlineSelectedIndex = -1;

        RebuildOutlineRows(force: true);
    }

    /// <summary>Which document <see cref="OutlineRows"/> was last built from.</summary>
    private Guid? _outlinedDocumentId;

    private void NotifyTabCountChanged()
    {
        HasMultipleTabs = Tabs.Count > 1;

        CloseOtherTabsCommand.NotifyCanExecuteChanged();
        CloseTabsToTheRightCommand.NotifyCanExecuteChanged();

        // All three now answer about how many tabs are *closable* rather than how many there
        // are, so a pin changes the answer without changing the count - which is why PinChanged
        // calls this method as well as the opens and closes that always did.
        CloseAllTabsCommand.NotifyCanExecuteChanged();

        NextTabCommand.NotifyCanExecuteChanged();
        PreviousTabCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Freezes session persistence for shutdown.
    ///
    /// Closing the window closes every tab, and each close would otherwise rewrite the
    /// session with the shrinking list, leaving an empty one behind. The session recorded
    /// while the app was running is the one worth keeping.
    /// </summary>
    public void BeginShutdown() => _isShuttingDown = true;

    /// <summary>Resumes session persistence after a cancelled close.</summary>
    public void CancelShutdown() => _isShuttingDown = false;

    private bool _isShuttingDown;

    /// <summary>
    /// Called by the DI container at shutdown, since MainViewModel is registered a singleton.
    ///
    /// The autosave countdown and the status highlight's countdown are each cancelled and
    /// disposed as they are superseded - see RestartAutoSaveTimer and PauseStatusHighlight -
    /// but whichever one happens to be running when the window closes never is. Nothing else
    /// on this type owns a handle worth closing.
    /// </summary>
    public void Dispose()
    {
        _autoSaveCountdown?.Cancel();
        _autoSaveCountdown?.Dispose();

        _highlightExpiry?.Cancel();
        _highlightExpiry?.Dispose();

        // A Folio share still waiting on its preflight when the window closed never reaches the
        // end of WriteFolioAsync, so its scratch folder - a resumed review's pictures among what
        // it can hold - is removed here instead. Whatever cannot go now is unlocked, and the
        // next start's sweep takes it.
        foreach (FolioScratchFolder scratch in _liveScratch.ToArray())
        {
            scratch.Dispose();
        }

        _liveScratch.Clear();
    }

    /// <summary>The scratch folders of Folio shares still running; see WriteFolioAsync and Dispose.</summary>
    private readonly HashSet<FolioScratchFolder> _liveScratch = [];

    /// <summary>Records the open documents so the next launch can restore them.</summary>
    private void PersistSession()
    {
        if (_isShuttingDown)
        {
            return;
        }

        // Untitled documents have no path to reopen from, so they are not recorded.
        List<string> paths = [.. Tabs.Where(t => t.Path is not null).Select(t => t.Path!)];

        // From the start screen no tab is active, and the one it was asked for from still
        // counts as where the user was.
        int activeIndex = (ActiveTab ?? _tabBeforeStartScreen)?.Path is { } activePath
            ? Math.Max(0, paths.FindIndex(p => string.Equals(p, activePath, StringComparison.OrdinalIgnoreCase)))
            : 0;

        _settings.Update(s => s with { OpenDocuments = paths, ActiveDocumentIndex = activeIndex });
    }

    // -------------------------------------------------------------- view state

    /// <summary>
    /// Takes the mode as a string because XAML CommandParameter values arrive untyped, and
    /// a typed command would reject the literal written in the markup.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task SetViewModeAsync(string? modeName)
    {
        if (!Enum.TryParse(modeName, ignoreCase: true, out ViewMode mode))
        {
            _logger.LogWarning("Ignoring unknown view mode {Mode}.", modeName);
            return;
        }

        await ApplyViewModeAsync(mode, persist: true, takeFocus: true, keepPreviewSelection: true)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Puts the shell into a view mode and tells everything bound to it.
    /// </summary>
    /// <param name="persist">
    /// Whether this becomes the mode the app starts in next time. True for the user's own
    /// choice; false for one the app made for them, which is the welcome document opening in
    /// preview - overwriting a saved preference on their behalf would be the app forgetting
    /// something they set.
    /// </param>
    /// <param name="takeFocus">
    /// Whether to put the keyboard in the pane the new mode implies. True for the user's own
    /// click on the segments or the View menu, and false when the app switches on their
    /// behalf: Find All drops into split view to show a match, and stepping the results list
    /// has to leave the keyboard in that list or the arrow keys stop walking it.
    /// </param>
    /// <param name="keepPreviewSelection">
    /// Whether text selected in the preview keeps the keyboard with it in split view. True for
    /// the user's own change of view; false when the switch is made so that something can happen
    /// in the source.
    /// </param>
    private async Task ApplyViewModeAsync(
        ViewMode mode, bool persist, bool takeFocus, bool keepPreviewSelection = false)
    {
        ViewMode = mode;

        // Re-announced even when unchanged so a click on the already-active segment
        // restores its checked state rather than leaving it visually toggled off.
        OnPropertyChanged(nameof(ViewMode));
        OnPropertyChanged(nameof(IsSourceView));
        OnPropertyChanged(nameof(IsPreviewView));
        OnPropertyChanged(nameof(IsSplitView));
        OnPropertyChanged(nameof(CanFormat));
        OnPropertyChanged(nameof(CanCopyFormat));

        if (persist)
        {
            _settings.Update(s => s with { ViewMode = mode });
        }

        if (_host is not null)
        {
            await _host.SetViewModeAsync(mode).ConfigureAwait(true);
        }

        if (!takeFocus)
        {
            return;
        }

        // Which pane depends on the mode being switched to, not on where the keyboard was. Source and split both mean the editor: split is the editing view, and a
        // focused preview shows no caret, so landing there in split view is indistinguishable
        // from focus having gone nowhere. Preview has no editor to land in.
        //
        // The one exception is keepPreviewSelection. The page has a single selection, and the
        // editor taking the keyboard takes that too, so text selected in the preview would be
        // let go of by the switch. Only the shell knows whether there is any, so it decides, and
        // reports the pane back through SetActivePane when it was the preview.
        //
        // ActivePane is set as well as focused, so everything that asks it later - the next
        // file opened from a menu, the zoom label, a scroll-to-edge - agrees with where the
        // keyboard actually is.
        ActivePane = mode == ViewMode.Preview ? EditorPane.Preview : EditorPane.Source;

        // Switching modes hides a pane, and a pane that goes display:none takes the DOM
        // focus that was in it down with it - so this is a restore in the full sense even
        // when the mode did not change at all. Deferred as RestoreDocumentFocusAfterChrome is.
        _ui.PostAfterRender(() => _ui.Post(() =>
            _workspaceChain = RestoreFocusAfterAsync(_workspaceChain, keepPreviewSelection)));
    }

    /// <summary>
    /// Opens the preferences window.
    ///
    /// Nothing is applied here afterwards: preferences take effect as they are changed, so by
    /// the time it closes every one of them is already in force.
    ///
    /// No focus restore, unlike every other menu command. Preferences is a window rather than a
    /// modal dialog, so this returns the moment it is on screen rather than when it closes -
    /// and handing focus back to the document here would take it straight off the window the
    /// user just asked for.
    /// </summary>
    [RelayCommand]
    private Task ShowPreferencesAsync() => _preferencesDialogs.ShowPreferencesAsync();

    [RelayCommand]
    private void SetTheme(string? themeName)
    {
        if (!Enum.TryParse(themeName, ignoreCase: true, out AppTheme theme))
        {
            _logger.LogWarning("Ignoring unknown theme {Theme}.", themeName);
            return;
        }

        ApplyTheme(theme);

        RestoreDocumentFocusAfterChrome();
    }

    [RelayCommand]
    private async Task SetColorThemeAsync(string? themeId)
    {
        await ApplyColorThemeAsync(themeId).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Shows a color theme on the preview without choosing it - the theme gallery's hover.
    /// Nothing is saved and <see cref="ColorThemeId"/> does not move, so the gallery can put
    /// the chosen theme back with <see cref="EndColorThemePreviewAsync"/>.
    /// </summary>
    public Task PreviewColorThemeAsync(string themeId) =>
        _host?.SetColorThemeAsync(themeId, preview: true) ?? Task.CompletedTask;

    /// <summary>Puts the chosen color theme back after a preview that was not kept.</summary>
    public Task EndColorThemePreviewAsync() =>
        _host?.SetColorThemeAsync(ColorThemeId) ?? Task.CompletedTask;

    /// <summary>
    /// Puts a color theme in force for every document and remembers it, without touching
    /// focus - for the preferences dialog, as <see cref="ApplyTheme"/> is.
    ///
    /// Default is saved as no choice at all, so the settings file names a theme only when one
    /// was picked, and Default's id lives in one place. A theme that has gone since it was
    /// listed is refused, not saved as the Default it would fall back to.
    /// </summary>
    public Task ApplyColorThemeAsync(string? themeId)
    {
        if (RefuseMissingColorTheme(themeId))
        {
            return Task.CompletedTask;
        }

        // Before the settings, whose change an open Preferences window answers by reading this.
        ColorThemeId = themeId ?? ThemeCatalog.DefaultId;

        _settings.Update(s => s with { ColorTheme = themeId == ThemeCatalog.DefaultId ? null : themeId });

        return ShowChosenColorThemesAsync();
    }

    /// <summary>
    /// Names the theme exports are drawn in, or null for the screen's, and remembers it. For the
    /// preferences dialog, the one place it is chosen.
    /// </summary>
    public Task ApplyExportColorThemeAsync(string? themeId)
    {
        if (RefuseMissingColorTheme(themeId))
        {
            return Task.CompletedTask;
        }

        _settings.Update(s => s with { ExportColorTheme = themeId });

        return ShowChosenColorThemesAsync();
    }

    /// <summary>
    /// Puts in force whatever the settings name, leaving what they name alone. For settings
    /// that arrive whole - Preferences canceled, reset or imported - which may name a theme
    /// this machine does not have.
    /// </summary>
    public async Task ShowChosenColorThemesAsync()
    {
        ThemeChoice chosen = ChosenColorThemes;

        ColorThemeId = chosen.Screen.Id;

        OnPropertyChanged(nameof(ExportColorThemeChoice));
        OnPropertyChanged(nameof(ExportColorThemeId));

        if (_host is not null)
        {
            await _host.SetColorThemeAsync(chosen.Screen.Id).ConfigureAwait(true);
            await _host.SetExportColorThemeAsync(chosen.Export.Id).ConfigureAwait(true);
        }
    }

    private bool RefuseMissingColorTheme(string? themeId)
    {
        if (themeId is null || _colorThemes.Current.Contains(themeId))
        {
            return false;
        }

        StatusText = "That color theme is no longer available.";

        // The item clicked has marked itself as chosen; this puts the marks back.
        OnPropertyChanged(nameof(ColorThemeId));

        return true;
    }

    /// <summary>
    /// The gallery is about to list the themes: makes sure the folder is still being followed,
    /// and reads it now if it was not.
    /// </summary>
    public void RefreshColorThemes() => _colorThemeWatcher.EnsureWatching();

    /// <summary>The files in the themes folder that could not be used, or not as they now are.</summary>
    public IReadOnlyList<RefusedTheme> RefusedColorThemes => _colorThemes.Refused;

    /// <summary>
    /// Opens the theme manager, on a theme when one is named. A copy of Marqora without it, such
    /// as one run from a development build, says so.
    /// </summary>
    [RelayCommand]
    private void ManageThemes(string? themeId)
    {
        try
        {
            if (!ThemeManagerProgram.Open(themeId))
            {
                StatusText = "The theme manager, marqora-themes.exe, is not in Marqora's folder";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The theme manager could not be started.");
            StatusText = "The theme manager could not be started";
        }

        // The manager takes the foreground, so this is where the keyboard is on coming back.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// One of the user's own themes was added, edited or removed. The ids are worked out again
    /// from the settings, because the one in force may have gone, or come back.
    /// </summary>
    private void OnColorThemesChanged(object? sender, EventArgs e)
    {
        ThemeChoice chosen = ChosenColorThemes;

        // Before the ids: the page has to have the palettes an id is about to name.
        _ = _host?.ReloadColorThemesAsync(chosen.Screen.Id, chosen.Export.Id);

        OnPropertyChanged(nameof(ColorThemes));

        ColorThemeId = chosen.Screen.Id;

        OnPropertyChanged(nameof(ExportColorThemeChoice));
        OnPropertyChanged(nameof(ExportColorThemeId));
    }

    /// <summary>A theme that changes during an export waits for the end of it.</summary>
    partial void OnIsBusyChanged(bool value) => _colorThemeWatcher.Held = value;

    /// <summary>
    /// Switches theme without touching focus, for the preferences dialog. See the note above
    /// the View-menu toggles for why the focus restore has to stay out of it.
    /// </summary>
    public void ApplyTheme(AppTheme theme)
    {
        Theme = theme;

        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsDarkTheme));

        _settings.Update(s => s with { Theme = theme });
        _themeService.Apply(theme);
    }

    /// <summary>
    /// Shows both panes for as long as the preferences dialog is open.
    ///
    /// Most preferences show their effect in one pane only - a source font in the editor, a
    /// heading number in the preview - so someone working in a single pane would change a
    /// setting and watch nothing happen. Both panes up means every setting can be seen
    /// landing, which is the whole argument for applying them live.
    ///
    /// Not persisted, and that is the important half. The view mode is also a preference -
    /// the one the app starts in - so writing this to the settings record would mean pressing
    /// OK saved a layout the user never chose. It stays a display state for the life of the
    /// dialog and nothing more.
    ///
    /// Focus is left alone for the reason the View-menu toggles are: the WebView is behind a
    /// modal dialog, and putting the keyboard into it would swallow the user's typing.
    ///
    /// Nothing to show without a document, so nothing is done.
    /// </summary>
    public Task ShowBothPanesAsync() =>
        HasDocument
            ? ApplyViewModeAsync(ViewMode.SideBySide, persist: false, takeFocus: false)
            : Task.CompletedTask;

    /// <summary>
    /// Puts the panes back to the mode the settings name. Called however the preferences
    /// dialog closes.
    ///
    /// Read from the settings rather than from a mode captured on the way in, so that
    /// Restore Defaults is honoured. That button resets the view mode along with everything
    /// else, and putting back what the user had beforehand would quietly undo part of what
    /// they had just asked for. When nothing touched the view mode the two are the same.
    /// </summary>
    public Task RestoreViewModeAsync() =>
        ApplyViewModeAsync(_settings.Current.ViewMode, persist: false, takeFocus: false);

    /// <summary>The source pane's font when no preference names one, as app.css declares it.</summary>
    public string? DefaultSourceFont => _host?.DefaultSourceFont;

    /// <summary>The preview's font when no preference names one, as app.css declares it.</summary>
    public string? DefaultPreviewFont => _host?.DefaultPreviewFont;

    /// <summary>The font the source pane is actually drawn in, whatever was asked for.</summary>
    public string? ResolvedSourceFont => _host?.ResolvedSourceFont;

    /// <summary>The font the preview is actually drawn in, whatever was asked for.</summary>
    public string? ResolvedPreviewFont => _host?.ResolvedPreviewFont;

    /// <summary>
    /// Raised when the shell has re-measured which fonts are in use. Forwarded from the host
    /// so the preferences dialog, which has no business knowing about the host, can listen.
    /// </summary>
    public event EventHandler? FontsResolved;

    /// <summary>
    /// Pushes the preferences the web surface owns down to it.
    ///
    /// Called by the preferences dialog after every change, and once at startup so a saved
    /// font or tab size is in force before the first document is shown. Cheap enough to call
    /// on each keystroke of a spin box: it is one posted message, and the shell applies it
    /// in a single pass.
    /// </summary>
    public async Task ApplyPreviewPreferencesAsync()
    {
        if (_host is null)
        {
            return;
        }

        try
        {
            AppSettings current = _settings.Current;

            await _host.ApplyPreferencesAsync(PreviewPreferences.FromSettings(current))
                .ConfigureAwait(true);

            // Before the re-render rather than after it: the menu is describing a preference
            // that has already changed, and a long document must not leave it saying otherwise
            // while the pages are rebuilt.
            RefreshHeadingNumbersState();

            await ReapplyHeadingNumberingAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // A preference that does not reach the shell is a cosmetic failure. It must not
            // take the dialog down with it, and the value is saved either way.
            _logger.LogWarning(ex, "Could not apply preferences to the preview.");
        }
    }

    /// <summary>
    /// Re-renders the open documents when the numbering preference has changed.
    ///
    /// The odd one out among the preferences. Every other value here is something the shell
    /// can act on by itself - a font, a width, a Monaco option - but the section numbers are
    /// written into the HTML by the renderer, so the document on screen stays as it was
    /// until a new rendering arrives. This is what sends one.
    ///
    /// Every open document, not just the one in front: a background tab keeps the HTML it
    /// was last sent and redraws from it when it is shown, so leaving the others alone would
    /// mean a tab that quietly disagreed with the preference until it was next typed in.
    ///
    /// Guarded per document on the value having actually changed. The Preferences window
    /// applies live and calls in whenever any preference moves, and re-rendering every open
    /// document because someone chose a font would be a poor way to spend a large document.
    /// A document whose numbers a reader has switched off is guarded by the same comparison
    /// rather than a check of its own: its effective numbering did not move, so it is passed
    /// over and keeps what it was given.
    /// </summary>
    private async Task ReapplyHeadingNumberingAsync()
    {
        if (_host is null)
        {
            return;
        }

        // A snapshot: each render below yields, and a tab closed in the meantime would
        // otherwise be walked into.
        foreach (MarkdownDocument document in _workspace.Documents.ToList())
        {
            // No entry means the document has never been rendered, and its first render will
            // read whatever is current then. Nothing to reapply.
            if (!_renderedNumbering.TryGetValue(document.Id, out HeadingNumbering was)
                || was == NumberingFor(document.Id))
            {
                continue;
            }

            RenderedMarkdown rendered =
                await RenderAsync(document.Id, document.Text).ConfigureAwait(true);

            await _host.UpdatePreviewAsync(document.Id, rendered).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The numbering one document is rendered with: the preference, unless a reader has said
    /// otherwise about this document. See <see cref="HeadingNumbers.Effective"/> for the rule
    /// and <see cref="_numberingOverrides"/> for why it is not a preference.
    /// </summary>
    private HeadingNumbering NumberingFor(Guid documentId) => HeadingNumbers.Effective(
        _settings.Current.HeadingNumbering,
        _numberingOverrides.TryGetValue(documentId, out DocumentNumbering over) ? over.Current : null);

    /// <summary>
    /// The level this reader has named for one document, or null if they never have. Feeds
    /// <see cref="HeadingNumbers.SwitchedOn"/>, which is what makes Alt+5 return a document to
    /// the level it was on rather than to the preference.
    /// </summary>
    private HeadingNumbering? ChosenNumberingFor(Guid documentId) =>
        _numberingOverrides.TryGetValue(documentId, out DocumentNumbering over) ? over.Chosen : null;

    /// <summary>
    /// Points the View menu's Heading Numbers submenu at whichever document is now in front.
    ///
    /// Two things move it: switching tabs, and the preference changing under a document that
    /// has no override of its own. Both end here rather than setting the property themselves,
    /// so there is one answer to what the checked row means.
    /// </summary>
    private void RefreshHeadingNumbersState() => ActiveHeadingNumbering =
        _workspace.Active is { } active ? NumberingFor(active.Id) : HeadingNumbering.Off;

    /// <summary>
    /// Turns this document's heading numbers on or off, for as long as its tab is open.
    ///
    /// Named as the preference is - "Number headings" on the Preview page, and Line Numbers
    /// beside it in this same menu - rather than after the section numbers it produces. The
    /// numbers are section numbers; the switch is a heading-numbers switch, and a reader
    /// looking for one should not have to know both words.
    ///
    /// The case it exists for: someone else's document that writes "1.2 Scope" into the
    /// heading text itself. With numbering on, the preview and the outline show Marqora's
    /// numbers beside the author's, and the two rarely agree - a document whose own numbering
    /// skips a section, or starts at zero, disagrees on every heading after it. One press
    /// stands the document down, and nothing is written to the file or to preferences.
    ///
    /// Both ways, rather than a suppressor: with numbering off in preferences, this adds
    /// numbers to the document in front without turning them on for everything else.
    ///
    /// Which level "on" means has three answers, in this order. The level the reader named for
    /// this document, if they named one - that is what stops a document set to start at "##"
    /// with Alt+Shift+2, looked at with the numbers off, and switched back on from silently
    /// returning to "#". Failing that, the preference, by dropping the override entirely rather
    /// than by copying today's value out of it: a document nobody has named a level for goes
    /// back to following the preference, as it did before it was ever switched off, instead of
    /// quietly freezing at whatever the preference happened to say during the round trip.
    /// Failing both - a preference of Off, which names no level to rejoin -
    /// <see cref="HeadingNumbers.SwitchedOn"/> starts the count at the first heading.
    ///
    /// Only the document on screen, and only its own tab. The eleven other documents in the
    /// workspace are not what the reader is looking at, and the next document opened is a
    /// fresh question.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task ToggleHeadingNumbersAsync()
    {
        if (_workspace.Active is not { } document)
        {
            return;
        }

        // Asked of the override rather than read off ActiveHeadingNumbering, which is a
        // property the menu binds to and tab switching moves. The document is the thing being
        // toggled, so the document is what decides which way.
        if (NumberingFor(document.Id) != HeadingNumbering.Off)
        {
            await ApplyHeadingNumbersAsync(document, HeadingNumbering.Off, named: false).ConfigureAwait(true);

            return;
        }

        HeadingNumbering preference = _settings.Current.HeadingNumbering;
        HeadingNumbering? chosen = ChosenNumberingFor(document.Id);

        // Null is "rejoin the preference", which is the second of the three answers above.
        HeadingNumbering? level = chosen is null && preference != HeadingNumbering.Off
            ? null
            : HeadingNumbers.SwitchedOn(preference, chosen);

        await ApplyHeadingNumbersAsync(document, level, named: false).ConfigureAwait(true);
    }

    /// <summary>
    /// Numbers this document from the level named, for as long as its tab is open - the three
    /// rows of the Heading Numbers submenu that are not Off, and Alt+Shift+1 to Alt+Shift+3.
    ///
    /// Alt+5 alone was not enough once a document arrived with its own numbers written into
    /// the heading text. Standing Marqora's numbers down is only the right answer when nothing
    /// lines up; far more often the author started counting at "##" and the preference starts
    /// at "#", so the two disagree on every heading and the fix is to move where the count
    /// starts rather than to stop counting. These keys are that move.
    ///
    /// The level is remembered as well as applied - see <see cref="DocumentNumbering"/> - so
    /// Alt+5 afterwards toggles against it rather than against the preference.
    ///
    /// Takes the level as a string because XAML CommandParameter values arrive untyped, as
    /// SetViewModeAsync does for the same reason.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task SetHeadingNumbersAsync(string? levelName)
    {
        if (!Enum.TryParse(levelName, ignoreCase: true, out HeadingNumbering level))
        {
            _logger.LogWarning("Ignoring unknown heading numbering level {Level}.", levelName);

            return;
        }

        if (_workspace.Active is not { } document)
        {
            return;
        }

        await ApplyHeadingNumbersAsync(document, level, named: true).ConfigureAwait(true);
    }

    /// <summary>
    /// Records what one document is numbered with, re-renders it, and says so.
    /// </summary>
    /// <param name="level">
    /// The numbering this document is to carry, or null to drop the override so that it
    /// follows the preference again - which is a state the three level keys can never ask for
    /// and only Alt+5 reaches. See <see cref="ToggleHeadingNumbersAsync"/>.
    /// </param>
    /// <param name="named">
    /// Whether the reader named this level, which decides if it is remembered as the one Alt+5
    /// switches back on to. True for the level keys and the submenu's three level rows; false
    /// for Alt+5 itself, whose "on" is a restoration of an earlier answer rather than a new
    /// one. Off is never remembered either way - it is the state being toggled out of, so
    /// remembering it would leave Alt+5 toggling Off against Off.
    /// </param>
    private async Task ApplyHeadingNumbersAsync(MarkdownDocument document, HeadingNumbering? level, bool named)
    {
        if (level is null)
        {
            _numberingOverrides.Remove(document.Id);
        }
        else
        {
            HeadingNumbering? chosen = named && level != HeadingNumbering.Off
                ? level
                : ChosenNumberingFor(document.Id);

            _numberingOverrides[document.Id] = new DocumentNumbering(level.Value, chosen);
        }

        // Read back rather than assigned from the level above, because a null level is a
        // removal and the answer is then the preference's rather than this method's.
        HeadingNumbering applied = NumberingFor(document.Id);
        ActiveHeadingNumbering = applied;

        if (_host is not null)
        {
            RenderedMarkdown rendered =
                await RenderAsync(document.Id, document.Text).ConfigureAwait(true);

            await _host.UpdatePreviewAsync(document.Id, rendered).ConfigureAwait(true);
        }

        // Said out loud because the keyboard route has nothing else to show for itself: the
        // View menu's checked row is the standing answer, and nobody who pressed Alt+Shift+2 is
        // looking at it. A document with no headings is the case this saves - the key would
        // otherwise appear to have done nothing at all. The level is named rather than implied,
        // because with three keys next to each other "on" no longer says which one landed.
        StatusText = applied switch
        {
            HeadingNumbering.Off => "Heading numbers off for this document",
            _ => $"Heading numbers from heading {(int)applied} for this document",
        };

        RestoreDocumentFocusAfterChrome();
    }

    // ------------------------------------------- heading numbers in the document

    /*
        The two commands below are the other half of the submenu above, and the difference
        between them and it is the whole point: everything above changes what is shown, and
        these two change the file.

        Marqora numbers the preview, the PDF, the HTML export, the printed page and the rich
        text on the clipboard already, so nothing the app produces needs this. What needs it is
        markdown that leaves Marqora - into a pull request, a wiki, an issue, an email - where
        the source text is the whole artifact and nothing will number it on the way.

        Both run through HeadingNumberDetector, so "which of these leading numbers is section
        numbering" is answered once and the same way for the preview's open-time check, the
        removal summary and the rewrite itself.
    */

    /// <summary>
    /// Writes this document's section numbers into its markdown, replacing any it already has.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRewriteContent))]
    private async Task NumberHeadingsAsync()
    {
        if (_workspace.Active is not { } document || _host is null)
        {
            return;
        }

        HeadingNumberDetector.Scan scan = HeadingNumberRewriter.Read(document.Text);

        if (scan.Headings.Count == 0)
        {
            StatusText = "Nothing to number: this document has no headings";

            return;
        }

        // An empty heading keeps its place in the count but never receives a number, so it is
        // left out of the total the dialog quotes as well.
        int[] levels = [.. scan.Headings.Where(h => h.Text.Length > 0).Select(h => h.Level)];

        // Where to start, in the order the answers are worth having: what this document is
        // showing right now, then what it already numbers itself with, then the first level.
        // The first of those is what makes the command mean "make the numbers I am looking at
        // real" rather than asking a question the reader already answered with Alt+Shift+2.
        HeadingNumbering suggested = NumberingFor(document.Id);

        if (suggested == HeadingNumbering.Off)
        {
            suggested = scan.IsNumbered ? scan.StartLevel : HeadingNumbering.FromHeading1;
        }

        HeadingNumberChoice? chosen = await _formatDialogs
            .RequestHeadingNumbersAsync(
                suggested, _settings.Current.HeadingNumberStyle, levels, scan.IsNumbered, scan.NumberedDepth)
            .ConfigureAwait(true);

        if (chosen is not { } choice)
        {
            return;
        }

        _settings.Update(s => s with { HeadingNumberStyle = choice.Style });

        HeadingNumberRewriter.Result result =
            HeadingNumberRewriter.Apply(document.Text, choice.Start, choice.Style, choice.NumberedLevelsOnly);

        if (result.IsUnchanged)
        {
            StatusText = "Nothing to change: these headings already carry those numbers";

            return;
        }

        // Stood down before the render rather than after it, or the first frame shows Marqora's
        // numbers beside the ones just written into the text. The reader's own level, if they
        // ever named one, is kept so Alt+5 still has somewhere to go back to.
        _numberingOverrides[document.Id] = new DocumentNumbering(
            HeadingNumbering.Off, ChosenNumberingFor(document.Id), Automatic: true);

        ActiveHeadingNumbering = HeadingNumbering.Off;

        if (!await ApplyHeadingRewriteAsync(document.Id, result).ConfigureAwait(true))
        {
            return;
        }

        StatusText = RewriteStatus(
            result.Changed == 1 ? "Numbered 1 heading" : $"Numbered {result.Changed} headings",
            result);
    }

    /// <summary>
    /// Takes the author's hard-coded section numbers out of the heading text.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRewriteContent))]
    private async Task RemoveHeadingNumbersAsync()
    {
        if (_workspace.Active is not { } document || _host is null)
        {
            return;
        }

        HeadingNumberDetector.Scan scan = HeadingNumberRewriter.Read(document.Text);

        if (!scan.IsNumbered)
        {
            // Said plainly, because the other reading of a command that does nothing is that it
            // is broken. A document whose headings merely open with digits lands here.
            StatusText = "Nothing to remove: this document does not number its own headings";

            return;
        }

        // Destructive, so Cancel takes the Enter key: this rewrites heading text the user did
        // not write, and a document whose numbering was recognized wrongly loses words rather
        // than numbers. Ctrl+Z is the safety net, but it is a worse one than not doing it.
        ConfirmResult answer = await _dialogs.ConfirmAsync(
            "Remove heading numbers?",
            RemovalSummary(scan),
            "Remove",
            destructivePrimary: true).ConfigureAwait(true);

        if (answer != ConfirmResult.Primary)
        {
            return;
        }

        HeadingNumberRewriter.Result result = HeadingNumberRewriter.Remove(document.Text);

        if (result.IsUnchanged)
        {
            StatusText = "Nothing to change: these headings carry no numbers";

            return;
        }

        // The author's numbers are gone, so Marqora's can take the job back: the entry is
        // dropped rather than set, which returns the document to the preference. Dropping it is
        // not the same as writing the preference's value into it - see HeadingNumbers.Effective.
        _numberingOverrides.Remove(document.Id);
        RefreshHeadingNumbersState();

        if (!await ApplyHeadingRewriteAsync(document.Id, result).ConfigureAwait(true))
        {
            return;
        }

        StatusText = RewriteStatus(
            result.Changed == 1
                ? "Removed the number from 1 heading"
                : $"Removed the numbers from {result.Changed} headings",
            result);
    }

    /// <summary>
    /// One line about what a heading rewrite did, including the links it moved and the ones it
    /// deliberately would not guess at.
    ///
    /// The uncertain count is said out loud rather than swallowed. A heading carrying a link or
    /// its own emphasis has an anchor the rewriter cannot work out from the source text, so
    /// anything pointing at it was left alone - and a reader who is not told that has no reason
    /// to look.
    /// </summary>
    private static string RewriteStatus(string done, HeadingNumberRewriter.Result result)
    {
        string moved = result.LinksMoved switch
        {
            0 => string.Empty,
            1 => " and moved 1 link",
            _ => $" and moved {result.LinksMoved} links",
        };

        string check = result.UncertainHeadings switch
        {
            0 => string.Empty,
            1 => " One heading carries a link or formatting of its own, so check anything that "
                + "points at it.",
            _ => $" {result.UncertainHeadings} headings carry links or formatting of their own, "
                + "so check anything that points at them.",
        };

        return $"{done}{moved}.{check} Ctrl+Z undoes it";
    }

    /// <summary>
    /// What the removal is about to do, in the words of the document itself.
    ///
    /// Three examples rather than a list: the point is to show that the right thing was
    /// recognized, which three lines do as well as forty. The headings left alone are counted
    /// rather than shown, because they are the ones nothing happens to.
    /// </summary>
    private static string RemovalSummary(HeadingNumberDetector.Scan scan)
    {
        string[] examples =
        [
            .. scan.Headings
                .Where((_, i) => scan.Numbered[i])
                .Take(3)
                .Select(h => $"    “{h.Text}”  →  “{h.Title}”"),
        ];

        int numbered = scan.NumberedCount;

        // Only the headings that open with a number and keep it. One with no number at all
        // keeps what it has too, but saying it was a year would be describing a number it
        // never had.
        int untouched = scan.Headings.Where((h, i) => h.Prefix is not null && !scan.Numbered[i]).Count();

        string headline = numbered == scan.Headings.Count
            ? $"All {numbered} headings will change:"
            : $"{numbered} of {scan.Headings.Count} headings will change:";

        string kept = untouched switch
        {
            0 => string.Empty,
            1 => "\n\n1 heading keeps what it has: its leading number is not the one the count "
                + "would have given it, so it is a year or a quantity rather than a section number.",
            _ => $"\n\n{untouched} headings keep what they have: their leading numbers are not the "
                + "ones the count would have given them, so they are years or quantities rather "
                + "than section numbers.",
        };

        // Said in the same words as the numbering dialog, deliberately. The two commands are
        // inverses and carry exactly the same risk to anything linking in from outside: one
        // turns "#scope" into "#1--scope" and the other turns it back.
        return $"{headline}\n\n{string.Join('\n', examples)}{kept}\n\n"
            + "Removing a number changes the anchor that heading answers to. Links inside this "
            + "document are moved to match, but a link from anywhere else - another document, a "
            + "wiki page, a bookmark - still points at the old anchor and will stop resolving.\n\n"
            + "Ctrl+Z takes the whole thing back in one step.";
    }

    /// <summary>
    /// Pushes a rewritten document into the editor, the way a reformat does.
    /// </summary>
    /// <returns>False when something went wrong and the document was left alone.</returns>
    private async Task<bool> ApplyHeadingRewriteAsync(Guid documentId, HeadingNumberRewriter.Result result)
    {
        if (_host is null)
        {
            return false;
        }

        // Ahead of both halves below. The buffer would turn this away on its own, but the
        // editor is written to as well, and doing one without the other leaves them holding
        // different documents.
        if (RefuseIfReadOnly(documentId, "renumbering"))
        {
            return false;
        }

        try
        {
            _workspace.ApplyEdit(documentId, result.Text);

            RenderedMarkdown rendered = await RenderAsync(documentId, result.Text).ConfigureAwait(true);
            await _host.ReplaceTextAsync(documentId, result.Text, rendered).ConfigureAwait(true);

            await PublishChecksAsync(
                documentId, result.Text, _workspace.Find(documentId)?.Path, rendered).ConfigureAwait(true);

            return true;
        }
        catch (Exception ex)
        {
            // Same promise the formatter makes: a fault in here must never cost the user their
            // document.
            _logger.LogError(ex, "Rewriting heading numbers failed; the document was left unchanged.");

            await _dialogs.ShowMessageAsync(
                "Could not change the heading numbers",
                "Something went wrong, so the document was left alone.").ConfigureAwait(true);

            return false;
        }
    }

    /// <summary>
    /// Stands Marqora's numbering down for a document that numbers its own headings.
    ///
    /// Runs when a document is opened and when one is replaced from disk, and at no other time.
    /// Not on a keystroke, deliberately: a reader halfway through typing "# 1" has not turned
    /// their document into a numbered one, and numbering that flickered while they typed would
    /// be worse than the problem this solves.
    ///
    /// Never overrules a reader. An entry they made is left exactly as it is, which is what
    /// keeps View, Heading Numbers the last word on any document they disagree about.
    /// </summary>
    private void ApplyDocumentNumberingDefault(MarkdownDocument document, bool reloaded)
    {
        if (!_settings.Current.NumberingDefersToDocument)
        {
            return;
        }

        if (_numberingOverrides.TryGetValue(document.Id, out DocumentNumbering existing))
        {
            // A reader's answer stands. The app's own answer was a reading of content that has
            // just been replaced, so on a reload it is dropped and taken again.
            if (!existing.Automatic || !reloaded)
            {
                return;
            }

            _numberingOverrides.Remove(document.Id);
        }

        if (!HeadingNumberRewriter.Read(document.Text).IsNumbered)
        {
            return;
        }

        _numberingOverrides[document.Id] =
            new DocumentNumbering(HeadingNumbering.Off, Chosen: null, Automatic: true);
    }

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomInAsync() => ApplyZoomAsync(new ZoomLevel(ActiveZoomPercent).In());

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomOutAsync() => ApplyZoomAsync(new ZoomLevel(ActiveZoomPercent).Out());

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomResetAsync() => ApplyZoomAsync(ZoomLevel.Normal);

    private async Task ApplyZoomAsync(ZoomLevel zoom)
    {
        ActiveZoomPercent = zoom.Percent;
        PersistZoom(ActivePane, zoom.Percent);

        if (_host is not null)
        {
            await _host.SetZoomAsync(ActivePane, zoom).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>Zooms both panes together, keeping a side-by-side reading balanced.</summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomBothInAsync() => ApplyZoomBothAsync(1);

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomBothOutAsync() => ApplyZoomBothAsync(-1);

    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private Task ZoomBothResetAsync() => ApplyZoomBothAsync(0);

    private async Task ApplyZoomBothAsync(int direction)
    {
        AppSettings current = _settings.Current;

        ZoomLevel source = Step(new ZoomLevel(current.SourceZoomPercent), direction);
        ZoomLevel preview = Step(new ZoomLevel(current.PreviewZoomPercent), direction);

        _settings.Update(s => s with
        {
            SourceZoomPercent = source.Percent,
            PreviewZoomPercent = preview.Percent,
        });

        ActiveZoomPercent = ActivePane == EditorPane.Source ? source.Percent : preview.Percent;

        if (_host is not null)
        {
            await _host.SetZoomAsync(EditorPane.Source, source).ConfigureAwait(true);
            await _host.SetZoomAsync(EditorPane.Preview, preview).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();

        static ZoomLevel Step(ZoomLevel from, int direction) => direction switch
        {
            > 0 => from.In(),
            < 0 => from.Out(),
            _ => ZoomLevel.Normal,
        };
    }

    /*
        Each of the View menu's toggles is split in two: a command, which flips the value and
        then puts the keyboard back in the document, and a setter, which only does the work.

        The preferences dialog drives the setters. It has to: the focus restore exists for a
        menu item, which hands the keyboard back as it closes, and running it while a modal
        dialog is open would post focus into the WebView behind that dialog - so the next key
        the user pressed would be typed into the document rather than into the preferences
        they were still editing.

        The setters are also idempotent, which the commands are not. A checkbox reports its
        state on every change, including the ones the dialog itself made when it was
        populated, and a toggle would invert those back.
    */

    [RelayCommand(CanExecute = nameof(CanToggleScrollSync))]
    private async Task ToggleScrollSyncAsync()
    {
        await SetScrollSyncAsync(!ScrollSyncEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Keeping two panes together means something only while two are showing. Asked by the
    /// toolbar button and the View menu alike; Preferences sets the same thing at any time.
    /// </summary>
    private bool CanToggleScrollSync() => HasDocument && IsSplitView;

    public async Task SetScrollSyncAsync(bool enabled)
    {
        if (ScrollSyncEnabled == enabled)
        {
            return;
        }

        ScrollSyncEnabled = enabled;
        _settings.Update(s => s with { ScrollSyncEnabled = enabled });

        if (_host is not null)
        {
            await _host.SetScrollSyncAsync(enabled).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ToggleWordWrapAsync()
    {
        await SetWordWrapAsync(!WordWrapEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    public async Task SetWordWrapAsync(bool enabled)
    {
        if (WordWrapEnabled == enabled)
        {
            return;
        }

        WordWrapEnabled = enabled;
        _settings.Update(s => s with { WordWrapEnabled = enabled });

        if (_host is not null)
        {
            await _host.SetWordWrapAsync(enabled).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ToggleLineNumbersAsync()
    {
        await SetLineNumbersAsync(!LineNumbersEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    public async Task SetLineNumbersAsync(bool enabled)
    {
        if (LineNumbersEnabled == enabled)
        {
            return;
        }

        LineNumbersEnabled = enabled;
        _settings.Update(s => s with { ShowLineNumbers = enabled });

        if (_host is not null)
        {
            await _host.SetLineNumbersAsync(enabled).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ToggleShowWhitespaceAsync()
    {
        await SetShowWhitespaceAsync(!ShowWhitespaceEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    public async Task SetShowWhitespaceAsync(bool enabled)
    {
        if (ShowWhitespaceEnabled == enabled)
        {
            return;
        }

        ShowWhitespaceEnabled = enabled;
        _settings.Update(s => s with { ShowWhitespace = enabled });

        if (_host is not null)
        {
            await _host.SetShowWhitespaceAsync(enabled).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Whether a file that changes on disk under an unmodified document is taken silently.
    ///
    /// Off means every external change waits to be looked at, clean buffer or not. The setting
    /// has existed since before the change banner did, defaulted on, and appeared in no menu -
    /// a setting nobody could reach.
    /// </summary>
    [RelayCommand]
    private void ToggleReloadOnExternalChange()
    {
        SetReloadOnExternalChange(!ReloadOnExternalChangeEnabled);

        RestoreDocumentFocusAfterChrome();
    }

    public void SetReloadOnExternalChange(bool enabled)
    {
        if (ReloadOnExternalChangeEnabled == enabled)
        {
            return;
        }

        ReloadOnExternalChangeEnabled = enabled;
        _settings.Update(s => s with { ReloadOnExternalChange = enabled });
    }

    /// <summary>
    /// Turns the squiggles on and off. Switching them off clears every tab at once, rather
    /// than leaving stale marks on the ones not currently in front.
    /// </summary>
    [RelayCommand]
    private async Task ToggleDiagnosticsAsync()
    {
        await ApplyDiagnosticsToggleAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private Task ApplyDiagnosticsToggleAsync() => SetDiagnosticsAsync(!DiagnosticsEnabled);

    public async Task SetDiagnosticsAsync(bool enabled)
    {
        if (DiagnosticsEnabled == enabled)
        {
            return;
        }

        DiagnosticsEnabled = enabled;
        _settings.Update(s => s with { ShowDiagnostics = enabled });

        // With underlining off, the count would be describing marks nobody is drawing - and
        // turning it back on re-checks only the document in front, so a number kept from before
        // would outlive the check that produced it and speak for a tab nothing had looked at.
        // Forgetting them means an unchecked document says nothing, which is the truth.
        if (!enabled)
        {
            _blockedImageCounts.Clear();
        }

        RefreshBlockedImagesMenuText();

        if (_host is null)
        {
            return;
        }

        if (!DiagnosticsEnabled)
        {
            await _host.ClearDiagnosticsAsync().ConfigureAwait(true);
            await _host.ClearLinkFindingsAsync().ConfigureAwait(true);

            return;
        }

        // Back on: the active document has not changed, so nothing would re-publish it. Only the
        // diagnostics half, deliberately - spelling has its own switch and is not being asked
        // about here.
        if (_workspace.Active is { } document)
        {
            RenderedMarkdown rendered = await RenderAsync(document.Id, document.Text).ConfigureAwait(true);

            await PublishDiagnosticsAsync(document.Id, document.Text, document.Path, rendered).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Turns the marks on pictures that will not appear on and off.
    /// </summary>
    [RelayCommand]
    private async Task ToggleBlockedImagesAsync()
    {
        await SetBlockedImagesAsync(!BlockedImagesEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Turns the blocked-image marks on or off and remembers the choice.
    ///
    /// Nothing is cleared first, and every open document is re-checked rather than only the one in
    /// front. These findings ride in the same list as the dead links, so clearing would take those
    /// with them, and re-checking only the active tab would leave the others wearing marks the
    /// setting has just withdrawn - visible the moment somebody switches tab, with nothing to
    /// re-check them until an edit. A dozen re-renders on a menu click is not a cost worth
    /// counting; the same loop already runs whenever the shell becomes ready.
    ///
    /// The early return matters - <see cref="PreferencesViewModel"/> calls every setter
    /// unconditionally when Cancel or Restore Defaults puts the old settings back.
    /// </summary>
    public async Task SetBlockedImagesAsync(bool enabled)
    {
        if (BlockedImagesEnabled == enabled)
        {
            return;
        }

        BlockedImagesEnabled = enabled;
        _settings.Update(s => s with { ShowBlockedImages = enabled });

        // Off takes the number off the menu at once, rather than at the end of the re-check
        // below - and that re-check does not happen at all when underlining is off.
        RefreshBlockedImagesMenuText();

        // With underlining off altogether nothing is drawn, and turning it back on re-checks
        // everything anyway.
        if (_host is null || !DiagnosticsEnabled)
        {
            return;
        }

        foreach (MarkdownDocument document in _workspace.Documents)
        {
            RenderedMarkdown rendered = await RenderAsync(document.Id, document.Text).ConfigureAwait(true);

            await PublishDiagnosticsAsync(document.Id, document.Text, document.Path, rendered).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Turns the misspelling squiggles on and off. Switching them off clears every tab at once,
    /// rather than leaving stale marks on the ones not currently in front.
    /// </summary>
    [RelayCommand]
    private async Task ToggleSpellCheckAsync()
    {
        await SetSpellCheckAsync(!SpellCheckEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Turns spell checking on or off and remembers the choice. Driven by the View menu, F7 and
    /// the preferences dialog.
    /// </summary>
    public async Task SetSpellCheckAsync(bool enabled)
    {
        if (SpellCheckEnabled == enabled)
        {
            return;
        }

        SpellCheckEnabled = enabled;
        _settings.Update(s => s with { SpellCheckEnabled = enabled });

        if (_host is null)
        {
            return;
        }

        if (!SpellCheckEnabled)
        {
            await _host.ClearSpellingAsync().ConfigureAwait(true);

            return;
        }

        if (_workspace.Active is { } document)
        {
            await PublishSpellingAsync(document.Id, document.Text).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Runs both families of check over one render and publishes what each found.
    ///
    /// One call site rather than two scattered everywhere, because they ride the same debounce
    /// and the same render. They stay independent inside it: each is gated on its own switch,
    /// publishes under its own marker owner, and one failing does not stop the other.
    /// </summary>
    private async Task PublishChecksAsync(
        Guid documentId,
        string text,
        string? path,
        RenderedMarkdown rendered)
    {
        await PublishDiagnosticsAsync(documentId, text, path, rendered).ConfigureAwait(true);
        await PublishSpellingAsync(documentId, text).ConfigureAwait(true);
    }

    /// <summary>
    /// Lets the tracker reconcile this session's pasted images with what the document now says.
    ///
    /// Rides the same debounce as the checks rather than running on every keystroke, which also
    /// gives the grace period the feature needs: a reference being retyped a character at a time
    /// should not recycle a file between two of them.
    /// </summary>
    /// <summary>
    /// Empties the folder holding images whose pastes were undone. Clean shutdown only.
    /// </summary>
    public void DiscardRecycledImages() => _pastedImages.CleanUp();

    /// <summary>
    /// Offers to bring a document's images with it after a Save As, and repoints the references
    /// if the answer is yes.
    ///
    /// This is the bill for keeping images in a folder named after the document, and it is
    /// worth paying: a Save As to another folder otherwise leaves every picture behind with no
    /// warning, which is the sort of thing found weeks later by a reader rather than the author.
    ///
    /// Asked rather than done. Copying files into a folder the user has just chosen is not
    /// something to do on their behalf without saying so, and someone deliberately splitting a
    /// document away from its images has a right to that answer.
    ///
    /// Copied rather than moved: the document that was there before may still be open, may still
    /// be referenced by something else, and is not this operation's to empty.
    /// </summary>
    private async Task CarryAssetsAsync(Guid id, IReadOnlyList<AssetMove> moves)
    {
        if (moves.Count == 0)
        {
            return;
        }

        string question = moves.Count == 1
            ? "This document has an image beside it. Copy it to the new location and point the "
              + "document at the copy?"
            : $"This document has {moves.Count} images beside it. Copy them to the new location "
              + "and point the document at the copies?";

        ConfirmResult answer = await _dialogs.ConfirmAsync(
            "Bring the images along?",
            question,
            primaryText: "Copy Images",
            secondaryText: "Leave Them").ConfigureAwait(true);

        if (answer != ConfirmResult.Primary)
        {
            // The references are left exactly as they are, so the link check will underline the
            // ones that no longer resolve. Saying nothing and leaving them silently broken is
            // the outcome this whole feature exists to avoid.
            StatusText = "Images left where they were";

            return;
        }

        int copied = 0;

        try
        {
            copied = await Task.Run(() => CopyAssets(moves)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not copy images for {DocumentId}.", id);

            await _dialogs.ShowMessageAsync("Could not copy the images", ex.Message).ConfigureAwait(true);

            return;
        }

        if (copied == 0)
        {
            return;
        }

        // Only the references whose files actually arrived are repointed, so a partial copy
        // leaves the rest pointing at files that are still really there.
        IReadOnlyList<AssetMove> landed = [.. moves.Where(m => File.Exists(m.TargetPath))];

        if (_workspace.Find(id) is { } document)
        {
            string rewritten = AssetRelocation.Rewrite(document.Text, landed);

            if (!string.Equals(rewritten, document.Text, StringComparison.Ordinal)
                && _host is not null)
            {
                RenderedMarkdown rendered = await RenderAsync(id, rewritten).ConfigureAwait(true);

                // ReplaceTextAsync rather than a reset, so this lands as one undoable edit and
                // Ctrl+Z takes the whole relocation back the way a reformat does.
                await _host.ReplaceTextAsync(id, rewritten, rendered).ConfigureAwait(true);
            }
        }

        StatusText = copied == 1 ? "Copied 1 image" : $"Copied {copied} images";
    }

    /// <summary>Copies each planned image, never overwriting anything already at the target.</summary>
    private int CopyAssets(IReadOnlyList<AssetMove> moves)
    {
        int copied = 0;

        foreach (AssetMove move in moves)
        {
            if (!File.Exists(move.SourcePath) || File.Exists(move.TargetPath))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(move.TargetPath)!);
            File.Copy(move.SourcePath, move.TargetPath);

            copied++;
        }

        _logger.LogInformation("Copied {Copied} of {Planned} images with the document.", copied, moves.Count);

        return copied;
    }

    private async Task ReviewPastedImagesAsync(Guid documentId, string text)
    {
        if (_workspace.Find(documentId) is not { } document)
        {
            return;
        }

        // Every other open document, because two documents in one folder can point at the same
        // image and the second one's claim on it is as good as the first's.
        IReadOnlyList<string> others =
        [
            .. _workspace.Documents
                .Where(d => d.Id != documentId)
                .Select(d => d.Text),
        ];

        PastedImageReview review = await _pastedImages
            .ReviewAsync(documentId, text, document.SavedText, others)
            .ConfigureAwait(true);

        // Said out loud, because otherwise this feature is invisible in both directions: a file
        // quietly taken away looks like nothing happened, and a file that should have gone and
        // could not looks exactly the same. The undo is the moment to say which.
        if (review.Failed > 0)
        {
            StatusText = "Could not remove the image the undo took out";
        }
        else if (review.Recycled > 0)
        {
            StatusText = review.Recycled == 1
                ? "Removed the image that paste added"
                : $"Removed {review.Recycled} images those pastes added";
        }
        else if (review.Restored > 0)
        {
            StatusText = review.Restored == 1
                ? "Brought the image back"
                : $"Brought {review.Restored} images back";
        }
    }

    /// <summary>
    /// Checks a document's prose and sends the misspellings to the editor.
    ///
    /// Takes only the text: unlike the document checks, spelling needs nothing from the render.
    /// It is on the same debounce all the same, because it is the same keystroke that invalidates
    /// both, and the analyzer's per-line cache means a keystroke re-checks one line.
    /// </summary>
    private async Task PublishSpellingAsync(Guid documentId, string text)
    {
        if (_host is null || !SpellCheckEnabled)
        {
            return;
        }

        try
        {
            IReadOnlyList<SpellingIssue> found =
                await Task.Run(() => _spelling.Check(text)).ConfigureAwait(true);

            await _host.SetSpellingAsync(documentId, found).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Spell checking is a convenience. Failing at it must not disturb editing.
            _logger.LogError(ex, "Could not spell check document {DocumentId}.", documentId);
        }
    }

    /// <summary>Whether Windows has a dictionary to check against. See ISpellingAnalyzer.</summary>
    public bool SpellCheckAvailable => _spelling.IsAvailable;

    /// <summary>How many suggestions the right-click menu should offer. See AppSettings.</summary>
    public int SpellSuggestionCount => _settings.Current.SpellSuggestionCount;

    /// <summary>
    /// Accepts a word permanently, and clears its squiggles everywhere.
    ///
    /// The re-check costs no calls to the spell engine at all. The analyzer's cache holds what
    /// the engine said about each line rather than what survived the filter, so a new word only
    /// changes the filter - which is what makes this feel instant even on a large document.
    /// </summary>
    public async Task AddToDictionaryAsync(string word)
    {
        ArgumentNullException.ThrowIfNull(word);

        try
        {
            // No re-check here: adding raises Changed, and OnDictionaryChanged does it. One
            // path, so a word that arrives any other way - an import, or the file being edited
            // in Marqora and saved - clears its squiggles just the same.
            await _dictionary.AddAsync(word).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not add {Word} to the dictionary.", word);
        }
    }

    /// <summary>
    /// The word list changed - a word added here, an import, or the file edited outside and
    /// noticed by the watcher.
    ///
    /// Posted to the UI thread because the watcher raises this from a pool thread, and what
    /// follows talks to the preview host.
    /// </summary>
    private void OnDictionaryChanged(object? sender, EventArgs e) =>
        _ui.Post(() => _ = RepublishSpellingAsync());

    /// <summary>
    /// Re-checks every open document, for when the word list has changed rather than the text.
    ///
    /// All of them, not just the one in front: a word accepted here is accepted everywhere, and
    /// a background tab left carrying a squiggle for it would be wrong the moment it was brought
    /// forward. Markers hang off each document's model, so none of them has to be activated.
    /// </summary>
    private async Task RepublishSpellingAsync()
    {
        if (_host is null || !SpellCheckEnabled)
        {
            return;
        }

        foreach (MarkdownDocument document in _workspace.Documents)
        {
            await PublishSpellingAsync(document.Id, document.Text).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// What the misspelled word might have been, best first.
    ///
    /// Called on the UI thread while the context menu is being fitted, which is why the analyzer
    /// caches by word: the first right-click on a given misspelling costs a few milliseconds and
    /// every one after it costs nothing.
    /// </summary>
    public IReadOnlyList<string> SuggestionsFor(SpellingHit hit)
    {
        if (!SpellCheckEnabled)
        {
            return [];
        }

        try
        {
            return _spelling.Suggest(hit.Word);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not suggest a correction for {Word}.", hit.Word);

            return [];
        }
    }

    /// <summary>
    /// What the author probably meant by a link that leads nowhere.
    ///
    /// Worked out when the menu opens rather than when the document is checked, exactly as
    /// spelling suggestions are and for the same reason: this costs a folder listing, and doing
    /// it for every dead link on every keystroke would be hundreds of them to fill a menu that
    /// is opened once.
    ///
    /// An anchor is answered from the headings already in hand. A file is answered from the
    /// document's own folder, which is also the only place a relative link is allowed to point -
    /// so a candidate that cannot be offered is a candidate that would not have worked.
    /// </summary>
    public IReadOnlyList<string> SuggestionsFor(LinkFindingHit hit)
    {
        // A picture that will not appear is not a misspelled path, so "did you mean" has nothing
        // to offer: the address is exactly what the author meant, and the file it names is either
        // on a web server or a folder away. What these want is on the menu below - open it, copy
        // it in, replace it - and a list of near-miss filenames beside those would be noise.
        if (hit.Kind is LinkFindingKind.RemoteMedia or LinkFindingKind.OutsideFolder)
        {
            return [];
        }

        try
        {
            IReadOnlyList<string> candidates = hit.Kind == LinkFindingKind.DeadAnchor
                ? _lastAnchors
                : NeighbouringFiles();

            return LinkSuggestions.For(hit.Url, candidates, MaximumLinkSuggestions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed is a menu with no suggestions in it, which is a
            // perfectly good menu. It is not a reason to fail the click.
            _logger.LogWarning(ex, "Could not gather suggestions for {Url}.", hit.Url);

            return [];
        }
    }

    /// <summary>
    /// Puts a suggestion in place of the dead target, leaving the rest of the reference alone.
    ///
    /// Only the target is replaced, not the whole reference: the label an author wrote is theirs,
    /// and "[the release notes](v3.md)" should not become "[v2.md](v2.md)" because the file was
    /// renamed. The text is re-read from the document rather than rebuilt from the finding, so
    /// whatever has been typed since the check ran survives.
    /// </summary>
    public async Task RepointLinkAsync(LinkFindingHit hit, string target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (_host is null || _workspace.Active is not { Id: var documentId, Text: { } text })
        {
            return;
        }

        if (RefuseActiveIfReadOnly("repointing the link"))
        {
            return;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        if (hit.Line < 0 || hit.Line >= lines.Length)
        {
            return;
        }

        if (TargetSpanOf(lines[hit.Line], hit) is not { } span)
        {
            return;
        }

        var range = new TextRange(
            new TextPosition(hit.Line, span.Start),
            new TextPosition(hit.Line, span.End));

        await _host.ApplyEditsAsync(new EditResult([new TextEdit(range, target)], null), documentId)
            .ConfigureAwait(true);

        StatusText = $"Pointed at {target}";
    }

    /// <summary>
    /// The diagram around a source line, for the source pane's Diagram Layout submenu.
    ///
    /// InDiagram is false when the line is not in a mermaid fence, and the submenu is then not
    /// shown at all. Current is null when it is, but the diagram's type has no direction - a
    /// sequence diagram, a Gantt chart - and the submenu is then shown grayed, so it is in the
    /// same place on every diagram. See <see cref="DiagramLayout"/>.
    /// </summary>
    public (bool InDiagram, DiagramDirection? Current) DiagramLayoutAt(int line)
    {
        if (line < 0 || _workspace.Active is not { Text: { } text })
        {
            return (false, null);
        }

        string[] lines = SourceLines(text);

        return DiagramLayout.FenceAt(lines, line) is { } fence
            ? (true, DiagramLayout.Current(lines, fence.Open, fence.Close))
            : (false, null);
    }

    /// <summary>
    /// Turns the diagram around a source line to run the way chosen, by rewriting the direction
    /// its definition gives - the diagram's own, never a subgraph's.
    ///
    /// The text is read again here rather than trusted from when the menu opened, as the link
    /// repairs above do. One edit, so one Ctrl+Z takes it back.
    /// </summary>
    public async Task SetDiagramDirectionAsync(int line, DiagramDirection want)
    {
        if (_host is null || _workspace.Active is not { Id: var documentId, Text: { } text })
        {
            return;
        }

        if (RefuseActiveIfReadOnly("changing the diagram's layout"))
        {
            return;
        }

        string[] lines = SourceLines(text);

        if (DiagramLayout.FenceAt(lines, line) is not { } fence
            || DiagramLayout.EditFor(lines, fence.Open, fence.Close, want) is not { } edit)
        {
            return;
        }

        // A new direction line goes in at the end of the header, carrying its own newline; the
        // shell turns that into the document's own line ending.
        TextEdit change = edit.InsertsLine
            ? new TextEdit(
                new TextRange(
                    new TextPosition(edit.Line, lines[edit.Line].Length),
                    new TextPosition(edit.Line, lines[edit.Line].Length)),
                "\n" + edit.Text)
            : new TextEdit(
                new TextRange(new TextPosition(edit.Line, edit.Start), new TextPosition(edit.Line, edit.End)),
                edit.Text);

        await _host.ApplyEditsAsync(new EditResult([change], null), documentId).ConfigureAwait(true);

        StatusText = want == DiagramDirection.TopToBottom
            ? "Diagram laid out top to bottom"
            : "Diagram laid out left to right";
    }

    private static string[] SourceLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>
    /// Which way the diagram at the caret runs, for Format > Diagram Layout: null when the caret
    /// is not in a diagram, or is in one whose type has no direction. The right-click menu asks
    /// <see cref="DiagramLayoutAt"/> about the pointer instead; both end at DiagramLayout.
    /// </summary>
    public DiagramDirection? CaretDiagramDirection { get; private set; }

    /// <summary>Whether Format > Diagram Layout can act: a diagram with a direction, on a document that can be written.</summary>
    public bool CanSetDiagramLayout => CaretDiagramDirection is not null && !ActiveTabIsReadOnly;

    public bool IsCaretDiagramTopToBottom => CaretDiagramDirection == DiagramDirection.TopToBottom;

    public bool IsCaretDiagramLeftToRight => CaretDiagramDirection == DiagramDirection.LeftToRight;

    /// <summary>
    /// The text the caret's diagram and numbered list were last read from, and its lines. Moving
    /// the caret without typing then reuses the lines rather than splitting the whole document
    /// again.
    /// </summary>
    private string? _caretSource;

    private string[] _caretSourceLines = [];

    private string[] CaretSourceLines(string text)
    {
        if (!ReferenceEquals(text, _caretSource))
        {
            _caretSource = text;
            _caretSourceLines = SourceLines(text);
        }

        return _caretSourceLines;
    }

    /// <summary>
    /// Reads the diagram at the caret again and announces all four properties whether or not
    /// they changed - the reason <see cref="UpdateMarkState"/> gives. A radio item flips itself
    /// the moment it is clicked, and a binding that is only pushed on a real change would leave
    /// it showing a choice the document never took.
    /// </summary>
    private void RefreshCaretDiagram()
    {
        DiagramDirection? current = null;

        if (_workspace.Active is { Text: { } text })
        {
            string[] lines = CaretSourceLines(text);

            if (DiagramLayout.FenceAt(lines, CursorLine - 1) is { } fence)
            {
                current = DiagramLayout.Current(lines, fence.Open, fence.Close);
            }
        }

        CaretDiagramDirection = current;

        OnPropertyChanged(nameof(CaretDiagramDirection));
        OnPropertyChanged(nameof(CanSetDiagramLayout));
        OnPropertyChanged(nameof(IsCaretDiagramTopToBottom));
        OnPropertyChanged(nameof(IsCaretDiagramLeftToRight));
        SetDiagramLayoutCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Format > Diagram Layout: turns the diagram at the caret.</summary>
    [RelayCommand(CanExecute = nameof(CanSetDiagramLayout))]
    private Task SetDiagramLayoutAsync(string? direction) =>
        Enum.TryParse(direction, out DiagramDirection want)
            ? SetDiagramDirectionAsync(CursorLine - 1, want)
            : Task.CompletedTask;

    /// <summary>
    /// Which characters on the line are the address, for a repair that is about to replace them.
    ///
    /// Two shapes, and they are told apart by looking rather than by carrying a flag across the
    /// bridge. A markdown reference is underlined end to end - "![alt](x.png)" - so the address
    /// has to be found inside it, which <see cref="LinkTargetSpan"/> does by working backwards
    /// from the closing bracket. A picture written as "&lt;img src="x.png"&gt;" is underlined on the
    /// address alone, because a tag can carry two of them; there the marked span already is the
    /// answer, and LinkTargetSpan would find no brackets and give up.
    ///
    /// Null when the line no longer holds what the decoration says it does, which is a reason to
    /// do nothing rather than a reason to edit blindly.
    /// </summary>
    private static (int Start, int End)? TargetSpanOf(string line, LinkFindingHit hit)
    {
        if (hit.Start >= 0
            && hit.End <= line.Length
            && hit.End > hit.Start
            && line.AsSpan(hit.Start, hit.End - hit.Start).SequenceEqual(hit.Url))
        {
            return (hit.Start, hit.End);
        }

        return LinkTargetSpan.Find(line, hit.Start, hit.End);
    }

    /// <summary>
    /// Takes the whole reference out - the label, the brackets and the target.
    ///
    /// The honest answer when the thing is simply gone. The range is the decoration's, so it is
    /// exactly what was underlined however much the line has been edited since.
    /// </summary>
    public async Task RemoveLinkAsync(LinkFindingHit hit)
    {
        if (_host is null || _workspace.Active is not { Id: var documentId })
        {
            return;
        }

        if (RefuseActiveIfReadOnly("removing the link"))
        {
            return;
        }

        var range = new TextRange(
            new TextPosition(hit.Line, hit.Start),
            new TextPosition(hit.Line, hit.End));

        await _host.ApplyEditsAsync(new EditResult([new TextEdit(range, string.Empty)], null), documentId)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Opens a picture's web address in the browser.
    ///
    /// The honest answer to a reference this app will not fetch: it cannot show you the picture,
    /// so it takes you to it. No network call happens here - the shell is launched, exactly as
    /// the About box launches Explorer, and whether anything is fetched is then the browser's
    /// business and the reader's choice.
    /// </summary>
    public Task OpenBlockedImageAsync(LinkFindingHit hit) =>
        ExternalLink.OpenAsync(hit.Url, _logger);

    /// <summary>Puts a picture's address on the clipboard.</summary>
    public void CopyBlockedImageAddress(LinkFindingHit hit)
    {
        if (ClipboardText.Set(hit.Url, _logger))
        {
            StatusText = "Address copied";
        }
    }

    /// <summary>
    /// Copies a picture that lives elsewhere on this machine in beside the document, and points
    /// the reference at its new home.
    ///
    /// The best repair in the set, and the only one that fixes the problem outright: afterwards
    /// the picture appears, the document can be moved or sent without losing it, and nothing went
    /// near the network to achieve it.
    /// </summary>
    public async Task CopyBlockedImageInAsync(LinkFindingHit hit)
    {
        string? source = MediaTarget.LocalPathOf(hit.Url)
            ?? ResolveOutsideFolder(hit.Url);

        if (source is null)
        {
            return;
        }

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(source).ConfigureAwait(true);

            await PlaceImageAsync(hit, bytes, Path.GetFileName(source)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read {Path} to copy it in.", source);

            await _dialogs.ShowMessageAsync("Could not read that image", ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>Replaces a picture that will not appear with one the reader picks off the disk.</summary>
    public async Task ReplaceBlockedImageAsync(LinkFindingHit hit)
    {
        string? picked = await _fileDialogs.PickImportFileAsync(
            "Replace Image",
            "Images",
            [.. ImageFileTypes.AllowedExtensions]).ConfigureAwait(true);

        if (picked is null)
        {
            return;
        }

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(picked).ConfigureAwait(true);

            await PlaceImageAsync(hit, bytes, Path.GetFileName(picked)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read {Path}.", picked);

            await _dialogs.ShowMessageAsync("Could not read that image", ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Replaces a picture that will not appear with whatever is on the clipboard.
    ///
    /// This is the closest thing to fetching a remote image that the app offers, and it is a very
    /// deliberate distance: the reader opens the address in their own browser, copies the picture
    /// there, and hands Marqora the bytes. They did the fetching, with their own browser and their
    /// own sign-in, and they saw what they were getting.
    /// </summary>
    public async Task PasteOverBlockedImageAsync(LinkFindingHit hit)
    {
        AppSettings settings = _settings.Current;

        IReadOnlyList<PastedImage> images = await ClipboardImage.ReadAsync(
            Clipboard.GetContent(),
            settings.LimitPastedImageWidth ? settings.MaxPastedImageWidth : null,
            settings.DownscaleImageFiles,
            _logger).ConfigureAwait(true);

        if (images.Count == 0)
        {
            await _dialogs.ShowMessageAsync(
                "No image on the clipboard",
                "Copy a picture first, then try again.").ConfigureAwait(true);

            return;
        }

        await PlaceImageAsync(hit, images[0].Bytes, images[0].SuggestedName).ConfigureAwait(true);
    }

    /// <summary>
    /// Whether this reference is markdown's own image syntax, and so can become a link by losing
    /// a character. A picture written as a tag cannot, and the menu does not offer it.
    /// </summary>
    public bool CanDemoteToLink(LinkFindingHit hit)
    {
        if (_workspace.Active is not { Text: { } text })
        {
            return false;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        if (hit.Line < 0 || hit.Line >= lines.Length)
        {
            return false;
        }

        string line = lines[hit.Line];

        return hit.Start >= 0
            && hit.End <= line.Length
            && hit.End > hit.Start
            && line.AsSpan(hit.Start).StartsWith("![", StringComparison.Ordinal);
    }

    /// <summary>
    /// Turns a picture that will not appear into an ordinary link to the same address.
    ///
    /// Frequently the correct edit rather than a workaround. A badge or an embedded video in a
    /// document Marqora will not fetch is, in practice, a link: writing it as one stops the
    /// document promising a picture it cannot deliver, and the mark goes away because the document
    /// is now right rather than because the rule was silenced.
    ///
    /// An empty label is filled with the host. "[](https://...)" is a link with nothing to click,
    /// which would trade one broken thing for another.
    /// </summary>
    public async Task DemoteBlockedImageToLinkAsync(LinkFindingHit hit)
    {
        if (_host is null || _workspace.Active is not { Id: var documentId, Text: { } text })
        {
            return;
        }

        if (RefuseActiveIfReadOnly("that"))
        {
            return;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        if (hit.Line < 0 || hit.Line >= lines.Length)
        {
            return;
        }

        string line = lines[hit.Line];

        if (hit.Start < 0 || hit.End > line.Length || hit.End <= hit.Start)
        {
            return;
        }

        string reference = line[hit.Start..hit.End];

        // Only markdown's own image syntax can become a link by dropping a character. A picture
        // written as a tag is a different edit, and not one to guess at.
        if (!reference.StartsWith("![", StringComparison.Ordinal))
        {
            return;
        }

        string demoted = reference.StartsWith("![]", StringComparison.Ordinal)
            ? $"[{HostOf(hit.Url)}]{reference[3..]}"
            : reference[1..];

        var range = new TextRange(
            new TextPosition(hit.Line, hit.Start),
            new TextPosition(hit.Line, hit.End));

        await _host.ApplyEditsAsync(new EditResult([new TextEdit(range, demoted)], null), documentId)
            .ConfigureAwait(true);

        StatusText = "Changed to a link";
    }

    /// <summary>
    /// Writes an image beside the document and points the reference at it.
    ///
    /// The shared tail of copying one in, picking one and pasting one - the same three routes
    /// <see cref="InsertImagesAsync"/> serves, doing the same work to the same folder, except that
    /// this one replaces an address instead of inserting a new reference.
    /// </summary>
    private async Task PlaceImageAsync(LinkFindingHit hit, ReadOnlyMemory<byte> bytes, string? suggestedName)
    {
        // Ahead of EnsureSavedForImagesAsync, which can put a Save As dialog on screen and
        // writes the picture to disk. Asking where to file an image for a document that will
        // not take the reference to it is a question with nothing behind it.
        if (RefuseActiveIfReadOnly("inserting the image"))
        {
            return;
        }

        if (await EnsureSavedForImagesAsync().ConfigureAwait(true) is not { } documentPath)
        {
            return;
        }

        ImageFolderMode mode = _settings.Current.ImageFolder;

        try
        {
            // Off the UI thread for the same reason the paste path is: a document in a
            // synchronized folder can make writing a few megabytes take a visible moment.
            string? reference = await Task.Run(() =>
                _assets.SaveAsync(documentPath, bytes, suggestedName, mode)).ConfigureAwait(true);

            if (reference is null)
            {
                await _dialogs.ShowMessageAsync(
                    "That file is not an image",
                    "Marqora reads the bytes rather than the name, and these are not a picture.")
                    .ConfigureAwait(true);

                return;
            }

            await RepointLinkAsync(hit, reference).ConfigureAwait(true);

            // The file has only just appeared, and completion should know about it at once.
            if (_workspace.Active?.Id is { } id)
            {
                await PublishLinkTargetsAsync(id, documentPath).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write an image beside {Path}.", documentPath);

            await _dialogs.ShowMessageAsync("Could not save the image", ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The full path a relative reference that escapes the document's folder actually names, for
    /// the repair that is about to read it.
    /// </summary>
    private string? ResolveOutsideFolder(string url)
    {
        if (_workspace.Active?.Path is not { } documentPath)
        {
            return null;
        }

        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(documentPath));

            if (folder is null)
            {
                return null;
            }

            string full = Path.GetFullPath(Path.Combine(
                folder,
                Uri.UnescapeDataString(url).Replace('/', Path.DirectorySeparatorChar)));

            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The host of a web address, for a link that would otherwise have nothing to click.</summary>
    private static string HostOf(string url)
    {
        string absolute = url.StartsWith("//", StringComparison.Ordinal) ? $"https:{url}" : url;

        return Uri.TryCreate(absolute, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0
            ? uri.Host
            : "link";
    }

    /// <summary>
    /// Pushes the completion candidates for one document, off the UI thread.
    ///
    /// Called when a tab is activated, after this app writes an asset - the file just created
    /// has to be completable immediately - and when a save moves the document to a new folder.
    /// Three cheap triggers and no watcher: a file another app drops into the folder while
    /// Marqora sits idle leaves the list one entry stale until the next tab switch, which is a
    /// smaller cost than watching a directory for the life of every open document.
    /// </summary>
    private async Task PublishLinkTargetsAsync(Guid documentId, string? documentPath)
    {
        if (_host is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<string> paths = documentPath is null
                ? []
                : await Task.Run(() => FilesNear(documentPath)).ConfigureAwait(true);

            await _host.SetLinkTargetsAsync(documentId, paths).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed means completion offers nothing, which is a
            // working editor with one convenience missing. Not worth disturbing anyone over.
            _logger.LogWarning(ex, "Could not list files near {Path}.", documentPath);
        }
    }

    /// <summary>
    /// Every file beside the active document that a relative link could point at, one level
    /// down as well, because that is where an assets or images folder sits.
    ///
    /// Capped: a document saved straight into a home directory or the root of a drive must not
    /// turn a right-click into a recursive walk.
    /// </summary>
    private IReadOnlyList<string> NeighbouringFiles() =>
        _workspace.Active?.Path is { } path ? FilesNear(path) : [];

    private static IReadOnlyList<string> FilesNear(string documentPath)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(documentPath)) is not { } folder
            || !Directory.Exists(folder))
        {
            return [];
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 1,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };

        return
        [
            .. Directory.EnumerateFiles(folder, "*", options)
                .Take(MaximumLinkCandidates)
                .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')),
        ];
    }

    /// <summary>
    /// Puts the chosen word in place of the misspelled one.
    ///
    /// Goes through the same edit path as everything else the app writes, so it lands as a single
    /// undoable change and the preview follows. The range came from the marker rather than from
    /// the editor's idea of a word, so it is exactly what was underlined.
    /// </summary>
    public async Task ReplaceSpellingAsync(SpellingHit hit, string replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        if (_host is null || _workspace.Active is not { Id: var documentId })
        {
            return;
        }

        if (RefuseActiveIfReadOnly("the correction"))
        {
            return;
        }

        var range = new TextRange(
            new TextPosition(hit.Line, hit.Start),
            new TextPosition(hit.Line, hit.End));

        await _host.ApplyEditsAsync(new EditResult([new TextEdit(range, replacement)], null), documentId)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Checks a document and sends the result to the editor.
    ///
    /// Called wherever a fresh render exists, so the analysis rides along with work already
    /// being done and inherits the same debounce that keeps re-rendering off every keystroke.
    /// </summary>
    private async Task PublishDiagnosticsAsync(
        Guid documentId,
        string text,
        string? path,
        RenderedMarkdown rendered)
    {
        if (_host is null || !DiagnosticsEnabled)
        {
            return;
        }

        try
        {
            // Kept for the menu, which opens long after this has finished and cannot ask the
            // renderer again. Both kinds of target count, exactly as the check counts them.
            _lastAnchors =
            [
                .. rendered.Outline.Select(h => "#" + h.Slug),
                .. rendered.Anchors.Select(a => "#" + a),
            ];

            bool checkAltText = _settings.Current.CheckImageAltText;
            bool checkBlocked = _settings.Current.ShowBlockedImages;

            AnalysisResult found = await Task.Run(() => _analyzer.Analyze(new AnalysisRequest
            {
                Text = text,
                DocumentPath = path,
                Links = rendered.Links,
                Outline = rendered.Outline,
                Anchors = rendered.Anchors,
                CheckImageAltText = checkAltText,
                CheckBlockedImages = checkBlocked,
            })).ConfigureAwait(true);

            // Recorded for whichever document was checked, not only the active one: a background
            // tab is checked on open and after a save, and its answer has to be waiting when
            // somebody switches to it rather than arriving an edit later.
            _blockedImageCounts[documentId] = found.LinkFindings.Count(f =>
                f.Kind is LinkFindingKind.RemoteMedia or LinkFindingKind.OutsideFolder);

            RefreshBlockedImagesMenuText();

            await _host.SetDiagnosticsAsync(documentId, found.Diagnostics).ConfigureAwait(true);

            // Dead links go over as decorations with a menu behind them rather than as markers.
            // Same switch turns both off: they are one feature to the person reading the screen.
            await _host.SetLinkFindingsAsync(documentId, found.LinkFindings).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Checking a document is a convenience. Failing at it must not disturb editing.
            _logger.LogError(ex, "Could not analyze document {DocumentId}.", documentId);
        }
    }

    [RelayCommand]
    private async Task ToggleWrapGlyphAsync()
    {
        await SetWrapGlyphAsync(!ShowWrapGlyphEnabled).ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    public async Task SetWrapGlyphAsync(bool enabled)
    {
        if (ShowWrapGlyphEnabled == enabled)
        {
            return;
        }

        ShowWrapGlyphEnabled = enabled;
        _settings.Update(s => s with { ShowWrapGlyph = enabled });

        if (_host is not null)
        {
            await _host.SetWrapGlyphAsync(enabled).ConfigureAwait(true);
        }
    }

    // -------------------------------------------------------------------- edit

    /// <summary>Runs an Edit-menu command against the source pane.</summary>
    [RelayCommand]
    private async Task EditActionAsync(string? command)
    {
        if (_host is null || string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        // On the start screen the editor is hidden, but with tabs open it still holds the last
        // one's text: without this, Ctrl+Z there would undo in a document nobody can see. The
        // two that open a window of their own search every open document, and stay.
        if (!HasDocument
            && command is not ("findAll" or "replaceAll")
            && !(command == "copy" && FolderPanelHasFocus))
        {
            return;
        }

        // Clipboard commands are handled here rather than in the editor. A browser permits
        // copy and paste only during a trusted user gesture, and a click on a native menu
        // is not one, so the editor's own clipboard actions do nothing when invoked this
        // way. The host has no such restriction.
        switch (command)
        {
            // With the keyboard in the outline, Copy means the selected heading. A focused
            // list copies its selection everywhere else in Windows, and the editor's own
            // selection is somewhere the user cannot currently see.
            case "copy" when OutlineHasFocus:
                CopySelectedOutlineHeading();
                return;

            // The same in the folder panel: the selected row's full path.
            case "copy" when FolderPanelHasFocus:
                CopySelectedFolderPath();
                return;

            case "copy":
                await _host.RequestSelectionForClipboardAsync(cut: false).ConfigureAwait(true);
                return;

            // Degrades to a copy rather than refusing outright, and says which it did. The
            // clipboard half of a cut is perfectly reasonable on a document you are only
            // reading, and the shell writes the selection out before it is asked to delete
            // it - so the text is on the clipboard either way. What must not happen is the
            // word "Cut" over a document that still has every line it had a moment ago.
            case "cut" when _workspace.Active is { IsReadOnly: true }:
                await _host.RequestSelectionForClipboardAsync(cut: false).ConfigureAwait(true);
                ShowReadOnlyStatus($"{ReadOnlyWord(_workspace.Active)} — copied instead of cut");
                return;

            case "cut":
                await _host.RequestSelectionForClipboardAsync(cut: true).ConfigureAwait(true);
                return;

            case "paste":
                await PasteFromClipboardAsync().ConfigureAwait(true);
                return;

            // Find All is the app's own window rather than one of the editor's actions, so it
            // never reaches the shell. Replace All is the same window, opened on its replace
            // row - unlike Replace, which is the editor's own widget on one document.
            case "findAll":
                await FindAllCommand.ExecuteAsync(null).ConfigureAwait(true);
                return;

            case "replaceAll":
                await ReplaceAllCommand.ExecuteAsync(null).ConfigureAwait(true);
                return;

            default:
                await _host.RunEditorCommandAsync(command).ConfigureAwait(true);
                return;
        }
    }

    /// <summary>Opens Find All, seeded with whatever is selected in the editor.</summary>
    [RelayCommand]
    private async Task FindAllAsync() => _findAll.Show(await SelectedTermAsync().ConfigureAwait(true));

    /// <summary>The same window, opened with its replace row showing.</summary>
    [RelayCommand]
    private async Task ReplaceAllAsync() =>
        _findAll.Show(await SelectedTermAsync().ConfigureAwait(true), replaceMode: true);

    /// <summary>The folder panel's Find in Folder: the same window, looking in one folder.</summary>
    public async Task FindInFolderAsync(string folder) =>
        _findAll.Show(await SelectedTermAsync().ConfigureAwait(true), folder: folder);

    /// <summary>
    /// Applies a Replace All, once the user has said so.
    ///
    /// The window worked out what each document would become; this asks whether to go ahead and
    /// then pushes each one into the editor the way the formatter does - a whole document at a
    /// time, as a single undoable edit. Format All is the same shape and asks the same way.
    ///
    /// async void because it is an event handler. The request's Completion is settled in the
    /// finally whatever happens, because the window's Replace All button is waiting on it.
    /// </summary>
    private async void OnReplaceAllRequested(object? sender, ReplaceAllRequestedEventArgs e)
    {
        try
        {
            if (_host is null)
            {
                return;
            }

            int documents = e.Documents.Count;
            bool one = documents == 1;

            /*
                Naming the document when there is only one is not decoration.

                The dialog is anchored to the Find All window and dims the list behind it, so the
                rows it was just about to describe are the one thing the user cannot read while
                deciding. With the scope on the active tab, pressing Replace All after clicking
                to another tab replaces in the tab now in front - correct, and impossible to
                confirm safely from a bare "1 document".

                And an empty replacement removes every match rather than changing it, which no
                count can say.
            */
            string where = one
                ? $"{Matches(e.TotalMatches)} in {e.Documents[0].Name}"
                : $"{Matches(e.TotalMatches)} across {documents} documents";

            string undo = one
                ? "It becomes unsaved, and can be undone with Ctrl+Z."
                : "Each becomes unsaved, and each can be undone separately with Ctrl+Z.";

            /*
                What was left out, and why.

                The results list behind this dialog still shows the read-only documents' matches,
                because searching one is exactly what searching is for. So the count here is
                smaller than the list the user is looking at, and without a word about it the
                difference reads as the search having gone wrong - or, worse, goes unnoticed and
                the user walks away believing those documents were rewritten too.
            */
            string leftOut = e.ReadOnlyDocuments switch
            {
                0 => string.Empty,
                1 => " One more is read-only and will be left alone.",
                _ => $" {e.ReadOnlyDocuments} more are read-only and will be left alone.",
            };

            // Enter cancels rather than replaces. Everything this does is undoable and none of
            // it reaches disk, so the loss is not permanent - but it changes every open
            // document at once, and the reader arrives here having just pressed Enter or
            // clicked a button, with their hand still on the key that would do it again.
            // A bulk edit across documents is worth a deliberate click.
            ConfirmResult answer = await _dialogs.ConfirmAsync(
                "Replace all matches?",
                $"{where} will be {(e.IsDeletion ? "deleted" : "replaced")}.{leftOut} {undo}",
                "Replace all",
                destructivePrimary: true,
                anchor: DialogAnchor.FindAll).ConfigureAwait(true);

            if (answer != ConfirmResult.Primary)
            {
                return;
            }

            int replaced = 0;
            int changed = 0;
            int skipped = 0;

            foreach (ReplaceDocumentResult document in e.Documents)
            {
                /*
                    Closed, or edited while the confirmation was up.

                    The window searches immediately before asking, so the set is current when the
                    question goes up - but the confirmation is not modal to the workspace: a file
                    watcher reloading from disk, or a keystroke in another tab, can land between
                    the question and the answer. Documents are immutable records, so the string
                    reference is the version stamp - the same test the window itself uses to know
                    its results have gone stale.

                    Without this, a rewrite worked out before the dialog opened would overwrite
                    whatever was typed while it stood.
                */
                if (_workspace.Find(document.DocumentId) is not { } live
                    || !ReferenceEquals(live.Text, document.OriginalText))
                {
                    skipped++;
                    continue;
                }

                _workspace.ApplyEdit(document.DocumentId, document.NewText);

                RenderedMarkdown rendered = await RenderAsync(document.DocumentId, document.NewText)
                    .ConfigureAwait(true);

                await _host.ReplaceTextAsync(document.DocumentId, document.NewText, rendered)
                    .ConfigureAwait(true);

                await PublishChecksAsync(
                    document.DocumentId,
                    document.NewText,
                    _workspace.Find(document.DocumentId)?.Path,
                    rendered).ConfigureAwait(true);

                replaced += document.Count;
                changed++;
            }

            _logger.LogInformation(
                "Replace All: {Matches} matches in {Changed} documents, {Skipped} skipped.",
                replaced, changed, skipped);

            // What was actually written, not what was offered: a document skipped above still
            // counted towards the total the question named.
            StatusText = skipped == 0
                ? $"Replaced {Matches(replaced)} in {changed} document{(changed == 1 ? string.Empty : "s")}"
                : $"Replaced {Matches(replaced)} in {changed} document{(changed == 1 ? string.Empty : "s")}; "
                    + $"{skipped} changed underneath and {(skipped == 1 ? "was" : "were")} left alone";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The Replace All could not be applied.");
            StatusText = "The replacement could not be applied";
        }
        finally
        {
            // The window is waiting on this to hand its button back.
            e.Completion.TrySetResult(true);
        }
    }

    /// <summary>"1 match" or "4 matches", for a sentence that reads.</summary>
    private static string Matches(int count) => count == 1 ? "1 match" : $"{count} matches";

    /// <summary>
    /// The editor's selection, when it is worth searching for.
    ///
    /// Read from the editor rather than from this app's copy of the document, which trails by
    /// a debounce interval: selecting a word just typed and pressing Ctrl+Shift+F would
    /// otherwise seed the box with what the line used to say. A selection spanning lines is
    /// not a search term, so it seeds nothing and the box keeps whatever it already held.
    /// </summary>
    private async Task<string?> SelectedTermAsync()
    {
        if (_host is null || !HasDocument)
        {
            return null;
        }

        if (await _host.GetEditContextAsync().ConfigureAwait(true) is not { } context)
        {
            return null;
        }

        TextRange selection = context.Selection.Ordered;

        if (selection.IsEmpty
            || !selection.IsSingleLine
            || context.LineAt(selection.Start.Line) is not { } line)
        {
            return null;
        }

        int start = Math.Clamp(selection.Start.Column, 0, line.Length);
        int end = Math.Clamp(selection.End.Column, start, line.Length);

        return end > start ? line[start..end] : null;
    }

    /// <summary>Which result picked in Find All is the one that counts.</summary>
    private readonly FindPicks _findPicks = new();

    /// <summary>
    /// One file opened from Find All at a time. The workspace looks for an existing tab before it
    /// reads the file, so the two halves of a double-click, running together, would each find none
    /// and make two.
    /// </summary>
    private readonly SemaphoreSlim _findOpens = new(1, 1);

    /// <summary>Takes the editor to a result picked in the Find All window, opening its file if it has no tab.</summary>
    private void OnFindMatchActivated(object? sender, FindMatchActivatedEventArgs e) => _ = GoToFindMatchAsync(e);

    private async Task GoToFindMatchAsync(FindMatchActivatedEventArgs e)
    {
        FindPick pick = _findPicks.Begin((e.FilePath ?? e.DocumentId.ToString(), e.Match), e.FocusEditor);

        if (TabForFindMatch(e) is { } open)
        {
            ShowFindMatch(open, e.Match, pick);
            return;
        }

        if (e.FilePath is not { } path)
        {
            StatusText = "That document is no longer open";
            return;
        }

        await _findOpens.WaitAsync().ConfigureAwait(true);

        try
        {
            if (!_findPicks.IsNewest(pick))
            {
                return;
            }

            if (TabForFindMatch(e) is not { } document)
            {
                document = await _workspace.OpenAsync(path).ConfigureAwait(true);
                await _recent.AddAsync(path).ConfigureAwait(true);
            }

            if (_findPicks.IsNewest(pick))
            {
                ShowFindMatch(document, e.Match, pick);
            }
            else if (_findPicks.Newest?.ShownIn is { } newest && _workspace.Find(newest) is not null)
            {
                // Opening brought this file to the front, over the result picked since.
                _workspace.Activate(newest);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            StatusText = $"{Path.GetFileName(path)} is no longer there";
        }
        catch (Exception ex)
        {
            // On the status line and not in a dialog, which would open in this window, underneath
            // Find All, where nobody could see it.
            _logger.LogError(ex, "Could not open a file from Find All.");
            StatusText = $"{Path.GetFileName(path)} could not be opened";
        }
        finally
        {
            _findOpens.Release();
        }
    }

    private MarkdownDocument? TabForFindMatch(FindMatchActivatedEventArgs e) =>
        _workspace.Find(e.DocumentId)
        ?? (e.FilePath is { } path
            ? _workspace.Documents.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase))
            : null);

    /// <summary>
    /// Shows a match in a document that has a tab.
    ///
    /// The reveal is queued behind whatever the activation queued rather than sent straight
    /// after it. Workspace changes are applied on a chain, so asking for another tab does not
    /// switch to it by the time this returns, and the shell drops a selection aimed at a tab
    /// it has not been given yet - which would make the click do nothing at all.
    /// </summary>
    private void ShowFindMatch(MarkdownDocument document, FindMatch match, FindPick pick)
    {
        if (_workspace.Active?.Id != document.Id)
        {
            _workspace.Activate(document.Id);
        }

        pick.Shown(document.Id);

        _ui.Post(() => _workspaceChain = RevealAfterAsync(_workspaceChain, document.Id, match, pick.FocusEditor));
    }

    /// <summary>
    /// Takes the editor to a line named in an export report.
    ///
    /// The line arrives counted from one, which is how the report shows it and how a reader
    /// reads it; everything inside the app counts from zero, and <c>SelectRangeAsync</c> says
    /// so in its own contract. The conversion happens here, once, at the boundary between the
    /// two - which is the only place that knows it is a boundary.
    ///
    /// Nothing is selected: an export issue is a place rather than a span, and the column and
    /// length would be a guess. The caret lands at the start of the line and the pane scrolls
    /// to it, which is what "take me there" means.
    /// </summary>
    private void GoToExportedLine(Guid documentId, int line)
    {
        if (line <= 0 || _workspace.Find(documentId) is null)
        {
            StatusText = "That document is no longer open";
            return;
        }

        if (_workspace.Active?.Id != documentId)
        {
            _workspace.Activate(documentId);
        }

        // Queued behind whatever the activation queued, for the reason the Find All path
        // gives: the shell drops a selection aimed at a tab it has not been given yet.
        _ui.Post(() => _workspaceChain = RevealLineAfterAsync(_workspaceChain, documentId, line - 1));
    }

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task RevealLineAfterAsync(Task previous, Guid documentId, int line)
    {
        await previous.ConfigureAwait(true);

        if (_host is null || _workspace.Find(documentId) is null)
        {
            return;
        }

        try
        {
            if (ViewMode == ViewMode.Preview)
            {
                await ApplyViewModeAsync(ViewMode.SideBySide, persist: true, takeFocus: false).ConfigureAwait(true);
            }

            // At the top of the pane, not centered. The reader is going there to fix something,
            // and what is under the line matters more than what is above it.
            await _host
                .SelectRangeAsync(documentId, line, 0, 0, focusEditor: true, revealAtTop: true)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to line {Line} from an export report.", line);
        }
    }

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task RevealAfterAsync(Task previous, Guid documentId, FindMatch found, bool focusEditor)
    {
        await previous.ConfigureAwait(true);

        if (_host is null)
        {
            return;
        }

        if (_workspace.Find(documentId) is not { } document)
        {
            StatusText = "That document is no longer open";
            return;
        }

        if (Locate(document.Text, found) is not { } match)
        {
            StatusText = $"That match is no longer in {document.DisplayName}";
            return;
        }

        try
        {
            // A match cannot be shown in a pane that is not on screen. Split rather than
            // source only, so the preview the user was reading stays beside it.
            //
            // Switched here rather than by the shell when the selection arrives: the two
            // messages are delivered in order, so this way the editor has been laid out by
            // the time it is asked to reveal a line. Doing it the other way round reveals
            // against a pane that is still display:none, and the match ends up selected
            // somewhere off screen.
            if (ViewMode == ViewMode.Preview)
            {
                await ApplyViewModeAsync(ViewMode.SideBySide, persist: true, takeFocus: false).ConfigureAwait(true);
            }

            await _host
                .SelectRangeAsync(documentId, match.Line, match.Column, match.Length, focusEditor)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reveal a Find All match.");
        }
    }

    /// <summary>
    /// Where a match is now, or null when the text it found has gone.
    ///
    /// Results are a snapshot, so by the time one is picked the document may have been edited
    /// above it and every line number below moved. Selecting the recorded position blindly
    /// would highlight whatever happens to be there instead, which is how a results list
    /// quietly starts lying about itself.
    ///
    /// The recorded text is checked first, which is the case almost every time and costs one
    /// line. Only when it has moved is the document searched for that text again, taking the
    /// occurrence nearest the original line — the one the user was looking at.
    /// </summary>
    private static FindMatch? Locate(string text, FindMatch match)
    {
        string found = match.Text;

        if (DocumentFinder.LineAt(text, match.Line) is { } line
            && match.Column + found.Length <= line.Length
            && string.CompareOrdinal(line, match.Column, found, 0, found.Length) == 0)
        {
            return match;
        }

        FindResults again = DocumentFinder.Find(
            new FindQuery { Term = found, MatchCase = true },
            [new FindDocument(Guid.Empty, string.Empty, string.Empty, text)]);

        if (again.Documents.Count == 0)
        {
            return null;
        }

        FindMatch? nearest = null;
        int distance = int.MaxValue;

        foreach (FindMatch candidate in again.Documents[0].Matches)
        {
            int gap = Math.Abs(candidate.Line - match.Line);

            if (gap >= distance)
            {
                continue;
            }

            distance = gap;
            nearest = candidate;
        }

        return nearest;
    }

    private async Task PasteFromClipboardAsync()
    {
        // Paste is a host command rather than a Monaco one - the app owns the clipboard, see
        // the Clipboard section of the architecture notes - so the editor's read-only option
        // is not what stops it. This is.
        if (RefuseActiveIfReadOnly("the paste") || _workspace.Active is not { Id: var documentId })
        {
            return;
        }

        try
        {
            DataPackageView view = Clipboard.GetContent();

            // Cells copied from a spreadsheet, when Preferences asks for them as a table. Before the
            // picture test: Excel puts a picture of the cells on the clipboard beside their text.
            if (_settings.Current.PasteTabularAsTable
                && await TryPasteTableAsync(view, requireGrid: true, documentId).ConfigureAwait(true))
            {
                return;
            }

            // Images first. A clipboard carrying a picture usually carries some text alongside
            // it - a browser copy puts HTML and a URL there too - and pasting the URL of a
            // screenshot instead of the screenshot is not what anyone meant.
            if (ClipboardImage.IsAvailable(view) && await PasteImagesAsync(view).ConfigureAwait(true))
            {
                return;
            }

            if (!view.Contains(StandardDataFormats.Text))
            {
                return;
            }

            string text = await view.GetTextAsync();

            if (string.IsNullOrEmpty(text) || _host is null)
            {
                return;
            }

            // Reading the clipboard is a wait, and a tab switched during it is not where the
            // paste was asked for. The editor checks again, at the moment of the edit.
            if (_workspace.Active?.Id != documentId)
            {
                StatusText = "Nothing pasted: a different tab is now in front";

                return;
            }

            await _host.InsertTextAsync(text, documentId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // The clipboard is shared and can be held open by another process.
            _logger.LogWarning(ex, "Could not read the clipboard.");
        }
    }

    /// <summary>
    /// Writes whatever images are on the clipboard beside the document and links to them.
    ///
    /// Returns false when there was nothing to take, so the caller can fall through to a text
    /// paste. A clipboard that advertises a bitmap it then cannot produce is the ordinary reason
    /// - Excel and some remote-desktop clients both do it - and falling through means the user
    /// gets the text rather than nothing at all.
    /// </summary>
    private async Task<bool> PasteImagesAsync(DataPackageView view)
    {
        AppSettings settings = _settings.Current;

        // Read the bytes before anything else. From here on nothing the user does with the
        // clipboard can change the outcome, which matters because the next step may put a save
        // dialog on screen and leave the app for as long as they like.
        IReadOnlyList<PastedImage> images = await ClipboardImage.ReadAsync(
            view,
            settings.LimitPastedImageWidth ? settings.MaxPastedImageWidth : null,
            settings.DownscaleImageFiles,
            _logger).ConfigureAwait(true);

        if (images.Count == 0)
        {
            return false;
        }

        return await InsertImagesAsync(images).ConfigureAwait(true);
    }

    /// <summary>
    /// The shared tail of every route an image arrives by: paste, the file picker, a screen clip.
    ///
    /// Saves the document first if it has never been saved, because "beside the document" has no
    /// meaning until there is one, then writes each image and inserts the references as a single
    /// undoable edit.
    /// </summary>
    private async Task<bool> InsertImagesAsync(IReadOnlyList<PastedImage> images)
    {
        if (_host is null || images.Count == 0)
        {
            return false;
        }

        // Ahead of EnsureSavedForImagesAsync for the reason PlaceImageAsync gives: it can raise
        // a Save As dialog and it writes files to disk, both on behalf of a reference the
        // document is going to refuse.
        if (RefuseActiveIfReadOnly("the paste") || _workspace.Active is not { Id: var documentId })
        {
            return false;
        }

        if (await EnsureSavedForImagesAsync().ConfigureAwait(true) is not { } documentPath)
        {
            return false;
        }

        ImageFolderMode mode = _settings.Current.ImageFolder;
        List<string> references = [];

        try
        {
            foreach (PastedImage image in images)
            {
                // Already where it would be put. Reference it and copy nothing: duplicating a
                // file into the folder it is already in leaves two identical pictures and points
                // the document at the second one.
                //
                // Deliberately not tracked. The tracker's whole job is undoing files this app
                // created, and this one was here first - recycling it on Ctrl+Z would take away
                // something the user had before they pasted anything.
                if (image.SourcePath is { } source
                    && DocumentAssets.ExistingReferenceFor(documentPath, mode, source) is { } inPlace)
                {
                    references.Add(inPlace);

                    continue;
                }

                // Off the UI thread: a document on a network share or in a synchronized folder
                // can make creating a directory and writing a few megabytes take a visible
                // moment, and the window should not stop repainting for it.
                string? reference = await Task.Run(() =>
                    _assets.SaveAsync(documentPath, image.Bytes, image.SuggestedName, mode))
                    .ConfigureAwait(true);

                if (reference is null)
                {
                    continue;
                }

                references.Add(reference);

                // Recorded so undoing the paste can undo the file. Only until the document is
                // saved with the reference in it - after that it belongs to a saved document
                // and the tracker lets go of it for good.
                _pastedImages.Track(
                    documentId,
                    reference,
                    Path.Combine(
                        Path.GetDirectoryName(documentPath)!,
                        Uri.UnescapeDataString(reference).Replace('/', Path.DirectorySeparatorChar)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write a pasted image beside {Path}.", documentPath);

            await _dialogs.ShowMessageAsync("Could not save the image", ex.Message).ConfigureAwait(true);

            return false;
        }

        if (references.Count == 0)
        {
            StatusText = "That is not an image Marqora can use";

            return false;
        }

        // Saving the pictures is a wait, and the links are relative to this document's folder:
        // in another tab they would point at nothing. The pictures stay where they were saved.
        if (_workspace.Active?.Id != documentId)
        {
            StatusText = "The image was saved but not linked: a different tab is now in front";

            return false;
        }

        await RunEditAsync(context => _editor.InsertImages(references, context), "insert an image", expectedDocument: documentId)
            .ConfigureAwait(true);

        // The files just written have to be completable straight away: the commonest thing after
        // pasting one image is typing a reference to another beside it.
        await PublishLinkTargetsAsync(documentId, documentPath)
            .ConfigureAwait(true);

        StatusText = references.Count == 1
            ? $"Saved {Path.GetFileName(references[0])}"
            : $"Saved {references.Count} images";

        return true;
    }

    /// <summary>
    /// The document's path, saving it first if it has never been saved, or null if the user
    /// declined.
    ///
    /// Asking rather than inventing a location: images go beside the document, and an untitled
    /// document is not anywhere yet. Writing them to a temp folder and moving them on the first
    /// save was the alternative and it is worse - it leaves a document whose links are correct
    /// only inside this session.
    /// </summary>
    private async Task<string?> EnsureSavedForImagesAsync()
    {
        if (_workspace.Active is not { } document)
        {
            return null;
        }

        if (document.Path is { } existing)
        {
            return existing;
        }

        ConfirmResult answer = await _dialogs.ConfirmAsync(
            "Save the document first?",
            "Marqora writes pasted images into a folder beside the document, so it needs to know "
            + "where the document lives.",
            primaryText: "Save As...").ConfigureAwait(true);

        if (answer != ConfirmResult.Primary)
        {
            return null;
        }

        await SaveDocumentAsAsync(document.Id).ConfigureAwait(true);

        // Drains the Saved change raised by the save above, which is what re-points the preview
        // at the new folder. Without it the reference is inserted and rendered while the shell
        // still has no document location, and the image shows as broken until the next render.
        await _workspaceChain.ConfigureAwait(true);

        return _workspace.Find(document.Id)?.Path;
    }

    /// <summary>
    /// Capture part of the screen with Windows' own snipping overlay and put it in the document.
    ///
    /// The save prompt comes first, before the overlay opens. Asking "where does this document
    /// live?" after somebody has framed and taken a capture is a worse moment for the question,
    /// and it would mean holding a clip alive across a file dialog.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanScreenClip))]
    private async Task ScreenClipAsync()
    {
        if (await EnsureSavedForImagesAsync().ConfigureAwait(true) is null)
        {
            return;
        }

        // A second clip retires the first rather than leaving two waits watching one counter.
        int generation = ++_screenClipGeneration;

        StatusText = "Waiting for a screen clip...";

        if (!await ScreenClipLauncher
            .CaptureAsync(_logger, () => _screenClipGeneration != generation)
            .ConfigureAwait(true))
        {
            // Either nothing arrived, or a later clip took over. The later one owns the status
            // line from here, so only the wait that is still current says anything.
            if (_screenClipGeneration == generation)
            {
                StatusText = "No screen clip arrived on the clipboard";
            }

            return;
        }

        // Back through the ordinary paste path, so a capture is written, named and inserted by
        // exactly the same code as a Ctrl+V - including falling through when what reached the
        // clipboard was not a picture after all.
        if (!await PasteFromClipboardImageAsync().ConfigureAwait(true))
        {
            StatusText = "No screen clip arrived on the clipboard";
        }
    }

    /// <summary>
    /// Gated on the Snipping Tool being installed as well as on there being a caret.
    ///
    /// Asked once and remembered: it is a package query, and the answer does not change while
    /// the app is running.
    /// </summary>
    private bool CanScreenClip() => CanFormat && ScreenClipAvailable;

    /// <summary>Reads the clipboard and inserts any images on it, without the text fallback.</summary>
    private async Task<bool> PasteFromClipboardImageAsync()
    {
        try
        {
            DataPackageView view = Clipboard.GetContent();

            return ClipboardImage.IsAvailable(view)
                && await PasteImagesAsync(view).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the clipboard after a screen clip.");

            return false;
        }
    }

    /// <summary>Insert an image from a file the user picks.</summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task InsertImageAsync()
    {
        string? picked = await _fileDialogs.PickImportFileAsync(
            "Insert Image",
            "Images",
            [.. ImageFileTypes.AllowedExtensions]).ConfigureAwait(true);

        if (picked is null)
        {
            return;
        }

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(picked).ConfigureAwait(true);

            AppSettings settings = _settings.Current;

            if (settings.DownscaleImageFiles && settings.LimitPastedImageWidth)
            {
                // The picked file goes through the same resize the clipboard path uses, so the
                // preference means one thing wherever an image comes from.
                bytes = await ClipboardImage.ResizeForFileAsync(
                    bytes, settings.MaxPastedImageWidth, _logger).ConfigureAwait(true) ?? bytes;
            }

            await InsertImagesAsync([new PastedImage
            {
                Bytes = bytes,
                Source = PastedImageSource.File,
                SuggestedName = Path.GetFileName(picked),
            }]).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read {Path}.", picked);

            await _dialogs.ShowMessageAsync("Could not read that image", ex.Message).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Copies whatever is selected in the preview pane, which holds a selection of its own
    /// quite separate from the editor's.
    /// </summary>
    [RelayCommand]
    private async Task CopyPreviewSelectionAsync()
    {
        if (_host is not null)
        {
            await _host.RequestPreviewSelectionForClipboardAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Selects the whole rendered document, for a copy of all of it.</summary>
    [RelayCommand]
    private async Task SelectAllInPreviewAsync()
    {
        if (_host is not null)
        {
            await _host.SelectAllInPreviewAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Places text either pane reported onto the Windows clipboard.</summary>
    private void OnSelectionCopied(object? sender, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            StatusText = "Nothing selected";
            return;
        }

        ClipboardText.Set(text, _logger);
    }

    // ----------------------------------------------------------- recent files

    [RelayCommand]
    private Task TogglePinAsync(string? path) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : _recent.TogglePinAsync(path);

    [RelayCommand]
    private Task RemoveRecentAsync(string? path) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : _recent.RemoveAsync(path);

    /// <summary>
    /// Opens the folder behind a recent entry, for the folder button at the end of its row.
    /// </summary>
    [RelayCommand]
    private void RevealRecent(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            RevealInExplorer(path);
        }
    }

    /// <summary>
    /// Empties the recent list, asking first: there is no undo, and the entries are the only
    /// record of where those files were.
    ///
    /// Pinning is how a user marks an entry as worth keeping, so when any are pinned the
    /// prompt offers to spare them rather than deciding on their behalf. With nothing pinned
    /// that second option would be noise, and the prompt is a plain confirm.
    /// </summary>
    [RelayCommand]
    private async Task ClearRecentAsync()
    {
        int total = _recent.Items.Count;

        if (total == 0)
        {
            return;
        }

        int pinned = _recent.Items.Count(item => item.IsPinned);
        string entries = total == 1 ? "1 entry" : $"{total} entries";

        ConfirmResult answer = pinned == 0
            ? await _dialogs.ConfirmAsync(
                "Clear recent files?",
                $"{entries} will be removed from the list. The files themselves are left alone.",
                primaryText: "Clear all",
                destructivePrimary: true).ConfigureAwait(true)
            : await _dialogs.ConfirmAsync(
                "Clear recent files?",
                $"{entries} will be removed from the list, {pinned} of them pinned. "
                + "The files themselves are left alone.",
                primaryText: "Clear everything",
                secondaryText: "Keep pinned",
                destructivePrimary: true).ConfigureAwait(true);

        if (answer == ConfirmResult.Cancel)
        {
            return;
        }

        RecentClearScope scope = answer == ConfirmResult.Primary
            ? RecentClearScope.Everything
            : RecentClearScope.Unpinned;

        await _recent.ClearAsync(scope).ConfigureAwait(true);

        StatusText = scope == RecentClearScope.Everything
            ? "Recent files cleared"
            : "Cleared all but the pinned files";
    }

    [RelayCommand(CanExecute = nameof(CanActOnFile))]
    private void RevealInFolder()
    {
        if (!string.IsNullOrEmpty(DocumentPath))
        {
            RevealInExplorer(DocumentPath);
        }

        // Explorer takes the foreground, so this decides where the keyboard is when the
        // window is come back to rather than where it is now.
        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>Shows a path in Explorer; see <see cref="Explorer.Reveal"/>.</summary>
    public void RevealInExplorer(string path)
    {
        try
        {
            if (!Explorer.Reveal(path))
            {
                StatusText = "That folder is no longer there";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open Explorer for {Path}.", path);
        }
    }

    [RelayCommand(CanExecute = nameof(CanActOnFile))]
    private void CopyPath()
    {
        StatusText = string.IsNullOrEmpty(DocumentPath)
            ? "This document has not been saved yet"
            : ClipboardText.Set(DocumentPath, _logger)
                ? "Path copied"
                : "The clipboard is in use";

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// The folder the active document sits in, or null when it has never been written.
    ///
    /// Read by the tab menu the moment it opens, *before* the clicked tab is selected, because
    /// a relative path is measured from the document you are going to paste into rather than
    /// the one you right-clicked. See MainWindow.TabContextMenu.cs.
    /// </summary>
    public string? ActiveDocumentFolder =>
        string.IsNullOrEmpty(DocumentPath) ? null : Path.GetDirectoryName(DocumentPath);

    /// <summary>
    /// One document's path written relative to a folder, in the form a markdown link wants, or
    /// null when there is no such thing.
    ///
    /// Null rather than a silent fall back to the absolute path. Two documents on different
    /// drives have no relative path between them at all, and handing back <c>C:\...</c> from a
    /// command called "Copy Relative Path" would put something on the clipboard that looks like
    /// what was asked for and is not - which is worse than the command being unavailable.
    ///
    /// Forward slashes always. Markdown is read by browsers, and a backslash in a link target
    /// is an escape character rather than a separator.
    /// </summary>
    public static string? RelativeLink(string? fromFolder, string? targetPath)
    {
        if (string.IsNullOrEmpty(fromFolder) || string.IsNullOrEmpty(targetPath))
        {
            return null;
        }

        string relative;

        try
        {
            relative = Path.GetRelativePath(fromFolder, targetPath);
        }
        catch (ArgumentException)
        {
            return null;
        }

        // GetRelativePath hands the target straight back when the two share no root, which is
        // the different-drive case rather than a relative path that happens to look absolute.
        return Path.IsPathRooted(relative) ? null : relative.Replace('\\', '/');
    }

    /// <summary>
    /// What a link to this document should call it: its first heading, falling back to the file
    /// name without its extension.
    ///
    /// The heading is what an author would have typed, and the stem is what never surprises
    /// anyone. Taking the heading when there is one means the fallback is invisible whenever it
    /// works and merely plainer when it does not - it is never wrong, only less good.
    ///
    /// <see cref="HeadingScanner"/> rather than a scan for a line starting with "#": it skips
    /// fenced blocks and front matter, so a shell comment in an opening code sample is not
    /// mistaken for the document's title. Any hard-coded section number comes off with Title.
    /// </summary>
    public static string LinkTitleFor(DocumentTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);

        string[] lines = tab.Document.Text.Split('\n');

        foreach (HeadingScanner.ScannedHeading heading in HeadingScanner.Find(lines))
        {
            string title = heading.Title.Trim();

            if (title.Length > 0)
            {
                return title;
            }
        }

        return Path.GetFileNameWithoutExtension(tab.Document.DisplayPath) is { Length: > 0 } stem
            ? stem
            : tab.Title;
    }

    /// <summary>Wraps a link target in angle brackets when it needs them; <see cref="PaulTechGuy.MQ.Folders.ImageLinks.Target"/> says why.</summary>
    public static string LinkTarget(string relative) => PaulTechGuy.MQ.Folders.ImageLinks.Target(relative);

    /// <summary>
    /// Puts something about one tab's file on the clipboard, and says so in the status bar.
    ///
    /// Shared by the four Copy items on the tab menu so that one of them failing on a busy
    /// clipboard reads the same as any other.
    /// </summary>
    public void CopyForTab(string? value, string announcement)
    {
        StatusText = string.IsNullOrEmpty(value)
            ? "There is nothing to copy"
            : ClipboardText.Set(value, _logger)
                ? announcement
                : "The clipboard is in use";
    }

    // ------------------------------------------------------------------- export

    /// <summary>
    /// Puts the rendered document on the clipboard as rich text, for pasting into Word,
    /// Outlook or anything else that keeps formatting.
    ///
    /// Takes the preview's selection when there is one, and the whole document otherwise,
    /// which is how copying behaves everywhere else. The markdown source goes on as the
    /// plain-text flavour, so pasting into an editor still gives markdown.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task CopyAsRichTextAsync()
    {
        if (_workspace.Active is not { } document || _host is null)
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Copying...";

            if (await _host.GetPreviewHtmlAsync().ConfigureAwait(true) is not { } selection
                || string.IsNullOrWhiteSpace(selection.Html))
            {
                await _dialogs.ShowMessageAsync(
                    "Nothing to copy",
                    "The preview has not finished rendering yet. Try again in a moment.").ConfigureAwait(true);

                return;
            }

            // A diagram is an inline SVG, which Word does not draw and does not ignore either -
            // it keeps the node labels and drops the shapes, so the diagram arrives as a list of
            // stray lines. The shell is asked for the same picture the Word export and Copy as
            // PNG already use. Fetched here rather than inside the packager because each one is
            // a round trip and building the fragment is synchronous.
            IReadOnlyDictionary<string, byte[]> diagrams =
                await FetchDiagramPicturesAsync(selection.Html).ConfigureAwait(true);

            // Embedding images means reading and encoding them, which is not something to
            // do on the UI thread for a document full of screenshots. Where they are is asked
            // here, on it, since the answer comes from state the UI thread owns.
            DocumentImages images = ImagesFor(document);
            string fragment = await Task
                .Run(() => _packager.BuildFragment(selection.Html, images, diagrams))
                .ConfigureAwait(true);

            bool wholeDocument = selection.Text.Length == 0;

            StatusText = ClipboardHtml.Set(fragment, wholeDocument ? document.Text : selection.Text, _logger)
                ? wholeDocument ? "Copied as rich text" : "Selection copied as rich text"
                : "The clipboard is in use";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not copy as rich text.");

            await _dialogs.ShowMessageAsync("Could not copy", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The picture for each diagram in the markup, by hash, fetched concurrently.
    ///
    /// A diagram that does not come back is simply absent from the dictionary and the packager
    /// drops it. Nothing is said about it: the copy succeeded, the rest of the document is on the
    /// clipboard, and a dialog about a diagram would be in the way of the paste that follows.
    /// The shell has already logged a warning if its rasterizer was the thing that failed.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, byte[]>> FetchDiagramPicturesAsync(string html)
    {
        var pictures = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        if (_host is null || DiagramPictures.HashesIn(html) is not { Count: > 0 } hashes)
        {
            return pictures;
        }

        KeyValuePair<string, byte[]?>[] fetched = await Task.WhenAll(
            hashes.Select(async hash => new KeyValuePair<string, byte[]?>(
                hash,
                await _host.RequestDiagramPngAsync(hash, forCopy: false).ConfigureAwait(true))))
            .ConfigureAwait(true);

        foreach ((string hash, byte[]? png) in fetched)
        {
            if (png is { Length: > 0 })
            {
                pictures[hash] = png;
            }
        }

        return pictures;
    }

    /// <summary>
    /// What an export asks the renderer to render: the document as it stands, numbered as its
    /// tab is, in the export theme. The live renderer answers for the document on screen, which
    /// is this one.
    /// </summary>
    private RenderRequest RenderRequestFor(MarkdownDocument document) =>
        new(document.Text, document.Path, NumberingFor(document.Id), ExportColorThemeId);

    /// <summary>
    /// Exports the active document as a self-contained HTML file.
    ///
    /// The markup comes from the live preview rather than a fresh render, so diagrams,
    /// math and highlighting are exported exactly as they appear on screen. A small dialog
    /// asks first for the page's title and whether it opens with a contents list.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task ExportHtmlAsync()
    {
        await WriteHtmlExportAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task WriteHtmlExportAsync()
    {
        if (_workspace.Active is not { } document || _documentRenderer is null)
        {
            return;
        }

        if (await _exportDialogs
                .RequestHtmlSetupAsync(document.DisplayName, SuggestedTitleOf(document), _settings.Current.HtmlDefaults)
                .ConfigureAwait(true) is not { } choice)
        {
            return;
        }

        // Saved on accepting the dialog, as the Word and PDF setups are.
        _settings.Update(s => s with { HtmlSetup = choice.Setup });

        string? path = await _fileDialogs
            .PickExportFileAsync(SuggestedExportName(document, ".html"), "HTML document", [".html", ".htm"])
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Exporting HTML...";

            // The reader's own width preference, the one the preview answers to, rather than a
            // measure the export decides for them.
            ExportOutcome outcome = await _htmlJob
                .RunAsync(
                    _documentRenderer,
                    new HtmlExportRequest(
                        RenderRequestFor(document),
                        path,
                        choice.DocumentTitle,
                        ImagesFor(document),
                        _settings.Current.PreviewMaxWidth,
                        choice.Setup))
                .ConfigureAwait(true);

            if (!outcome.Written)
            {
                await _dialogs.ShowMessageAsync(
                    "Nothing to export",
                    "The preview has not finished rendering yet. Try again in a moment.")
                    .ConfigureAwait(true);
                return;
            }

            AnnounceExport(path);

            IReadOnlyList<string> skipped =
                [.. outcome.Issues.Where(i => i.Problem == HtmlExportJob.TooLargeToEmbed).Select(i => i.Item)];

            if (skipped.Count > 0)
            {
                // The file is written and openable; what it has is a hole where a picture was.
                // Better said now than found by whoever it was sent to.
                await _dialogs.ShowMessageAsync(
                    "Some images were too large to embed",
                    "These are still linked to where they are on this machine, so they will not "
                    + "appear for anyone else:\n\n"
                    + string.Join(Environment.NewLine, skipped.Take(10))
                    + "\n\nSharing the document as a Folio embeds them whatever their size.")
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not export HTML to {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not export", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Shares the open documents as a Folio: the markdown, every image it references, and the
    /// paths repointed so the copy resolves somewhere other than this machine.
    ///
    /// Unlike the other two exports this is not about the active tab. Opening a folder makes
    /// twelve tabs, and a handbook is those twelve documents rather than whichever one is in
    /// front, so every saved tab is offered and all of them start ticked.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task ShareFolioAsync()
    {
        await WriteFolioAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// The share, inside a temporary folder that exists for exactly as long as it does.
    ///
    /// Everything a share makes along the way - reduced copies, fetched pictures, a resumed
    /// review's stand-in - goes into that one folder, and it goes when the share ends however it
    /// ends: cancelled in the preflight, cancelled at the save dialog, failed, or done. It is also
    /// registered while it lives, so closing Marqora with a preflight open still removes it - the
    /// preflight is modeless, and the window closing does not wait for this method to finish.
    /// </summary>
    private async Task WriteFolioAsync()
    {
        SweepScratchInBackground();

        FolioScratchFolder scratch;

        try
        {
            scratch = FolioScratch.Create(_logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not make a scratch folder for a Folio.");
            await _dialogs.ShowMessageAsync("Could not share", ex.Message).ConfigureAwait(true);
            return;
        }

        _liveScratch.Add(scratch);

        try
        {
            await WriteFolioCoreAsync(scratch.Path).ConfigureAwait(true);
        }
        finally
        {
            _liveScratch.Remove(scratch);
            scratch.Dispose();
        }
    }

    private async Task WriteFolioCoreAsync(string scratch)
    {
        /*
            What can be shared: every saved document, and every review resumed from its page.

            A document that has never been saved has no folder for its relative references to
            resolve against, so there is nothing to collect for it - the same rule as image paste.
            A resumed review has no folder either, but it has the pictures its page carried, so it
            is set down as a stand-in: a folder of its own inside this share's scratch folder,
            holding those pictures at the paths the text names them by. The planner then takes it
            like any saved document, except that nothing outside that folder may be collected -
            its text came from a file somebody sent. See FolioStandIn and FolioSource.ContainedOnly.
        */
        string standInRoot = Path.Combine(scratch, ".stand-in");
        Dictionary<Guid, string> standIns = [];

        // Written before the preflight opens and off the UI thread: a resumed review can carry a
        // lot of pictures, and the preflight asks for its list from its own constructor.
        foreach (MarkdownDocument document in _workspace.Documents)
        {
            if (document.Path is null
                && _snapshots.TryGetValue(document.Id, out ReviewSnapshot? snapshot)
                && snapshot is { IsResumed: true, Assets: { } assets })
            {
                string fileName = snapshot.FileName;

                try
                {
                    standIns[document.Id] = await Task
                        .Run(() => FolioStandIn.Write(standInRoot, fileName, assets).DocumentPath)
                        .ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Not offered, rather than the whole share refused for one review.
                    _logger.LogWarning(ex, "Could not set down {Document} for the Folio.", document.DisplayName);
                }
            }
        }

        // A review resumed while the preflight is open is set down the first time the list is
        // asked for, on the spot. Guarded: a stand-in that cannot be written is simply not offered.
        string? StandInFor(MarkdownDocument document)
        {
            if (standIns.TryGetValue(document.Id, out string? known))
            {
                return known;
            }

            if (document.Path is not null
                || !_snapshots.TryGetValue(document.Id, out ReviewSnapshot? snapshot)
                || snapshot is not { IsResumed: true, Assets: { } assets })
            {
                return null;
            }

            try
            {
                return standIns[document.Id] = FolioStandIn.Write(standInRoot, snapshot.FileName, assets).DocumentPath;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not set down {Document} for the Folio.", document.DisplayName);
                return null;
            }
        }

        // In tab order, rebuilt on every call: the preflight is modeless, and the workspace can
        // move underneath it.
        List<(string Path, MarkdownDocument Document)> ShareableInOrder()
        {
            List<(string, MarkdownDocument)> shareable = [];

            foreach (MarkdownDocument document in _workspace.Documents)
            {
                if ((document.Path ?? StandInFor(document)) is { } path)
                {
                    shareable.Add((path, document));
                }
            }

            return shareable;
        }

        // Path to document: a saved document's own path, or a resumed review's stand-in. What the
        // planner, the report and the page's numbering all look a document up by.
        Dictionary<string, MarkdownDocument> Shareable()
        {
            Dictionary<string, MarkdownDocument> byPath = new(StringComparer.OrdinalIgnoreCase);

            foreach ((string path, MarkdownDocument document) in ShareableInOrder())
            {
                byPath[path] = document;
            }

            return byPath;
        }

        bool IsStandIn(string path) =>
            PathContainment.Contains(standInRoot, path);

        if (Shareable().Count == 0)
        {
            await _dialogs.ShowMessageAsync(
                "Nothing to share",
                "A Folio is built from saved documents, or from reviews resumed from their page. "
                + "Save this one first and try again.")
                .ConfigureAwait(true);

            return;
        }

        /*
            Both of these are read again while the preflight is open, because it is a modeless
            window and the workspace can move underneath it. Nothing is snapshotted here.

            Rendering is what produces the link list, and it is pure, synchronous and off the
            WebView entirely - so the whole preflight runs without asking the preview anything.
            It is cached against the document text by reference: the workspace holds immutable
            records whose edits allocate a new string, so reference equality is an exact and free
            version stamp - the same trick Find All uses to know its results are stale. Without
            it every tick and every drag would re-parse every document.
        */
        Dictionary<string, (string Text, IReadOnlyList<LinkReference> Links)> parsed =
            new(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<string> Documents() => [.. ShareableInOrder().Select(s => s.Path)];

        // A resumed review is named in the preflight as its tab is, "notes.md (review)", so it
        // cannot be taken for the author's file of the same name.
        string? Describe(string path) =>
            IsStandIn(path) && Shareable().TryGetValue(path, out MarkdownDocument? document)
                ? document.DisplayName
                : null;

        FolioPlan PlanFor(
            IReadOnlyList<string> chosen,
            int maxImageWidth,
            IReadOnlyDictionary<string, string>? fetched = null)
        {
            Dictionary<string, MarkdownDocument> open = Shareable();

            List<FolioSource> sources = [];

            // In the order chosen, which is the order the list shows and the order the Folio
            // will lay the documents out in.
            foreach (string path in chosen)
            {
                if (!open.TryGetValue(path, out MarkdownDocument? document))
                {
                    continue;
                }

                if (!parsed.TryGetValue(path, out var cached)
                    || !ReferenceEquals(cached.Text, document.Text))
                {
                    cached = (document.Text, _renderer.Render(document.Text).Links);
                    parsed[path] = cached;
                }

                sources.Add(new FolioSource(path, cached.Text, cached.Links, ContainedOnly: IsStandIn(path)));
            }

            return FolioPlanner.Plan(sources, maxImageWidth, fetched);
        }

        // Explicitly without a fetched map, and not merely by default: the preflight is what the
        // author reads before deciding, so the plan behind it has to be the one where nothing has
        // been fetched yet. Naming the sites after going to them would be asking permission for
        // something already done.
        FolioChoice? choice = await _folioDialogs
            .RequestFolioAsync(Documents, (chosen, width) => PlanFor(chosen, width), Describe)
            .ConfigureAwait(true);

        if (choice is null || choice.DocumentPaths.Count == 0)
        {
            return;
        }

        FolioPlan plan = PlanFor(choice.DocumentPaths, choice.MaxImageWidth);
        string suggested = FolioManifest.SuggestedName(plan, DateTimeOffset.Now);

        string? destination = choice.Form switch
        {
            FolioForm.Zip => await _fileDialogs
                .PickExportFileAsync(suggested + ".zip", "Folio", [".zip"])
                .ConfigureAwait(true),
            FolioForm.SingleFile => await _fileDialogs
                .PickExportFileAsync(
                    FolioManifest.PageName(suggested) + ".html", "Folio", [".html", ".htm"])
                .ConfigureAwait(true),
            _ => await _fileDialogs.PickFolderAsync("Choose a folder for the Folio").ConfigureAwait(true),
        };

        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        // Not before now: canceling the file prompt cancels the share, and a share that was
        // canceled leaves the remembered order and ticks alone.
        List<string>? leftOut = choice.LeftOut.Count > 0 ? [.. choice.LeftOut] : null;

        _settings.Update(s => s with { FolioLeftOut = leftOut });

        if (choice.NewOrder is { } order)
        {
            _settings.Update(s => s with { FolioOrder = order.Order, FolioCustomOrder = order.Arrangement });
        }

        // The folder picker names somewhere that already exists, and the writer refuses to
        // write into anything that holds work - so the Folio gets a folder of its own inside it.
        if (choice.Form == FolioForm.Folder)
        {
            destination = Path.Combine(destination, suggested);
        }

        // Reduced copies live in scratch and nowhere else: a share must not edit what it is
        // sharing. The folder came from WriteFolioAsync, which removes it when this returns.

        // The report is built from the plan afterwards, so nothing needs holding here - but the
        // preflight has closed by then, and if the plan's warnings are not shown again they are
        // never shown at all. A Folio that quietly lacks what the author asked for is the one
        // outcome this feature must not produce.
        void ShowFolioReport(FolioPlan built, string output)
        {
            // What the Folio was actually made from, which is the question the heading asks.
            //
            // Not the suggested file name: that is a proposal for the save dialog, its last
            // resort is "Folio-<timestamp>" when the documents share no folder, and the author
            // may well have typed something else over it. Naming it as the source produced
            // "written from Folio-2026-09-14-100417" - a thing the reader has never seen, which
            // is not a document, and which is not even the file that was written.
            //
            // Named as the tab is, so a resumed review reads "notes.md (review)" here too.
            Dictionary<string, MarkdownDocument> byPath = Shareable();

            string NameOf(string sourcePath) =>
                byPath.TryGetValue(sourcePath, out MarkdownDocument? named)
                    ? named.DisplayName
                    : Path.GetFileName(sourcePath);

            string source = built.Documents.Count == 1
                ? NameOf(built.Documents[0].SourcePath)
                : $"{built.Documents.Count.ToString(CultureInfo.CurrentCulture)} documents";

            List<ExportIssue> issues = [];

            foreach (FolioWarning warning in built.Warnings)
            {
                if (!byPath.TryGetValue(warning.DocumentPath, out MarkdownDocument? document))
                {
                    continue;
                }

                issues.Add(new ExportIssue
                {
                    // Folio counts lines from zero, the editor from one. Converted here, once,
                    // so nothing downstream has to remember which convention it is holding.
                    Line = warning.Line + 1,
                    DocumentId = document.Id,

                    // Named on the row only when there is more than one document to tell apart.
                    DocumentName = built.Documents.Count > 1
                        ? NameOf(warning.DocumentPath)
                        : string.Empty,
                    Problem = FolioReportWording.Problem(warning.Kind),
                    Item = FolioReportWording.Item(warning),
                    IsAdvisory = warning.IsAdvisory,
                });
            }

            if (issues.Count == 0)
            {
                return;
            }

            // The buffer texts the plan was actually built from, taken from the parse cache
            // rather than read back off the workspace: an edit made while the Folio was being
            // written has already happened, and looking it up now would capture the new text
            // and quietly decide nothing had changed.
            Dictionary<Guid, string> exported = [];

            foreach (FolioDocumentPlan planned in built.Documents)
            {
                if (byPath.TryGetValue(planned.SourcePath, out MarkdownDocument? document)
                    && parsed.TryGetValue(planned.SourcePath, out var cached))
                {
                    exported[document.Id] = cached.Text;
                }
            }

            _exportReports.Show(
                new ExportIssueReport
                {
                    DocumentName = source,
                    ExportedText = exported,
                    OutputPath = output,
                    Outcome = "Folio created",

                    // Faults first, then the notes. Somebody scanning this is looking for what
                    // needs doing, and a list that opens with things needing nothing teaches
                    // them to stop reading.
                    Issues = [.. issues
                        .OrderBy(i => i.IsAdvisory)
                        .ThenBy(i => i.DocumentName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(i => i.Line)],
                },
                GoToExportedLine);
        }

        try
        {
            IsBusy = true;
            StatusText = "Building the Folio...";

            if (choice.FetchRemoteImages && plan.RemoteImages.Count > 0)
            {
                StatusText = "Fetching pictures...";

                // Fetched first, then planned again, and only then shrunk. Planning again is what
                // puts a fetched picture through the same hashing, de-duplication and relocation
                // as every other one - and shrinking last means an oversized picture from the web
                // is reduced like any other rather than slipping past the cap.
                FolioFetchResult fetch = await _folioFetcher
                    .FetchAsync(
                        plan.RemoteImages,
                        scratch,
                        new Progress<string>(text => StatusText = text))
                    .ConfigureAwait(true);

                plan = PlanFor(choice.DocumentPaths, choice.MaxImageWidth, fetch.Files);

                // Merged here rather than raised by the planner, which cannot tell a picture that
                // failed from one nobody asked for: both are simply absent from the map. Reporting
                // this from there would tell an author they had made a choice when in fact a
                // server returned an error.
                if (fetch.Failures.Count > 0)
                {
                    plan = plan with { Warnings = [.. plan.Warnings, .. fetch.Failures] };
                }
            }

            if (choice.MaxImageWidth > 0)
            {
                StatusText = "Reducing images...";

                // Before anything is written, so every form - the page, the folder and the zip -
                // takes its bytes from the same reduced copies and cannot disagree about them.
                plan = await _folioShrinker
                    .ShrinkAsync(plan, choice.MaxImageWidth, scratch)
                    .ConfigureAwait(true);
            }

            FolioManifest manifest = FolioManifest.For(plan, AppVersion.Current, Environment.MachineName);

            // Hashing and copying images is real work and none of it belongs on the UI thread.
            bool written = true;

            switch (choice.Form)
            {
                case FolioForm.Zip:
                    await Task.Run(() => _folioWriter.WriteZipAsync(plan, manifest, destination))
                        .ConfigureAwait(true);
                    break;

                case FolioForm.SingleFile:
                    written = await WriteFolioPageAsync(plan, destination, suggested, Shareable())
                        .ConfigureAwait(true);
                    break;

                default:
                    await Task.Run(() => _folioWriter.WriteFolderAsync(plan, manifest, destination))
                        .ConfigureAwait(true);
                    break;
            }

            // Announcing a file that was never written would put "Exported ..." on the status
            // line for a file that is not there.
            if (written)
            {
                AnnounceExport(destination);

                // The same window the Word export uses, for the same reason: a list of things
                // to fix is worked through rather than read once and dismissed. A prompt could
                // not take the caret to the line, could not be copied as text, and would have
                // had to cap itself at a handful of rows.
                ShowFolioReport(plan, destination);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not write a Folio to {Path}.", destination);

            await _dialogs.ShowMessageAsync("Could not share", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            // Only the busy state here: the scratch folder is removed by WriteFolioAsync, which
            // also covers the ways out that never reach this block - a cancelled preflight, a
            // cancelled save dialog.
            IsBusy = false;
        }
    }

    /// <summary>
    /// Builds the reading copy, every chosen document rendered into one page, through
    /// <see cref="FolioPageJob"/>; the shell finishes each document in a container of its own,
    /// so the preview the user is looking at is never disturbed.
    /// </summary>
    /// <returns>
    /// False when there was no shell to finish the documents with, in which case nothing was
    /// written - and the caller must not announce a file that is not there.
    /// </returns>
    /// <param name="byPath">
    /// The documents by the path the plan knows them by: a saved document's own, or a resumed
    /// review's stand-in.
    /// </param>
    private async Task<bool> WriteFolioPageAsync(
        FolioPlan plan,
        string path,
        string title,
        IReadOnlyDictionary<string, MarkdownDocument> byPath)
    {
        if (_documentRenderer is null)
        {
            _logger.LogWarning("Cannot build a Folio page: the preview is not attached.");

            return false;
        }

        // Every document's numbering settled here, before the first render: a preference
        // changed while a long export is running must not number the first half of a
        // collection and not the second.
        //
        // One answer per document rather than one for the Folio, because a reader can stand
        // a single tab down - see _numberingOverrides - and a collection is exactly where
        // that matters: one contributor's chapter numbering its own headings does not make
        // the other eleven unnumbered. Keyed by path, as the planner keys its own lookup,
        // because a plan carries where a document came from rather than which tab it is.
        //
        // A planned document with no open tab cannot happen - the picker offers only what is
        // open - but it falls back to the preference rather than to Off, which is what a
        // document nobody has spoken for is numbered with everywhere else.
        Dictionary<string, HeadingNumbering> numbering = byPath
            .ToDictionary(p => p.Key, p => NumberingFor(p.Value.Id), StringComparer.OrdinalIgnoreCase);

        ExportOutcome outcome = await _folioPageJob
            .RunAsync(
                _documentRenderer,
                new FolioPageRequest(
                    plan,
                    path,
                    title,
                    numbering,
                    _settings.Current.HeadingNumbering,
                    _settings.Current.PreviewMaxWidth,
                    AppVersion.Current,
                    Environment.MachineName),
                new StatusLine(text => StatusText = text))
            .ConfigureAwait(true);

        return outcome.Written;
    }

    /// <summary>
    /// A job's progress, straight onto the status line. Not <see cref="Progress{T}"/>, which
    /// posts each report for later: the jobs run on the UI thread, and a report arriving after
    /// the export had announced itself would put "Writing..." back over "Exported ...".
    /// </summary>
    private sealed class StatusLine(Action<string> show) : IProgress<string>
    {
        public void Report(string value) => show(value);
    }

    /// <summary>
    /// Opens a Folio: picks one, unpacks it to a folder, and opens what came out.
    ///
    /// Its own command rather than a filter on <c>File, Open</c>, because that picker offers
    /// markdown and a Folio is an .html file - and because unpacking writes a folder full of
    /// documents, which is not what anyone means by opening a file.
    /// </summary>
    [RelayCommand]
    private async Task OpenFolioAsync()
    {
        string? path = await _fileDialogs
            .PickImportFileAsync("Open a Folio", "Folio", [".html", ".htm"])
            .ConfigureAwait(true);

        if (!string.IsNullOrWhiteSpace(path))
        {
            await UnpackFolioAsync(path).ConfigureAwait(true);
        }

        RestoreDocumentFocusAfterChrome();
    }

    /// <summary>
    /// Whether a file announces itself as a Folio, judged from its head.
    ///
    /// Cheap on purpose: the payload sits at the end of a file that can be twenty megabytes, and
    /// this question is asked of every file dropped on the window. The marker is in the first
    /// kilobyte, so a few of them is enough to answer it.
    /// </summary>
    private bool LooksLikeFolio(string path)
    {
        if (!IsHtml(path))
        {
            return false;
        }

        try
        {
            using var reader = new StreamReader(path);

            Span<char> head = stackalloc char[4096];

            return FolioPayload.IsFolio(new string(head[..reader.Read(head)]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not look at {Path} to see whether it is a Folio.", path);

            return false;
        }
    }

    /// <summary>
    /// Takes a Folio apart into a folder of its own and opens the documents that came out.
    ///
    /// The folder is named after the Folio and created beside wherever the user points, never
    /// written into something that already holds work - a share that quietly overwrites a
    /// document is the one failure this feature must not have.
    /// </summary>
    private async Task UnpackFolioAsync(string path)
    {
        string html;

        try
        {
            html = await File.ReadAllTextAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read the Folio {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not open", ex.Message).ConfigureAwait(true);

            return;
        }

        if (FolioPayload.TryDecode(html) is not { } payload)
        {
            await _dialogs.ShowMessageAsync(
                "Nothing to unpack",
                "This looks like a Folio but does not carry its documents, so there is nothing "
                + "to take out of it. It can still be read in a browser.")
                .ConfigureAwait(true);

            return;
        }

        string? parent = await _fileDialogs.PickFolderAsync("Choose where to unpack the Folio").ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(parent))
        {
            return;
        }

        string target = Path.Combine(parent, DocumentAssets.Slug(Path.GetFileNameWithoutExtension(path)));

        try
        {
            IsBusy = true;
            StatusText = "Unpacking the Folio...";

            FolioUnpackResult result = await Task
                .Run(() => FolioUnpacker.Unpack(html, payload, target))
                .ConfigureAwait(true);

            await OpenManyAsync(
                result.Documents,
                $"Unpacked {Count(result.Documents.Count, "document")} and "
                + $"{Count(result.Images, "image")}")
                .ConfigureAwait(true);

            if (result.Refused.Count > 0)
            {
                // Said rather than swallowed. A Folio that unpacks nine documents out of ten
                // must not look like one that unpacked all ten.
                await _dialogs.ShowMessageAsync(
                    "Some of the Folio was left out",
                    string.Join(Environment.NewLine, result.Refused.Take(10)))
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not unpack the Folio {Path} into {Target}.", path, target);
            await _dialogs.ShowMessageAsync("Could not unpack", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }

        static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
    }

    /// <summary>
    /// Exports the active document as a Word file, after asking for page setup.
    ///
    /// The one export that does not simply carry the preview across. Word has no use for
    /// HTML, so the markdown is walked again into Word's own constructs - real heading
    /// styles, real numbering, real tables and footnotes - and the preview is asked only for
    /// the three things a browser alone can produce: the pictures mermaid drew, the layout
    /// KaTeX gave the equations, and the colors highlight.js put on the code.
    ///
    /// Which is why this cannot refuse the way the HTML export does. A preview that has not
    /// caught up costs a Word file its colors and its diagrams; it does not stop one being
    /// written.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task ExportWordAsync()
    {
        await WriteWordExportAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task WriteWordExportAsync()
    {
        if (_workspace.Active is not { } document || _documentRenderer is null)
        {
            return;
        }

        if (await _exportDialogs
                .RequestDocxSetupAsync(document.DisplayName, SuggestedTitleOf(document), _settings.Current.DocxDefaults, _settings.Current.LayoutDefaults)
                .ConfigureAwait(true) is not { } choice)
        {
            return;
        }

        DocxExportSetup setup = choice.Setup;
        ExportLayout layout = choice.Layout;

        // Saved on accepting the dialog rather than on a successful write, the same rule the
        // PDF path follows: the answer is what the user chose, and a failed export does not
        // make it the wrong choice.
        _settings.Update(s => s.WithLayout(layout) with { DocxSetup = setup });

        string? path = await _fileDialogs
            .PickExportFileAsync(SuggestedExportName(document, ".docx"), "Word document", [".docx"])
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Exporting Word document...";

            string markdown = document.Text;
            // The name from the dialog's Document name box: the title page, header and Title
            // property carry it, whatever the front matter says.
            string title = choice.DocumentTitle;

            // Drawn by a browser of its own rather than the preview, so what the preview is
            // doing - re-rendering, showing another tab - has no part in the file (CLI-ARC-07).
            // The preview stands in only if that browser could not be started.
            IDocumentRenderer renderer = await _exportRenderHost
                .GetAsync(PreviewPreferences.FromSettings(_settings.Current), ExportColorThemeId)
                .ConfigureAwait(true) ?? _documentRenderer;

            // The numbering in the request is this document's answer, not the preference: a tab
            // whose numbers were switched off because the author writes their own must not
            // export with both sets. What is on screen is what goes into the file.
            ExportOutcome outcome = await _wordJob
                .RunAsync(
                    renderer,
                    new WordExportRequest(
                        RenderRequestFor(document),
                        path,
                        title,
                        setup,
                        layout,
                        ImagesFor(document),
                        ChosenColorThemes.Export))
                .ConfigureAwait(true);

            IReadOnlyList<ExportIssue> issues = outcome.Issues;

            AnnounceExport(path);

            // A window rather than a prompt, and it stays up while the reader works through it.
            // The text that was exported travels with the report: it is how the window notices
            // that the document has moved on and its line numbers have stopped being true.
            _exportReports.Show(
                new ExportIssueReport
                {
                    DocumentName = document.DisplayName,
                    ExportedText = new Dictionary<Guid, string> { [document.Id] = markdown },
                    OutputPath = path,
                    Outcome = "Word document exported",

                    // Every issue names the one document, so no row shows a name - a column
                    // repeating the same value on every line is read once and then ignored.
                    Issues = [.. issues.Select(i => i with { DocumentId = document.Id })],
                },
                GoToExportedLine);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogError(ex, "Could not export a Word document to {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not export", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Exports the active document as a PDF, after asking for page setup.</summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task ExportPdfAsync()
    {
        await WritePdfExportAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task WritePdfExportAsync()
    {
        if (_workspace.Active is not { } document || _documentRenderer is null)
        {
            return;
        }

        if (await _exportDialogs
                .RequestPdfSetupAsync(document.DisplayName, SuggestedTitleOf(document), _settings.Current.PdfDefaults, _settings.Current.LayoutDefaults)
                .ConfigureAwait(true) is not { } choice)
        {
            return;
        }

        PdfPageSetup setup = choice.Setup;

        // Saved on accepting the dialog rather than on a successful write: the answer is
        // what the user chose, and a failed export does not make it the wrong choice.
        _settings.Update(s => s.WithLayout(choice.Layout) with { PdfSetup = setup });

        string? path = await _fileDialogs
            .PickExportFileAsync(SuggestedExportName(document, ".pdf"), "PDF document", [".pdf"])
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Exporting PDF...";

            // The text the PDF was made from, kept for the report: it is how the report notices
            // the document moving on beneath it, and what its picture rows are checked against.
            string markdown = document.Text;

            ExportOutcome outcome = await _pdfJob
                .RunAsync(
                    _documentRenderer,
                    new PdfExportRequest(RenderRequestFor(document), path, choice.DocumentTitle, setup, FurnitureFor(document, choice.DocumentTitle)))
                .ConfigureAwait(true);

            AnnounceExport(path);

            // Said when it happens, because the reader asked for the paged engine and the file
            // they got has none of what it adds - no page numbers, no contents - at a smaller
            // size. The log says why.
            if (outcome.Engine == PrintEngine.Classic)
            {
                StatusText += " (with the classic engine; the paged engine could not finish)";
            }

            // The renderer's rows and the pictures the PDF leaves out, in line order.
            IReadOnlyList<ExportIssue> issues = outcome.Issues;

            // Only when something is missing, as the Folio's report is: a PDF that came out
            // whole is announced in the status bar, and a window saying so would be noise.
            if (issues.Count > 0)
            {
                _exportReports.Show(
                    new ExportIssueReport
                    {
                        DocumentName = choice.DocumentTitle,
                        ExportedText = new Dictionary<Guid, string> { [document.Id] = markdown },
                        OutputPath = path,
                        Outcome = "PDF exported",
                        Issues = [.. issues.Select(i => i with { DocumentId = document.Id })],
                    },
                    GoToExportedLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogError(ex, "Could not export PDF to {Path}.", path);
            await _dialogs.ShowMessageAsync("Could not export", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Prints the preview, as opposed to exporting it to a file.
    ///
    /// Two steps, and the app owns both: the Windows print dialog asks which printer, then
    /// the preview is printed to it. Neither dialog the WebView can raise is any use - one
    /// is a browser window that prints a browser's header and footer, the other never
    /// appears at all - and printing this way is what allows that band to be switched off.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task PrintAsync()
    {
        await SendToPrinterAsync().ConfigureAwait(true);

        RestoreDocumentFocusAfterChrome();
    }

    private async Task SendToPrinterAsync()
    {
        if (_host is null || _workspace.Active is not { } document)
        {
            return;
        }

        // Paper and orientation come from the dialog; margins have no field in it, so they come
        // from the same page setup a PDF export starts on - which is now the one
        // held in preferences, so paper chosen once applies to both. The cover, contents and
        // header boxes are the shared layout, shown in the dialog and saved on Print the way
        // the export dialogs save theirs.
        PdfPageSetup setup = _settings.Current.PdfDefaults;

        if (await _printDialogs
                .PickPrinterAsync(setup, _settings.Current.LayoutDefaults, SuggestedTitleOf(document))
                .ConfigureAwait(true) is not { } choice)
        {
            return;
        }

        PrintJob job = choice.Setup;

        // The layout boxes and the shading box are the shared answers the export dialogs show;
        // answered here, they are the answer there too.
        _settings.Update(s => s.WithLayout(choice.Layout) with
        {
            PdfSetup = s.PdfDefaults with { IncludeBackgrounds = job.IncludeBackgrounds },
        });

        try
        {
            IsBusy = true;
            StatusText = $"Printing to {job.PrinterName}...";

            PrintEngine engine = await _host
                .PrintAsync(job, choice.DocumentTitle, FurnitureFor(document, choice.DocumentTitle))
                .ConfigureAwait(true);

            StatusText = $"Sent to {job.PrinterName}";

            if (engine == PrintEngine.Classic)
            {
                StatusText += " (with the classic engine; the paged engine could not lay it out)";
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _logger.LogError(ex, "Could not print to {Printer}.", job.PrinterName);
            await _dialogs.ShowMessageAsync("Could not print", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The document's own name with the export extension, so exporting notes.md offers
    /// notes.pdf. An unsaved document has no name to borrow, so it falls back to Untitled.
    /// </summary>
    private static string SuggestedExportName(MarkdownDocument document, string extension) =>
        document.Path is { } path
            ? Path.GetFileNameWithoutExtension(path) + extension
            : "Untitled" + extension;

    /// <summary>
    /// What the Document name box in Export to Word, Export to PDF and Print starts with: the
    /// front matter's title, or the file name without its extension. What the user leaves in
    /// the box is what the file or print job calls itself.
    /// </summary>
    private static string SuggestedTitleOf(MarkdownDocument document) =>
        PaperFurnitureFor.SuggestedTitle(document.Text, document.DisplayName);

    /// <summary>
    /// The paper furniture for a document: the shared <see cref="ExportLayout"/>, as last saved,
    /// resolved against this document and its own numbering, with the cover carrying
    /// <paramref name="title"/> - the name from the dialog's Document name box.
    /// </summary>
    private PaperFurniture FurnitureFor(MarkdownDocument document, string title) =>
        PaperFurnitureFor.Document(document.Text, title, _settings.Current.LayoutDefaults, NumberingFor(document.Id));

    /// <summary>
    /// Puts an export on the status line, and stops there. What was written is deliberately
    /// not opened: the file is the point, and a reader or a browser arriving in front of the
    /// window is the export interrupting the work that asked for it. The picker already chose
    /// the location and this names the file, which is all that is needed to go and find it.
    /// </summary>
    private void AnnounceExport(string path) =>
        StatusText = $"Exported {Path.GetFileName(path)}";

    /// <summary>Ends the Word export's own browser, at shutdown; see <see cref="ExportRenderHost"/>.</summary>
    public void EndExportRenderer() => _exportRenderHost.End();

    // ------------------------------------------------------------------ one diagram

    /*
        Copying the diagram the preview menu was raised on, in the two formats its pop-out
        window offers for the one it is showing.

        Each takes what the right-click captured rather than looking the diagram up again:
        the markup is what was on screen when the menu went up, and the hash names it for
        the rasterizing, which has to happen back in the shell.
    */

    /// <summary>
    /// Copies one diagram's markup, as the menu's Copy as SVG.
    ///
    /// Asked of the shell rather than taken from what the preview shows, because a copy is
    /// drawn light whatever the window is wearing - see <see cref="IPreviewHost.RequestDiagramSvgAsync"/>.
    /// </summary>
    public async Task CopyDiagramSvgAsync(string hash)
    {
        if (_host is null)
        {
            return;
        }

        string? svg = await _host.RequestDiagramSvgAsync(hash).ConfigureAwait(true);

        if (svg is null)
        {
            StatusText = "That diagram could not be copied";
            return;
        }

        if (ClipboardText.Set(svg, _logger))
        {
            StatusText = "Diagram copied";
        }
    }

    /// <summary>
    /// Copies one diagram as a picture.
    ///
    /// The shell rasterizes it, because that is where the diagram is laid out and where the
    /// pop-out window's own Copy as PNG does the same work; this side only writes what comes
    /// back onto the clipboard.
    /// </summary>
    public async Task CopyDiagramPngAsync(string hash)
    {
        if (_host is null)
        {
            return;
        }

        byte[]? png = await _host.RequestDiagramPngAsync(hash, forCopy: true).ConfigureAwait(true);

        if (png is null)
        {
            StatusText = "That diagram could not be copied";
            return;
        }

        if (await ClipboardImage.SetAsync(png, _logger).ConfigureAwait(true))
        {
            StatusText = "Diagram copied";
        }
    }


    // ------------------------------------------------------------------ scrolling

    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private Task ScrollToTopAsync() => ScrollToEdgeAsync(toEnd: false);

    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private Task ScrollToBottomAsync() => ScrollToEdgeAsync(toEnd: true);

    /// <summary>
    /// Moves the pane the user was last in. With scroll sync on in split view both panes go,
    /// because leaving them deliberately misaligned would undo the point of the sync.
    /// </summary>
    private Task ScrollToEdgeAsync(bool toEnd)
    {
        if (_host is null)
        {
            return Task.CompletedTask;
        }

        bool both = ViewMode == ViewMode.SideBySide && ScrollSyncEnabled;

        return _host.ScrollToEdgeAsync(ActivePane, toEnd, both);
    }

    // ----------------------------------------------------------------- authoring

    /// <summary>
    /// Applies one of the Format menu's markdown commands to whatever is selected.
    ///
    /// One command covers the whole menu, taking the construct's name as its parameter,
    /// the same way <see cref="EditActionCommand"/> covers the Edit menu. Unlike the
    /// formatter, this reads the selection and the lines around it back from the editor
    /// rather than using this class's own copy of the document, which trails a keystroke
    /// behind and would make a fast Ctrl+B act on stale text.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task ApplyMarkdownAsync(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        if (!TryParseMarkdownCommand(command, out MarkdownEditCommand parsed))
        {
            _logger.LogDebug("Ignoring unknown authoring command {Command}.", command);

            return;
        }

        await RunEditAsync(context => _editor.Apply(parsed, context), command, EditContextScopes.For(parsed))
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Sets a text or background color on the selection, or on the colored phrase the caret is
    /// in. The parameter is the kind and the name together - <c>text:red</c>, <c>fill:yellow</c>,
    /// <c>fill:none</c> - so one command serves every swatch, the right-click menu and the
    /// shortcuts.
    ///
    /// The whole document is read, not a window of lines: whether the caret is in a code fence,
    /// and how far a colored note runs, are only known from the top of the file.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task ApplyColorAsync(string? parameter)
    {
        if (!TryParseColor(parameter, out ColorKind kind, out string? name))
        {
            _logger.LogDebug("Ignoring unknown color command {Command}.", parameter);

            return;
        }

        string what = kind == ColorKind.Text ? "Text color" : "Background color";

        // The shortcut says nothing afterward: whoever pressed it knows it. A pick by mouse, or the
        // button's main part, is followed by the sentence naming the shortcut that repeats it,
        // which is how anyone who never opens the cheatsheet finds out (8.4, F1).
        bool teach = name is not null && name != LastColorName;

        // "last" is the shortcut and "again" the button's main part; both apply the color
        // picked last. Any other name is a pick, and a pick becomes the color applied next. None
        // is not a color, so it is not kept.
        if (name is LastColorName or AgainColorName)
        {
            name = kind == ColorKind.Text ? LastTextColor : LastFillColor;
        }
        else if (name is not null && IsPaletteColor(kind, name))
        {
            RememberColor(kind, name);
        }

        bool applied = await RunEditAsync(context => _editor.ApplyColor(kind, name, context), what, EditContextScope.Document)
            .ConfigureAwait(true);

        // Only after edits went in, so the sentence never covers a refusal's reason.
        if (applied && teach && IsPaletteColor(kind, name))
        {
            StatusText = kind == ColorKind.Text
                ? $"{ColorTitle(name!)} text. Ctrl+Shift+J applies it again."
                : $"{ColorTitle(name!)} background. Ctrl+Shift+G applies it again.";
        }
    }

    /// <summary>The name that stands for "whichever color was picked last", from the shortcut: <c>text:last</c>.</summary>
    private const string LastColorName = "last";

    /// <summary>The same color as <see cref="LastColorName"/>, from the split button's main part, which teaches the shortcut.</summary>
    private const string AgainColorName = "again";

    private static string ColorTitle(string name) => char.ToUpperInvariant(name[0]) + name[1..];

    // ---------------------------------------------------------------- format painter

    /// <summary>
    /// The colors Copy Format took, for Paste Format to paint. Held
    /// for the session, like the clipboard: never saved, never written into a document.
    /// </summary>
    private DocumentColors? _copiedFormat;

    /// <summary>
    /// Copy Format: reads the colors at the caret's phrase, or the selection's first character,
    /// and holds them. A read, not an edit, so it works on a read-only document and does not go
    /// through <see cref="RunEditAsync"/>, which refuses one (P4). Where there are no colors to
    /// copy the reason goes on the status line and what was held before is kept, so a stray press
    /// on plain text never turns the next paste into an eraser (P3).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyFormat))]
    private async Task CopyFormatAsync()
    {
        // A new copy puts the brush down: it was armed with the colors copied before (8.3).
        IsFormatBrushArmed = false;

        if (await ReadFormatAsync().ConfigureAwait(true) is { } colors)
        {
            StatusText = $"Format copied: {DescribeColors(colors)}. Ctrl+Shift+P paints it.";
        }
    }

    /// <summary>
    /// Reads the colors at the caret and holds them, shared by Copy Format and the brush. Answers
    /// the colors, or null with the reason already on the status line; either way the keyboard
    /// goes back to the editor, as it does after a refused edit.
    /// </summary>
    private async Task<DocumentColors?> ReadFormatAsync()
    {
        // Checked here as well as in CanExecute, which an accelerator's Execute does not consult.
        if (_host is null || !CanCopyFormat || _editInFlight)
        {
            return null;
        }

        try
        {
            if (await _host.GetEditContextAsync(EditContextScope.Document).ConfigureAwait(true) is not { } context)
            {
                return null;
            }

            ColorReading reading = _editor.ReadColors(context);

            if (reading.Colors is { } colors)
            {
                _copiedFormat = colors;
            }
            else if (reading.Refusal is { } refusal)
            {
                StatusText = refusal;
            }

            await _host.FocusEditorAsync().ConfigureAwait(true);

            return reading.Colors;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Copy Format failed.");

            return null;
        }
    }

    /// <summary>
    /// Paste Format: gives the selection, or the caret's phrase or word, exactly the copied
    /// colors, replacing both kinds (P2). With nothing copied yet it says how to copy one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task PasteFormatAsync()
    {
        if (_copiedFormat is not { } colors)
        {
            if (!RefuseActiveIfReadOnly(PasteFormatName))
            {
                StatusText = "Copy a format first: Ctrl+Shift+E with the cursor in colored text.";
            }

            return;
        }

        await RunEditAsync(context => _editor.ApplyColors(colors, context), PasteFormatName, EditContextScope.Document)
            .ConfigureAwait(true);
    }

    private const string PasteFormatName = "Paste Format";

    /// <summary>"red text on yellow", "red text", or "a yellow background", for the status line.</summary>
    private static string DescribeColors(DocumentColors colors) => (colors.Text, colors.Fill) switch
    {
        ({ } text, { } fill) => $"{text} text on {fill}",
        ({ } text, null) => $"{text} text",
        (null, { } fill) => $"a {fill} background",
        _ => "no colors",
    };

    /// <summary>
    /// The text color the Text Color button and Ctrl+Shift+J apply, which its stripe shows.
    /// Kept in settings, never in a document.
    /// </summary>
    [ObservableProperty]
    public partial string LastTextColor { get; set; } = AppSettings.DefaultTextColor;

    /// <summary>The background color the Background Color button and Ctrl+Shift+G apply.</summary>
    [ObservableProperty]
    public partial string LastFillColor { get; set; } = AppSettings.DefaultFillColor;

    /// <summary>The swatches, in the order the flyout and the right-click menu show them.</summary>
    public static IReadOnlyList<string> ColorNames(ColorKind kind) =>
        kind == ColorKind.Text ? ThemeSlots.TextColorNames : ThemeSlots.TextFillNames;

    private static bool IsPaletteColor(ColorKind kind, string? name) =>
        name is not null && ColorNames(kind).Contains(name, StringComparer.Ordinal);

    private void RememberColor(ColorKind kind, string name)
    {
        if (kind == ColorKind.Text && name != LastTextColor)
        {
            LastTextColor = name;
            _settings.Update(s => s with { LastTextColor = name });
        }
        else if (kind == ColorKind.Fill && name != LastFillColor)
        {
            LastFillColor = name;
            _settings.Update(s => s with { LastFillColor = name });
        }
    }

    /// <summary>
    /// Reads <c>text:red</c> or <c>fill:none</c>. The name is not checked against the palette here;
    /// the editor ignores one it does not know, so the palette is listed in one place.
    /// </summary>
    private static bool TryParseColor(string? parameter, out ColorKind kind, out string? name)
    {
        kind = default;
        name = null;

        if (parameter?.Split(':') is not [string kindText, string nameText] || nameText.Length == 0)
        {
            return false;
        }

        switch (kindText)
        {
            case "text":
                kind = ColorKind.Text;
                break;
            case "fill":
                kind = ColorKind.Fill;
                break;
            default:
                return false;
        }

        name = nameText == "none" ? null : nameText;

        return true;
    }

    /// <summary>
    /// Whether the caret or the selection reaches into a numbered list, as Renumber List itself
    /// reads one: an item line, a paragraph or nested list under an item, or a selection that
    /// starts outside a list and covers one. Format > Renumber List grays on it and the source
    /// pane's right-click item hides on it, so neither offers a command that would only say it
    /// did nothing.
    ///
    /// Read from the app's copy of the document, which lags the editor by a debounce, so it is
    /// refreshed with the status report: that one arrives after the text does, after an edit as
    /// well as a caret move. True while nothing is known (no selection reported yet for this
    /// document, or one too large to ship), which leaves the item as it always was.
    /// </summary>
    public bool IsCaretInNumberedList { get; private set; } = true;

    /// <summary>Format > Renumber List can act: a numbered list at the caret, in a document that can be written.</summary>
    public bool CanRenumberList => CanFormat && IsCaretInNumberedList;

    /// <summary>The selection the shell last reported, in document lines, and whose it was.</summary>
    private TextRange? _caretSelection;

    private Guid _caretSelectionDocument;

    /// <summary>
    /// Asks the same reader Renumber List uses whether the last reported selection reaches into a
    /// numbered list. Announces only on a real change: this drives IsEnabled, which nothing flips
    /// behind the binding's back.
    /// </summary>
    private void RefreshCaretNumberedList()
    {
        bool inList = true;

        if (_workspace.Active is { Id: var id, Text: { } text }
            && id == _caretSelectionDocument
            && _caretSelection is { } selection)
        {
            inList = _editor.DescribeOrderedList(new EditContext(CaretSourceLines(text), 0, selection)) is not null;
        }

        if (inList == IsCaretInNumberedList)
        {
            return;
        }

        IsCaretInNumberedList = inList;

        OnPropertyChanged(nameof(IsCaretInNumberedList));
        OnPropertyChanged(nameof(CanRenumberList));
        RenumberListCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Renumbers the numbered list at the caret, or the lists the selection touches, as all 0s,
    /// all 1s or 1, 2, 3 - whichever the prompt is answered with.
    ///
    /// The shape of <see cref="RunEditAsync"/> with a question in the middle, which is why it is
    /// not simply another <see cref="MarkdownEditCommand"/>: what the prompt opens on, and whether
    /// it can offer 0s at all, depends on the list, so the lines are read before it is shown and
    /// the edits worked out from those same lines after. The prompt is a ContentDialog, so nothing
    /// can be typed while it is up; the version check in the shell is there if that ever changes.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRenumberList))]
    private async Task RenumberListAsync()
    {
        if (RefuseActiveIfReadOnly("renumbering the list"))
        {
            return;
        }

        if (_host is null || !CanFormat || _editInFlight)
        {
            return;
        }

        _editInFlight = true;

        try
        {
            // The whole document: a list's first item is at no known distance above the caret.
            if (await _host.GetEditContextAsync(EditContextScope.Document).ConfigureAwait(true) is not { } context)
            {
                return;
            }

            if (_editor.DescribeOrderedList(context) is not { } list)
            {
                StatusText = "Renumber List did nothing: the caret is not in a numbered list";
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            if (await _formatDialogs.RequestListNumberingAsync(list).ConfigureAwait(true) is not { } numbering)
            {
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            EditResult result = _editor.RenumberList(numbering, context);

            if (result.IsEmpty)
            {
                StatusText = "Nothing to change: the list is already numbered that way";
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return;
            }

            // The prompt was a wait, and typing or a tab switch during it makes the editor drop
            // the batch rather than write at offsets that have stopped meaning anything.
            if (!await _host.ApplyEditsAsync(result, context.DocumentId, context.Version).ConfigureAwait(true))
            {
                StatusText = "Renumber List did nothing: the document changed while it was working";

                return;
            }

            string items = list.Items == 1 ? "1 item" : $"{list.Items} items";
            string how = numbering switch
            {
                ListNumbering.Zeros => "as all 0s",
                ListNumbering.Ones => "as all 1s",
                _ => "as 1, 2, 3",
            };

            StatusText = $"Renumbered {items} {how}. Ctrl+Z undoes it";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Renumber List failed.");
        }
        finally
        {
            _editInFlight = false;
        }
    }

    /// <summary>
    /// Puts a snippet in at the caret, and — for the callouts, and any snippet of the user's own
    /// carrying <c>$SEL</c> — takes the selection or the caret's paragraph in with it.
    ///
    /// The scope is asked of the body rather than fixed, because only a capturing snippet needs
    /// the whole document, and every snippet is a round trip that has to carry the lines back.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private async Task InsertSnippetAsync(Snippet? snippet)
    {
        if (snippet is null)
        {
            return;
        }

        // Read now rather than when the menu was built, so a snippet edited in another
        // editor since then is the one that gets inserted.
        string? body = await _snippets.ReadBodyAsync(snippet).ConfigureAwait(true);

        if (string.IsNullOrEmpty(body))
        {
            StatusText = $"Could not read {snippet.Name}";

            return;
        }

        await RunEditAsync(
                context => _editor.Insert(body, context),
                snippet.Name,
                EditContextScopes.ForSnippet(body))
            .ConfigureAwait(true);

        StatusText = $"Inserted {snippet.Name}";
    }

    /// <summary>
    /// The snippets to show in a menu. Gathered afresh every time one opens, which is what
    /// spares the app a folder watcher.
    /// </summary>
    public IReadOnlyList<Snippet> ListSnippets(SnippetGroup group) => _snippets.List(group);

    /// <summary>
    /// Applied from the shell as the caret moves. A null context means the selection was
    /// too large to report on, which reads as nothing active.
    ///
    /// Every property is re-announced afterwards whether or not it changed, and that is the
    /// whole point of doing it by hand. A ToggleButton flips itself the moment it is
    /// clicked, and a one-way binding only pushes back when the source raises a change — so
    /// a click that leaves the state exactly as it was would leave the button stuck on,
    /// with nothing to ever turn it off again.
    /// </summary>
    public void UpdateMarkState(EditContext? context)
    {
        MarkdownMarkState marks = context is null ? MarkdownMarkState.None : _editor.Describe(context);

        // Kept for Renumber List, which is worked out when the status report follows. A selection
        // too large to ship is not known, and unknown leaves the item lit.
        _caretSelection = context?.Selection;
        _caretSelectionDocument = context?.DocumentId ?? Guid.Empty;

        // Copy Table As names the rows a selection covers before it is clicked.
        RefreshSelectedTableRows(CaretInTable ? TableAtLine(CursorLine - 1) : null);

        IsBoldActive = marks.Bold;
        IsItalicActive = marks.Italic;
        IsStrikethroughActive = marks.Strikethrough;
        IsInlineCodeActive = marks.InlineCode;
        IsBulletListActive = marks.BulletList;
        IsNumberedListActive = marks.NumberedList;
        IsTaskListActive = marks.TaskList;
        IsBlockquoteActive = marks.Blockquote;
        HeadingLabel = marks.HeadingLevel > 0 ? $"H{marks.HeadingLevel}" : "Heading";

        OnPropertyChanged(nameof(IsBoldActive));
        OnPropertyChanged(nameof(IsItalicActive));
        OnPropertyChanged(nameof(IsStrikethroughActive));
        OnPropertyChanged(nameof(IsInlineCodeActive));
        OnPropertyChanged(nameof(IsBulletListActive));
        OnPropertyChanged(nameof(IsNumberedListActive));
        OnPropertyChanged(nameof(IsTaskListActive));
        OnPropertyChanged(nameof(IsBlockquoteActive));
        OnPropertyChanged(nameof(HeadingLabel));
    }

    /// <summary>
    /// Applied from the shell whenever the undo stack could have moved: an edit, an undo,
    /// a redo, a reformat, or a switch to a tab with a history of its own.
    ///
    /// Unlike <see cref="UpdateMarkState"/> this announces only on a real change. These
    /// drive IsEnabled rather than IsChecked, and nothing flips them behind the binding's
    /// back the way a clicked ToggleButton does, so there is nothing to correct.
    /// </summary>
    public void UpdateHistoryState(bool canUndo, bool canRedo)
    {
        if (_shellCanUndo != canUndo)
        {
            _shellCanUndo = canUndo;
            OnPropertyChanged(nameof(CanUndo));
        }

        if (_shellCanRedo != canRedo)
        {
            _shellCanRedo = canRedo;
            OnPropertyChanged(nameof(CanRedo));
        }
    }

    /// <summary>
    /// The shape every authoring action takes: read the live selection from the editor,
    /// work out the edits, hand them back.
    ///
    /// Shared between the markdown commands and snippet insertion so the focus handling
    /// and the error handling exist once rather than twice.
    ///
    /// Answers whether edits went in, so a caller with something to say afterward - the color
    /// command's reminder of its shortcut - says it only when there is something to follow, and
    /// never over a refusal's reason.
    /// </summary>
    private async Task<bool> RunEditAsync(
        Func<EditContext, EditResult> compute,
        string what,
        EditContextScope scope = EditContextScope.Selection,
        EditGate gate = EditGate.Caret,
        Guid expectedDocument = default)
    {
        // Said before the CanFormat check below, which already covers read-only but covers it
        // silently - it is one predicate standing for half a dozen reasons a command might be
        // unavailable, and a command that does nothing without saying why is the complaint this
        // whole feature would otherwise create.
        if (RefuseActiveIfReadOnly(what))
        {
            return false;
        }

        // Checked here rather than trusting CanExecute: the accelerators call Execute
        // directly, and ICommand.Execute does not consult it. One predicate, four entry
        // points — menu, toolbar, window accelerator and the shell's own keybindings.
        if (_host is null || !(gate == EditGate.Caret ? CanFormat : CanWriteFromChrome))
        {
            return false;
        }

        // Every authoring command is a round trip, so two of them overlapping would each compute
        // against a document the other is about to change. That never came up while these were
        // all on deliberate chords; Tab auto-repeats, and holding it would otherwise open a fresh
        // request every few milliseconds. The version check in the shell is the backstop, but
        // dropping the overlap here is what makes a held key do one predictable thing.
        if (_editInFlight)
        {
            return false;
        }

        _editInFlight = true;

        try
        {
            if (await _host.GetEditContextAsync(scope).ConfigureAwait(true) is not { } context)
            {
                return false;
            }

            // A caller that did its own waiting first (saving a pasted picture) names the document
            // it was working for; the editor answering for another one means the tab changed.
            if (expectedDocument != Guid.Empty && context.DocumentId != expectedDocument)
            {
                return false;
            }

            EditResult result = compute(context);

            if (!result.IsEmpty)
            {
                return await _host.ApplyEditsAsync(result, context.DocumentId, context.Version).ConfigureAwait(true);
            }
            else
            {
                // A command that refused says why: a click that does nothing silently looks
                // like a broken button.
                if (result.Refusal is { } refusal)
                {
                    StatusText = refusal;
                }

                // Applying edits hands focus back to the editor. A command that decided to
                // do nothing must too, or focus stays on the toolbar button that was just
                // clicked and the next keystroke is lost.
                await _host.FocusEditorAsync().ConfigureAwait(true);

                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{What} failed.", what);

            return false;
        }
        finally
        {
            _editInFlight = false;
        }
    }

    /// <summary>Whether an authoring round trip is already out; see <see cref="RunEditAsync"/>.</summary>
    private bool _editInFlight;

    /// <summary>
    /// Matches a menu parameter or shortcut name against the command enum. The names line
    /// up by design, so the menu, the accelerators and the shell all spell each command
    /// the same way.
    /// </summary>
    private static bool TryParseMarkdownCommand(string name, out MarkdownEditCommand command)
    {
        command = default;
        string trimmed = name.Trim();

        // Enum.TryParse would happily take "3" and hand back whatever is third.
        return trimmed.Length > 0
            && !char.IsDigit(trimmed[0])
            && Enum.TryParse(trimmed, ignoreCase: true, out command)
            && Enum.IsDefined(command);
    }

    // ---------------------------------------------------------------- formatting

    /// <summary>
    /// Tidies the active document, or just the selected lines when there is a selection.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRewriteContent))]
    private async Task FormatDocumentAsync()
    {
        _logger.LogInformation("Format Document invoked. host={Host} content={Content}", _host is not null, HasContent);

        if (_workspace.Active is not { } document || _host is null)
        {
            return;
        }

        LineRange? selection = await _host.GetSelectionRangeAsync().ConfigureAwait(true);

        await ApplyFormatAsync(document.Id, document.Text, selection, announce: true).ConfigureAwait(true);
    }

    /// <summary>Opens the rules dialog, and formats if the user chooses to.</summary>
    [RelayCommand(CanExecute = nameof(CanActOnContent))]
    private async Task ShowFormatOptionsAsync()
    {
        // The selection is read before the dialog opens: showing it steals focus from the
        // editor, and by the time it closes there is nothing selected to ask about.
        LineRange? selection = _host is null
            ? null
            : await _host.GetSelectionRangeAsync().ConfigureAwait(true);

        int selectedLines = selection is { } range ? range.End - range.Start + 1 : 0;

        FormatChoice? chosen = await _formatDialogs
            .RequestFormatRulesAsync(_settings.Current.Formatting, selectedLines)
            .ConfigureAwait(true);

        if (chosen is not { } choice)
        {
            return;
        }

        /*
            Every rule the dialog offers is remembered, with one deliberate exception: the
            wrap column is put back to the saved one before the rules are stored, so a width
            typed on the dialog governs this reformat and nothing after it.

            The reasoning is that the other controls answer "how should my markdown look",
            which is a standing preference, while the wrap width is routinely a one-off - a
            file that has to fit someone else's 72, a table of contents pulled in at 100 -
            and having that silently become the new default is how a whole tree of documents
            ends up rewrapped by accident. The width that sticks is set in one place only,
            Preferences | Editor, and the dialog says so under the box.

            The typed width still reaches the formatter: choice.Rules is passed to
            ApplyFormatAsync below rather than being read back out of the settings.
        */
        _settings.Update(s => s with
        {
            FormatRules = choice.Rules with { WrapColumn = s.Formatting.WrapColumn },
        });

        if (!HasContent)
        {
            return;
        }

        await ApplyFormatAsync(
            _workspace.Active!.Id,
            _workspace.Active!.Text,
            choice.SelectionOnly ? selection : null,
            announce: true,
            overrideOptions: choice.Rules).ConfigureAwait(true);
    }

    /// <summary>Tidies every open document in one go.</summary>
    [RelayCommand(CanExecute = nameof(CanFormatAll))]
    private async Task FormatAllDocumentsAsync()
    {
        if (_host is null || _workspace.Documents.Count == 0)
        {
            return;
        }

        // The count the dialog quotes is the documents it can reach. ApplyFormatAsync turns a
        // read-only one away, so naming it here would promise a change that will not happen.
        int writable = _workspace.Documents.Count(d => !d.IsReadOnly);
        int skipped = _workspace.Documents.Count - writable;

        string message = (writable == 1 ? "1 document" : $"{writable} documents")
            + " will be reformatted. Each becomes unsaved, and each can be undone separately with Ctrl+Z.";

        if (skipped > 0)
        {
            message += skipped == 1
                ? " 1 read-only document will be left alone."
                : $" {skipped} read-only documents will be left alone.";
        }

        ConfirmResult answer = await _dialogs.ConfirmAsync(
            "Format every open document?",
            message,
            "Format all").ConfigureAwait(true);

        if (answer != ConfirmResult.Primary)
        {
            return;
        }

        int touched = 0;

        // A copy, because formatting raises workspace events that can reorder the list.
        foreach (MarkdownDocument document in _workspace.Documents.ToList())
        {
            if (await ApplyFormatAsync(document.Id, document.Text, null, announce: false).ConfigureAwait(true))
            {
                touched++;
            }
        }

        StatusText = touched == 0
            ? "Every open document was already tidy"
            : $"Formatted {touched} of {writable} documents";
    }

    /// <summary>"1 line" or "4 lines", for status text that reads as a sentence.</summary>
    private static string Lines(int count) => count == 1 ? "1 line was" : $"{count} lines were";

    /// <summary>
    /// Runs the formatter over one document and pushes the result into the editor.
    /// </summary>
    /// <param name="overrideOptions">
    /// Rules to format with just this once, or null to use the saved ones. Only the Format
    /// Markdown dialog passes it, and only so the wrap width typed there can be honoured
    /// without being written to the settings - see ShowFormatOptionsAsync.
    /// </param>
    /// <returns>True when the document actually changed.</returns>
    private async Task<bool> ApplyFormatAsync(
        Guid documentId,
        string text,
        LineRange? selection,
        bool announce,
        FormatOptions? overrideOptions = null)
    {
        if (_host is null)
        {
            return false;
        }

        // Covers Format Document, Format All and format-on-save alike, which is why it is here
        // rather than at each of them. Format All reaches every open tab, so a marked document
        // in a background tab is turned away by this without the others being affected.
        //
        // Said out loud only when the user asked for it. Format-on-save passes announce: false,
        // and it arrives here behind a save that has already been refused and has already
        // explained itself; a second line about formatting would be noise.
        if (_workspace.Find(documentId) is { IsReadOnly: true })
        {
            if (announce)
            {
                _ = RefuseIfReadOnly(documentId, "Format");
            }

            return false;
        }

        _logger.LogInformation(
            "Formatting {Id}: {Length} characters, selection={Selection}",
            documentId, text.Length, selection is null ? "none" : "yes");

        FormatOptions options = overrideOptions ?? _settings.Current.Formatting;

        try
        {
            // Formatting a long document is measurable, and it must not stall the UI.
            FormattedMarkdown result = await Task.Run(() => selection is { } range
                ? _formatter.FormatLines(text, range.Start, range.End, options)
                : _formatter.Format(text, options)).ConfigureAwait(true);

            _logger.LogInformation(
                "Formatter finished {Id}: {Changed} changed lines, {Before} -> {After} characters.",
                documentId, result.ChangedLines, text.Length, result.Text.Length);

            if (result.IsUnchanged)
            {
                if (announce)
                {
                    // Said plainly, because the alternative reading of a formatter that does
                    // nothing is that it is broken. Naming the scope also makes it obvious
                    // when only a selection was considered.
                    StatusText = selection is { } tidy
                        ? $"Nothing to change: {Lines(tidy.End - tidy.Start + 1)} already tidy"
                        : "Nothing to change: this document is already tidy";
                }

                return false;
            }

            _workspace.ApplyEdit(documentId, result.Text);

            RenderedMarkdown rendered = await RenderAsync(documentId, result.Text).ConfigureAwait(true);
            await _host.ReplaceTextAsync(documentId, result.Text, rendered).ConfigureAwait(true);

            // Formatting fixes most of the style hints outright, so the marks want clearing
            // straight away rather than at the next keystroke.
            await PublishChecksAsync(
                documentId, result.Text, _workspace.Find(documentId)?.Path, rendered).ConfigureAwait(true);

            _logger.LogInformation("Sent the formatted text for {Id} to the editor.", documentId);

            if (announce)
            {
                StatusText = selection is null
                    ? $"Formatted {result.ChangedLines} line{(result.ChangedLines == 1 ? string.Empty : "s")}"
                    : $"Formatted the selection ({result.ChangedLines} lines)";
            }

            return true;
        }
        catch (Exception ex)
        {
            // A formatter fault must never cost the user their document.
            _logger.LogError(ex, "Formatting failed; the document was left unchanged.");

            if (announce)
            {
                await _dialogs.ShowMessageAsync(
                    "Could not format",
                    "Something went wrong while formatting, so the document was left alone.")
                    .ConfigureAwait(true);
            }

            return false;
        }
    }

    // --------------------------------------------------------------- cheatsheet

    /// <summary>
    /// Ticks the Tools menu item while the cheatsheet is on screen.
    ///
    /// Driven by the window's own visibility rather than by this command, so dismissing the
    /// cheatsheet with its close button unticks the menu item too.
    /// </summary>
    [ObservableProperty]
    public partial bool IsCheatsheetVisible { get; set; }

    /// <summary>
    /// Shows, raises or dismisses the floating markdown cheatsheet.
    ///
    /// Unlike the exports this is not gated on a document being open: the point of the
    /// cheatsheet is to consult it while writing, which includes the moment before there is
    /// anything to write in.
    /// </summary>
    /// <remarks>
    /// <c>AllowConcurrentExecutions</c> because an async command disables itself while it
    /// runs, and bringing the cheatsheet's WebView up the first time takes about a second.
    /// The menu item would be dead for that whole second, so a second click did nothing and
    /// the feature felt like it needed several attempts. The service ignores overlapping
    /// toggles itself, which is the right place for that guard.
    /// </remarks>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleCheatsheetAsync()
    {
        await _cheatsheet.ToggleAsync().ConfigureAwait(true);

        // ToggleMenuFlyoutItem flips its own IsChecked the moment it is clicked. Push the
        // real state back unconditionally: if the toggle did not change visibility, the
        // binding would see no change and leave the tick showing the wrong thing.
        OnPropertyChanged(nameof(IsCheatsheetVisible));
    }

    /// <summary>How many diagram pop-outs are open, which is what enables the menu item.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseAllDiagramWindowsCommand))]
    public partial int OpenDiagramWindowCount { get; set; }

    /// <summary>
    /// Shows a diagram in a window of its own, or raises the one already showing it.
    ///
    /// Concurrent execution is allowed for the same reason as the cheatsheet: opening a
    /// WebView takes a moment, and a command that disabled itself for that moment would make
    /// double-clicking a second diagram feel broken. The service does the de-duplicating.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowDiagramAsync(DiagramActivatedEventArgs activated)
    {
        // Shift means "the other one", not "maximized", so it inverts the preference rather
        // than overriding it. With the preference off it is what maximizes; with it on it is
        // what gets an ordinary window back, and neither direction costs a trip in here.
        bool maximize = _settings.Current.MaximizeDiagramWindows ^ activated.ShiftHeld;

        return OpenDiagramAsync(
            activated.DocumentId, activated.Index, activated.Hash, activated.Svg, activated.OutputSvg, maximize);
    }

    /// <summary>
    /// Opens the right-clicked diagram in a window, as the preview menu's two Open items.
    ///
    /// Those items name the window they open, which is what makes the menu the place the
    /// gesture is spelled out. So unlike a double-click they read neither the preference nor
    /// a modifier: what the item says is what happens.
    /// </summary>
    public Task OpenDiagramWindowAsync(DiagramHit hit, bool maximize) =>
        ActiveTab is { } tab
            ? OpenDiagramAsync(tab.Id, hit.Index, hit.Hash, hit.Svg, hit.OutputSvg, maximize)
            : Task.CompletedTask;

    /// <summary>
    /// The one route into the pop-out service, shared by the double-click and the menu.
    ///
    /// Whether the window is maximized has been settled before this is called: the preference
    /// and the modifier meet in <see cref="ShowDiagramAsync"/>, and the menu items are already
    /// explicit. Everything left here is about naming the window.
    /// </summary>
    private async Task OpenDiagramAsync(
        Guid documentId, int index, string hash, string svg, string outputSvg, bool maximize)
    {
        // Read now rather than on demand: the window has to keep naming its document after
        // that tab has closed, which is the case where the name matters most. The full path
        // goes too, for the header printed on the page.
        DocumentTabViewModel? tab = FindTab(documentId);

        string document = tab?.Title ?? string.Empty;
        string path = tab?.Path ?? string.Empty;

        _logger.LogInformation("Opening a diagram from {Document} in its own window.", document);

        await _diagramWindows
            .ShowAsync(documentId, index, hash, svg, outputSvg, document, path, maximize)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Shows a picture from the preview in a window of its own, or raises the one already
    /// showing it. Shift inverts the preference, as for diagrams.
    /// Concurrent for the same reason as <see cref="ShowDiagramAsync"/>.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowImageAsync(ImageActivatedEventArgs activated)
    {
        bool maximize = _settings.Current.MaximizeImageWindows ^ activated.ShiftHeld;

        return OpenImageAsync(activated.DocumentId, activated.Source, maximize);
    }

    /// <summary>The preview menu's two Open Image items, which name the window they open.</summary>
    public Task OpenImageWindowAsync(string source, bool maximize) =>
        ActiveTab is { } tab ? OpenImageAsync(tab.Id, source, maximize) : Task.CompletedTask;

    /// <summary>
    /// Resolves the address against the tab that sent it - its folder, or the review page it
    /// came from - and never against whichever folder happens to be current. An address that
    /// names nothing that may be shown is dropped with a log line: the preview only offers
    /// pictures it loaded, so this is a race with an edit or a closed tab, not a user error.
    /// </summary>
    private async Task OpenImageAsync(Guid documentId, string source, bool maximize)
    {
        if (FindTab(documentId) is not { } tab)
        {
            return;
        }

        PreviewPicture? picture = PreviewPictures.Resolve(
            source,
            WebViewPreviewHost.DocumentBaseUrl,
            ImagesFor(tab.Document));

        if (picture is null)
        {
            _logger.LogInformation("A picture in {Document} did not resolve to anything to show.", tab.Title);
            return;
        }

        _logger.LogInformation("Opening {Picture} in its own window.", picture.DisplayName);

        await _imageWindows.ShowAsync(picture, maximize).ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanCloseAllDiagramWindows))]
    private void CloseAllDiagramWindows()
    {
        _diagramWindows.CloseAll();

        RestoreDocumentFocusAfterChrome();
    }

    private bool CanCloseAllDiagramWindows() => OpenDiagramWindowCount > 0;

    [RelayCommand]
    private void Exit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void About() => AboutRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Support() => SupportRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Help, Welcome to Marqora.
    ///
    /// Their copy, not a fresh one. The document invites the reader to scribble on it and save
    /// it, so a menu item offering to show it has no business throwing that away. Shift at
    /// startup is still the way back to the shipped text, and the document says so itself.
    ///
    /// A copy is put back only when there is none at all, because the same document tells its
    /// reader that deleting anything in the data folder is safe - so this has to work after
    /// somebody has taken it at its word.
    ///
    /// It is not switched to preview, unlike the once-per-release showing. That one happens
    /// before any work has started; this one can arrive in the middle of some. Opened in a new
    /// tab, it comes up in Side by Side like any other (<see cref="OpenNewTabSideBySideAsync"/>);
    /// already open, it is surfaced and the view is left alone.
    /// </summary>
    [RelayCommand]
    private async Task ShowWelcomeDocumentAsync()
    {
        string? path = await _welcome.EnsureAsync().ConfigureAwait(true);

        if (path is null)
        {
            await _dialogs.ShowMessageAsync(
                "Welcome document not available",
                "The copy that ships with Marqora could not be found.").ConfigureAwait(true);

            RestoreDocumentFocusAfterChrome();
            return;
        }

        // Already open is the ordinary case for a second visit, and OpenPathAsync surfaces that
        // tab rather than making a second one. It is also what takes the keyboard back off the
        // menu and puts it in the document.
        await OpenPathAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// Help, Command Line Manual: marqora-cli's manual, with the recipes and the tour folder it
    /// links to beside it.
    /// </summary>
    [RelayCommand]
    private Task ShowCliManualAsync() => ShowShippedDocumentAsync(_paths.CliManualPath, "Command line manual");

    /// <summary>
    /// Help, AI Agent Authoring Guide: what an agent needs to know to write for Marqora. It is
    /// the file an agent is pointed at, so its tab's Copy Path gives the path to paste.
    /// </summary>
    [RelayCommand]
    private Task ShowAgentGuideAsync() => ShowShippedDocumentAsync(_paths.AgentGuidePath, "AI agent authoring guide");

    /// <summary>
    /// Opens a document from the install's docs folder, where it ships.
    ///
    /// Not copied like the welcome document, because nothing invites the reader to write on
    /// it, and the files it links to sit beside it only in the install folder. The workspace
    /// marks anything it opens from that folder read-only, so there is nothing to do about it here.
    /// </summary>
    private async Task ShowShippedDocumentAsync(string path, string name)
    {
        if (!File.Exists(path))
        {
            await _dialogs.ShowMessageAsync(
                $"{name} not available",
                $"The copy that ships with Marqora could not be found at {path}.").ConfigureAwait(true);

            RestoreDocumentFocusAfterChrome();
            return;
        }

        await OpenPathAsync(path).ConfigureAwait(true);
    }

    // -------------------------------------------------------- update reminder

    /// <summary>
    /// How often the reminder's clock is consulted.
    ///
    /// A heartbeat rather than a countdown, and that is the whole design. A timer set for the
    /// interval is wrong the moment the machine sleeps - it does not fire while suspended, so
    /// a laptop shut for a fortnight comes back a fortnight late - and wrong again for the
    /// session somebody leaves open for six weeks, which is the case this feature exists for.
    /// Comparing two dates on a slow tick is right whatever the machine did in between.
    ///
    /// An hour is far finer than it needs to be against an interval measured in days. It is
    /// chosen so that being late is invisible, not so that being on time is exact.
    /// </summary>
    private static readonly TimeSpan UpdateHeartbeat = TimeSpan.FromHours(1);

    /// <summary>
    /// How long after launch the first check runs.
    ///
    /// Shorter than the heartbeat, because a reminder that came due while the app was closed
    /// should not have to wait an hour into the session - and longer than nothing, because
    /// launching is busy enough without a notice arriving in the middle of it.
    /// </summary>
    private static readonly TimeSpan UpdateReminderSettle = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Quiet typing required before the reminder is allowed to appear.
    ///
    /// Nothing about it is urgent, and the one thing it must not do is arrive under somebody's
    /// hands mid-paragraph. It waits for a pause instead; there is always another heartbeat,
    /// and it has waited a month already.
    /// </summary>
    private static readonly TimeSpan UpdateReminderIdle = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When the document was last edited, for the idle test above.
    ///
    /// Starts at the beginning of time so that a reminder which is already due appears at the
    /// first check, rather than waiting for somebody to type once and then stop.
    /// </summary>
    private DateTimeOffset _lastEditUtc = DateTimeOffset.MinValue;

    /// <summary>
    /// Watches the reminder's clock for the life of the session.
    ///
    /// ConfigureAwait(true) throughout, so every resumption is back on the UI thread and the
    /// property this eventually sets is assigned from the same thread as every other one.
    /// </summary>
    private async Task RunUpdateReminderAsync()
    {
        TimeSpan wait = UpdateReminderSettle;

        while (!_isShuttingDown)
        {
            await Task.Delay(wait).ConfigureAwait(true);

            wait = UpdateHeartbeat;

            try
            {
                ShowUpdateReminderIfDue(DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                // One failed check is not worth ending the session's heartbeat over.
                _logger.LogWarning(ex, "The update reminder check failed.");
            }
        }
    }

    /// <summary>
    /// Puts the reminder up when the interval has run out and the reader is not mid-sentence.
    ///
    /// Showing it is what spends it, whether or not it is acted on: a reminder that stayed due
    /// because it was ignored would be back again tomorrow, and somebody who ignored it was
    /// answering the question. The clock restarts here, so the next one is a full interval
    /// away however this one is treated.
    /// </summary>
    private void ShowUpdateReminderIfDue(DateTimeOffset now)
    {
        if (UpdateReminderText.Length > 0
            || !_updates.IsDue(now)
            || now - _lastEditUtc < UpdateReminderIdle)
        {
            return;
        }

        _updates.MarkReminded(now);

        UpdateReminderText = "Time to check for updates";
    }

    /// <summary>
    /// How the reminder is set and when it next comes round, for the About box.
    ///
    /// It reports the interval and the time left rather than "you last checked N days ago",
    /// which would be a small lie: the stored date is when Marqora last pointed at the
    /// releases page, and it is written on a fresh install and after an update as well as
    /// when a reminder appears. What it can say honestly is when the next one is due.
    ///
    /// Every form ends by saying where the interval is changed. The status bar reminder has no
    /// room for that, so this is the place it is said beside the reminder itself.
    ///
    /// A plain property rather than an observable one - the About box reads it once, as it
    /// reads the runtime and the folder paths beside it.
    /// </summary>
    public string UpdateSummary => $"{UpdateSchedule} (set in Preferences, Advanced)";

    /// <summary>The interval and when the next reminder is due, for <see cref="UpdateSummary"/>.</summary>
    private string UpdateSchedule
    {
        get
        {
            int days = _settings.Current.UpdateReminderDays;

            if (days <= 0)
            {
                return "Reminders are off";
            }

            if (_updates.Elapsed(DateTimeOffset.UtcNow) is not { } since)
            {
                return $"Every {days} days";
            }

            int remaining = days - (int)since.TotalDays;

            return remaining <= 0
                ? $"Every {days} days, and one is due"
                : $"Every {days} days, next in {Plural(remaining, "day")}";
        }
    }

    /// <summary>A count with its noun, singular when it has to be.</summary>
    private static string Plural(int count, string noun) =>
        count == 1 ? $"{count} {noun}" : $"{count} {noun}s";

    /// <summary>
    /// Help, Marqora Releases Online - and the status bar reminder, which is the same action.
    ///
    /// Marqora does not know whether there is anything to update to. It opens the releases
    /// page and the reader reads it, which is the whole of the feature. Using it restarts the
    /// interval, so somebody who checks of their own accord is not reminded a week later.
    /// </summary>
    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        UpdateReminderText = string.Empty;

        _updates.MarkReminded(DateTimeOffset.UtcNow);

        if (!await ExternalLink.OpenAsync(_updates.ReleasesUrl, _logger).ConfigureAwait(true))
        {
            StatusText = "Could not open the releases page in your browser";
        }
    }

    // ----------------------------------------------------------------- outline

    /// <summary>
    /// Every open document's headings, keyed by document id.
    ///
    /// Kept for background tabs too, so switching to one draws its outline immediately
    /// instead of waiting on a render. Written by <see cref="RenderAsync"/> and dropped in
    /// <see cref="RemoveTabAsync"/>, which are the only two moments a document's headings
    /// come into or go out of existence.
    /// </summary>
    private readonly Dictionary<Guid, IReadOnlyList<OutlineHeading>> _outlines = [];

    /// <summary>
    /// The numbering each open document was last rendered with, keyed by document id.
    ///
    /// Held because the Preferences window applies live and calls in on every change, and
    /// only this one costs a re-render. See <see cref="ReapplyHeadingNumberingAsync"/>.
    ///
    /// Per document rather than one value for the workspace, because two tabs can legitimately
    /// disagree: <see cref="_numberingOverrides"/> lets a reader switch one document's numbers
    /// off without touching the rest. A single field could only be right about one of them, and
    /// would answer for all of them - which is either a re-render nobody asked for or an
    /// override silently lost the next time a preference moved.
    ///
    /// A document with no entry here has never been rendered. There is nothing to reapply to
    /// it: its first render reads the value that is current then.
    /// </summary>
    private readonly Dictionary<Guid, HeadingNumbering> _renderedNumbering = [];

    /// <summary>
    /// The documents whose numbering a reader has taken into their own hands, keyed by
    /// document id. No entry - which is the usual state - means the preference stands.
    ///
    /// This is a reading convenience rather than a preference, and it is deliberately not
    /// written anywhere: it lives as long as the tab does and is dropped in
    /// <see cref="RemoveTabAsync"/>. Someone else's document that numbers its own headings is
    /// read once, and the next document opened from that folder is a different question.
    ///
    /// The markdown is untouched either way. Turning numbers off here does not delete the
    /// author's, and turning them on does not write Marqora's into the file - the numbers live
    /// in the rendered copy, which is what makes a per-document answer safe to offer at all.
    /// </summary>
    private readonly Dictionary<Guid, DocumentNumbering> _numberingOverrides = [];

    /// <summary>
    /// One entry in <see cref="_numberingOverrides"/>: what a document is numbered with now,
    /// and what it goes back to when switched on again.
    /// </summary>
    /// <param name="Current">
    /// The numbering this document is rendered with, <see cref="HeadingNumbering.Off"/>
    /// included. This is the whole of the override - the preference is not consulted once an
    /// entry exists.
    /// </param>
    /// <param name="Chosen">
    /// The level this reader last named for this document with Alt+Shift+1 to Alt+Shift+3, or
    /// null if they never named one. Kept beside <paramref name="Current"/> rather than being
    /// the same field because it has to survive an Off: the point of it is that Alt+5 puts the
    /// document back where the reader had it, and Off is exactly when there is no level in
    /// <paramref name="Current"/> left to read that from.
    ///
    /// Null means "no answer of their own", which <see cref="HeadingNumbers.SwitchedOn"/>
    /// resolves to the preference. That keeps a document switched off and on without ever
    /// naming a level following the preference afterwards, as it did before these keys
    /// existed.
    /// </param>
    /// <param name="Automatic">
    /// True when the app set this entry rather than the reader — which today means the
    /// open-time check found a document numbering its own headings and stood Marqora's numbers
    /// down. It decides one thing: whether a later reload from disk may reconsider.
    ///
    /// A reader's answer is never reconsidered, because they made it about this document and a
    /// file changing underneath them is not them changing their mind. The app's own answer is,
    /// because it was a reading of content that has just been replaced.
    /// </param>
    private readonly record struct DocumentNumbering(
        HeadingNumbering Current,
        HeadingNumbering? Chosen,
        bool Automatic = false);

    /// <summary>
    /// The headings the panel is currently showing, after filtering and collapsing.
    ///
    /// In step with <see cref="OutlineRows"/>, which it is written beside. The followed line is
    /// looked up in it, and a re-render is compared against it.
    /// </summary>
    private IReadOnlyList<OutlineHeading> _shownOutline = [];

    /// <summary>
    /// The source line the outline is following: the caret's, or the preview's top line.
    /// See <see cref="RefreshOutlineFollow"/>.
    /// </summary>
    private int _followedLine = -1;

    /// <summary>The rows in the panel: filtered, depth-limited, and without what is in a collapsed section.</summary>
    public ObservableCollection<OutlineRowViewModel> OutlineRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutlineVisible))]
    public partial bool ShowOutline { get; set; }

    /// <summary>
    /// Whether the outline is docked in the left column (P29).
    ///
    /// Wanting the outline and having a document to outline are two different things. With
    /// no tabs open the empty state fills the content row, and a panel headed "Outline"
    /// beside a drop target would be listing nothing on purpose. An unpinned outline lives on
    /// the window's edge instead; see <see cref="IsOutlineOnEdge"/>.
    /// </summary>
    public bool IsOutlineVisible => ShowOutline && OutlinePinned && HasDocument;

    /// <summary>
    /// How wide the panel is, in device-independent pixels.
    ///
    /// Clamped on the way in by <see cref="SetOutlineWidth"/> rather than trusted, because
    /// it arrives both from a drag and from a settings file that a person can edit.
    ///
    /// This is the width on screen, which a narrow window can hold below the one the user
    /// chose; <see cref="_chosenOutlineWidth"/> is the one that is remembered.
    /// </summary>
    [ObservableProperty]
    public partial double OutlineWidth { get; set; }

    /// <summary>
    /// The width the user last dragged the panel to, and the only one written to settings.
    ///
    /// Kept apart from <see cref="OutlineWidth"/> because a window that shrinks pulls the
    /// panel in with it, and that is not the user choosing a narrower panel. Minimizing
    /// reports a width of almost nothing, and when the fitted width was saved, the panel
    /// came back at its minimum every session.
    /// </summary>
    private double _chosenOutlineWidth = AppSettings.DefaultOutlineWidth;

    [ObservableProperty]
    public partial int OutlineMaxDepth { get; set; }

    /// <summary>
    /// Which row is highlighted, or -1 for none.
    ///
    /// Written from both directions - the user picking a row, and the document scrolling
    /// under one - which is why <see cref="OutlineSelectionChanged"/> exists: the view has
    /// to be able to tell the two apart, and only it can, because only it knows whether it
    /// was the one that asked.
    /// </summary>
    public int OutlineSelectedIndex { get; private set; } = -1;

    /// <summary>
    /// Whether the keyboard is in the outline panel.
    ///
    /// A latch rather than a plain focus flag. A MenuFlyout takes focus while it is open and
    /// gives it back as it closes, so a naive LostFocus would clear this at exactly the
    /// moment a command is deciding where to put the keyboard back. It is set when the panel
    /// takes focus and cleared only when a document pane reports taking it - which is what
    /// <see cref="SetActivePane"/> already does for <see cref="ActivePane"/>, for the same
    /// reason. Transient chrome neither sets nor clears it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFormat))]
    [NotifyPropertyChangedFor(nameof(CanCopyFormat))]
    [NotifyPropertyChangedFor(nameof(CanEditText))]
    [NotifyCanExecuteChangedFor(nameof(FormatDocumentCommand))]
    [NotifyCanExecuteChangedFor(nameof(FormatAllDocumentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyMarkdownCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyColorCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteAsTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConvertToTableCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableFromFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTableCommand))]
    [NotifyPropertyChangedFor(nameof(CanEditTable))]
    [NotifyCanExecuteChangedFor(nameof(CopyFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteFormatCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleFormatBrushCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenumberListCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertSnippetCommand))]
    public partial bool OutlineHasFocus { get; set; }

    /// <summary>The filter box's text. Narrows the rows; does not touch the document.</summary>
    [ObservableProperty]
    public partial string OutlineFilter { get; set; } = string.Empty;

    public bool HasOutlineRows => OutlineRows.Count > 0;

    /// <summary>
    /// Whether the active document has any headings at all, ignoring the filter.
    ///
    /// Distinct from <see cref="HasOutlineRows"/>, which reflects what survives filtering:
    /// the filter box is hidden when this is false, since there is nothing it could ever
    /// narrow down, but it must stay visible whenever a real outline has merely been
    /// filtered down to nothing - hiding it then would trap whoever typed the filter with
    /// no way to clear it.
    /// </summary>
    public bool HasOutlineHeadings =>
        _workspace.Active is { } document
        && _outlines.TryGetValue(document.Id, out IReadOnlyList<OutlineHeading>? cached)
        && cached.Count > 0;

    /// <summary>
    /// What the panel says when it has nothing to list, which is two different situations
    /// and would be a puzzle if they read the same.
    /// </summary>
    public string OutlineEmptyMessage =>
        string.IsNullOrWhiteSpace(OutlineFilter)
            ? "No headings in this document"
            : "No heading matches";

    /// <summary>
    /// Asks the view to move the panel's selection. Raised only when the followed heading
    /// actually changes.
    /// </summary>
    public event EventHandler<int>? OutlineSelectionChanged;

    /// <summary>Asks the view to put the keyboard in the outline panel.</summary>
    public event EventHandler? OutlineFocusRequested;

    partial void OnOutlineFilterChanged(string value) => RebuildOutlineRows();

    partial void OnOutlineMaxDepthChanged(int value) => RebuildOutlineRows();

    /// <summary>
    /// View, Outline and Alt+4: docks the outline in the column, or sends a docked one to its
    /// tab on the window's edge (P29). The same as the pin button in its header, which is what
    /// lets the menu item advertise the key honestly.
    ///
    /// Nothing here makes the outline disappear; a panel always has a place, docked or on the
    /// edge. Turning it off altogether is the Preferences switch, and an outline that was off
    /// is turned back on, docked, by this.
    ///
    /// Docking takes the keyboard into the panel as well, on the grounds that asking for the
    /// outline is asking to use it; Escape is the way back to the document.
    /// </summary>
    [RelayCommand]
    private async Task ToggleOutlineAsync()
    {
        if (IsOutlineDocked)
        {
            await SetPinnedAsync(SidePanel.Outline, pinned: false).ConfigureAwait(true);

            return;
        }

        await SetShowOutlineAsync(true).ConfigureAwait(true);
        await SetPinnedAsync(SidePanel.Outline, pinned: true).ConfigureAwait(true);

        RequestOutlineFocus();
    }

    public async Task SetShowOutlineAsync(bool show)
    {
        if (ShowOutline == show)
        {
            return;
        }

        ShowOutline = show;
        _settings.Update(s => s with { ShowOutline = show });

        if (!show && SlidOutPanel == SidePanel.Outline)
        {
            SlidOutPanel = SidePanel.None;
        }

        if (show)
        {
            RebuildOutlineRows(force: true);
        }
        else if (OutlineHasFocus)
        {
            // The keyboard cannot stay in a panel that is no longer on screen.
            OutlineHasFocus = false;

            if (_host is not null)
            {
                await _host.FocusPaneAsync(ActivePane).ConfigureAwait(true);
            }
        }

        if (_host is not null)
        {
            // Only worth the preview reporting its scroll position while something is
            // listening to it. See IPreviewHost.SetOutlineTrackingAsync.
            await _host.SetOutlineTrackingAsync(show).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// <summary>
    /// Alt+Shift+4: goes to the panel, and comes back.
    ///
    /// The companion to <see cref="ToggleOutlineCommand"/>, and the reason there are two
    /// keys rather than one. A single key cannot serve both jobs: with the panel already
    /// open and the caret in the source pane, a visibility toggle can only close the thing
    /// you were reaching for, and there is then no way to the outline from the keyboard at
    /// all. So visibility is Alt+4 and the keyboard is Alt+Shift+4, which is the split VS
    /// Code settled on for the same reason.
    ///
    /// It opens the panel if it is closed, because being sent to somewhere that is not
    /// there is not an answer.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnDocument))]
    private async Task FocusOutlineAsync()
    {
        if (OutlineHasFocus)
        {
            await LeaveOutlineAsync().ConfigureAwait(true);

            return;
        }

        await SetShowOutlineAsync(true).ConfigureAwait(true);

        if (!OutlinePinned)
        {
            SlideOut(SidePanel.Outline);
        }

        RequestOutlineFocus();
    }

    /// <summary>
    /// Asks the view for the keyboard, after the render pass.
    ///
    /// Deferred for the two reasons the chrome's own focus restore is: a MenuFlyout holds
    /// the keyboard until it has finished closing, and a panel that has only just become
    /// visible has no realised list to put it in yet.
    /// </summary>
    private void RequestOutlineFocus() =>
        _ui.PostAfterRender(() => OutlineFocusRequested?.Invoke(this, EventArgs.Empty));

    /// <summary>
    /// The deepest heading level the panel lists, or 0 for all of them.
    ///
    /// Clamped to the six levels markdown has. A number beyond that is indistinguishable
    /// from unlimited in effect but not in the settings file, where it would sit looking
    /// like a setting that had stopped working.
    /// </summary>
    public void SetOutlineMaxDepth(int depth)
    {
        depth = Math.Clamp(depth, OutlineNavigation.UnlimitedDepth, MaximumHeadingLevel);

        if (OutlineMaxDepth == depth)
        {
            return;
        }

        OutlineMaxDepth = depth;
        _settings.Update(s => s with { OutlineMaxDepth = depth });
    }

    /// <summary>Markdown has six heading levels and no seventh to limit to.</summary>
    public const int MaximumHeadingLevel = 6;

    /// <summary>Called by the panel as focus arrives. See <see cref="OutlineHasFocus"/>.</summary>
    public void NotifyOutlineFocused()
    {
        // The list taking the keyboard back after a click handed it to the editor. This is the
        // bounce GoToOutlineRowAsync describes, and the answer is to hand it over again, not to
        // record it: the click is finished, so this time the editor keeps it. Once only - the
        // flag goes down here, so a later, genuine return to the panel is believed.
        if (_leavingOutline)
        {
            _leavingOutline = false;

            if (_host is not null)
            {
                _ = _host.FocusEditorAsync();
            }

            return;
        }

        FolderPanelHasFocus = false;
        OutlineHasFocus = true;
    }

    /// <summary>
    /// Sets the panel's width from a drag, clamped, and remembers it.
    ///
    /// The ceiling is a fraction of the window rather than a constant: the point of the
    /// panel is to sit beside the document, and a drag that pushes the panes off the right
    /// edge has stopped being a resize. Zero means the caller does not know the window
    /// width, in which case only the floor applies.
    /// </summary>
    public void SetOutlineWidth(double width, double availableWidth = 0)
    {
        double clamped = ClampOutlineWidth(width, availableWidth);

        if (Math.Abs(clamped - _chosenOutlineWidth) < 0.5 && Math.Abs(clamped - OutlineWidth) < 0.5)
        {
            return;
        }

        _chosenOutlineWidth = clamped;
        OutlineWidth = clamped;
        _settings.Update(s => s with { OutlineWidth = clamped });
    }

    /// <summary>
    /// Fits the panel to a window that has changed size, without remembering the result.
    ///
    /// Works from the width the user chose rather than the one on screen, so a window made
    /// narrower and then wide again gives the panel back its full width.
    /// </summary>
    public void FitOutlineWidth(double availableWidth)
    {
        double fitted = ClampOutlineWidth(_chosenOutlineWidth, availableWidth);

        if (Math.Abs(fitted - OutlineWidth) >= 0.5)
        {
            OutlineWidth = fitted;
        }
    }

    private static double ClampOutlineWidth(double width, double availableWidth)
    {
        double ceiling = availableWidth > 0
            ? Math.Max(AppSettings.MinimumOutlineWidth, availableWidth * MaximumOutlineFraction)
            : double.MaxValue;

        return Math.Clamp(width, AppSettings.MinimumOutlineWidth, ceiling);
    }

    /// <summary>Most of the window the outline may take. The document is the point of it.</summary>
    private const double MaximumOutlineFraction = 0.4;

    /// <summary>
    /// Works out which row the document is sitting in and tells the view, when that has
    /// changed.
    /// </summary>
    private void RefreshOutlineFollow()
    {
        if (!ShowOutline)
        {
            return;
        }

        int index = OutlineNavigation.IndexOfHeadingAt(_shownOutline, _followedLine);

        if (index == OutlineSelectedIndex)
        {
            return;
        }

        OutlineSelectedIndex = index;
        OutlineSelectionChanged?.Invoke(this, index);
    }

    /// <summary>
    /// The line the outline should follow, from whichever pane the user is working in.
    ///
    /// <see cref="ActivePane"/> decides, because it already records the pane last used and
    /// the two panes answer the question differently: the source pane has a caret, and the
    /// preview has a viewport. Reading in Preview view moves no caret at all, which is why
    /// the caret alone is not enough.
    /// </summary>
    private void FollowLine(int zeroBasedLine)
    {
        _followedLine = zeroBasedLine;

        RefreshOutlineFollow();
    }

    /// <summary>The preview scrolled. See <see cref="IPreviewHost.SetOutlineTrackingAsync"/>.</summary>
    public void UpdateViewportLine(int line)
    {
        if (ActivePane == EditorPane.Preview)
        {
            FollowLine(line);
        }
    }

    /// <summary>
    /// Takes the editor to a heading the user picked in the panel.
    ///
    /// <paramref name="focusEditor"/> is the difference between looking and going, exactly
    /// as it is for a Find All result: arrowing down the list shows each section with the
    /// keyboard still in the panel, and Enter or a double-click hands it to the text.
    /// </summary>
    public async Task GoToOutlineRowAsync(int index, bool focusEditor)
    {
        if (_host is null || index < 0 || index >= OutlineRows.Count)
        {
            return;
        }

        OutlineRowViewModel row = OutlineRows[index];

        // Recorded before the jump. Moving the editor moves the caret, which comes back as
        // a followed line and would otherwise be read as the document having moved on its
        // own - re-announcing a selection the panel already has.
        OutlineSelectedIndex = index;
        _followedLine = row.SourceLine;

        if (!focusEditor)
        {
            await _host.ScrollToLineAsync(row.SourceLine).ConfigureAwait(true);

            return;
        }

        /*
            Going, not looking - so the keyboard is leaving the panel.

            It does not leave cleanly. The list takes it back: about three milliseconds after this
            has asked the WebView for focus, the ListView raises GotFocus on itself, and it does so
            whether this ran inside the tap or was queued behind it - it is not part of the click's
            own processing, so nothing here can be ordered after it. Left alone, that re-latches
            OutlineHasFocus, and with it CanFormat, and the whole format bar draws itself disabled.

            It looked intermittent because of what rescued it. The shell reports a pane focus
            change from Monaco's own focus-gained event, and SetActivePane is the one thing that
            clears the latch - so the bar recovered only when Monaco happened to fire that event,
            and stayed quiet when it already believed it had focus.

            So the bounce is answered rather than raced. The flag marks a hand-off in progress, and
            NotifyOutlineFocused - the very event that says the list took the keyboard back - hands
            it to the editor a second time instead of latching. The click is over by then, so that
            one sticks. It is not cleared here: it is cleared by the bounce it exists to catch, or
            by a pane reporting focus, whichever comes first.
        */
        _leavingOutline = true;

        // A heading picked in an outline slid out from the edge: it slides back, or stays out
        // for the next pick, as the preference says (P29).
        if (SlidOutPanel == SidePanel.Outline)
        {
            SlideAwayIf(_settings.Current.SlideAwayOnPickHeading);
        }

        await _host.ScrollToLineAsync(row.SourceLine).ConfigureAwait(true);

        OutlineHasFocus = false;

        await _host.FocusEditorAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// A click has handed the keyboard from the panel to the editor and the list has not yet
    /// taken it back. Raised by <see cref="GoToOutlineRowAsync"/>; lowered by the first
    /// <see cref="NotifyOutlineFocused"/> after it, which is that bounce and is answered with a
    /// second hand-off, or by <see cref="SetActivePane"/>, which is the hand-off having landed.
    /// </summary>
    private bool _leavingOutline;

    /// <summary>
    /// Escape in the panel, and Alt+Shift+4 from inside it: hands the keyboard back to the
    /// pane it came from, leaving the panel open.
    ///
    /// Deliberately not guarded on <see cref="OutlineHasFocus"/>. It was, and that was the
    /// bug: every caller is a key handler on a control inside the panel, so the panel demonstrably
    /// has the keyboard by the time this runs - the keystroke could not have arrived
    /// otherwise. The latch is a record of that fact, not evidence for it, and asking it to
    /// vouch for something already proven only created a way for Escape to do nothing at all.
    /// </summary>
    public async Task LeaveOutlineAsync()
    {
        OutlineHasFocus = false;

        // Slid out from the edge: Escape slides it back, or leaves it out, as the preference says.
        if (SlidOutPanel == SidePanel.Outline)
        {
            SlideAwayIf(_settings.Current.SlideAwayOnEscape);
        }

        if (_host is not null)
        {
            await _host.FocusPaneAsync(ActivePane).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Ctrl+C with the keyboard in the panel.
    ///
    /// Copies the heading rather than the editor's selection. A focused list copies the
    /// selected item everywhere else in Windows, and the editor's selection is somewhere the
    /// user cannot currently see - so copying that would be a surprise arriving on the
    /// clipboard.
    /// </summary>
    private void CopySelectedOutlineHeading()
    {
        if (OutlineSelectedIndex < 0 || OutlineSelectedIndex >= OutlineRows.Count)
        {
            return;
        }

        // The row as it reads on screen, number and all. What was copied should be what was
        // pointed at, and the number is real text everywhere else in the app.
        string text = OutlineRows[OutlineSelectedIndex].CopyText;

        StatusText = ClipboardText.Set(text, _logger)
            ? $"Copied “{text}”"
            : "Could not copy the heading";
    }

    /// <summary>
    /// Every heading in the active document, for Insert Reference to choose from.
    ///
    /// The whole outline rather than <see cref="OutlineRows"/>: those are what the panel's own
    /// filter and depth limit left standing, and a heading hidden in a panel that may not even
    /// be open is still a heading somebody can refer to.
    /// </summary>
    /// <summary>The document in front, or <see cref="Guid.Empty"/> when there is none.</summary>
    public Guid ActiveDocumentId => _workspace.Active?.Id ?? Guid.Empty;

    public IReadOnlyList<OutlineHeading> ActiveOutline =>
        _workspace.Active is { } document
        && _outlines.TryGetValue(document.Id, out IReadOnlyList<OutlineHeading>? cached)
            ? cached
            : [];

    /// <summary>
    /// Whether Insert Reference can do anything: the markdown commands apply - a source pane on
    /// screen, a writable tab, the keyboard not in the outline - and there is a heading to point
    /// at. The right-click item, the Insert menu item and Ctrl+R all ask this.
    /// </summary>
    public bool CanInsertReference => CanFormat && HasOutlineHeadings;

    /// <summary>
    /// Insert > Reference to Heading: asks the source pane where its caret is, and the picker
    /// goes up there when the answer arrives as <see cref="IPreviewHost.ReferenceRequested"/>.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInsertReference))]
    private Task RequestReferenceAsync() =>
        _host is not null && CanInsertReference ? _host.RequestReferenceAsync() : Task.CompletedTask;

    /// <summary>
    /// Keeps <see cref="RequestReferenceCommand"/> in step with the two things it depends on.
    ///
    /// Here, once, rather than as an attribute on each of the four properties behind
    /// <see cref="CanFormat"/> and a call beside the one place that raises
    /// <see cref="HasOutlineHeadings"/>: CanFormat is also raised by hand when the view mode
    /// changes, and an attribute list would miss that one.
    /// </summary>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(CanFormat) or nameof(HasOutlineHeadings))
        {
            RequestReferenceCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Puts a link to <paramref name="heading"/> into the source - at the caret, or around the
    /// selection when there is one, which the editor decides. See
    /// <see cref="IPreviewHost.InsertReferenceAsync"/>.
    ///
    /// <paramref name="byNumber"/> asks for the heading's section number as the link's text. A
    /// heading with no number is never offered that way, but if one arrives here regardless the
    /// words are written rather than an empty link - the picker is where that choice is refused,
    /// not here.
    /// </summary>
    public async Task InsertReferenceAsync(OutlineHeading heading, bool byNumber, Guid documentId)
    {
        ArgumentNullException.ThrowIfNull(heading);

        if (_host is null)
        {
            return;
        }

        // The heading belongs to the document the picker was opened on. Its anchor means nothing
        // in another one.
        if (_workspace.Active?.Id != documentId)
        {
            StatusText = "No reference inserted: a different tab is now in front";

            return;
        }

        string label = byNumber && heading.Number.Length > 0 ? heading.Number : heading.Text;

        await _host.InsertReferenceAsync(HeadingReference.Link(label, heading.Slug), heading.Slug, documentId)
            .ConfigureAwait(true);

        StatusText = $"Inserted a reference to “{heading.Text}”";
    }

    /// <summary>
    /// Hands the keyboard back to the source pane after the Insert Reference picker closes,
    /// whether it inserted or was dismissed: the flyout took focus, and the editor is where the
    /// right-click came from and where typing should carry on.
    /// </summary>
    public Task ReturnToSourceAsync() =>
        _host?.FocusEditorAsync() ?? Task.CompletedTask;

    // ---------------------------------------------------------------- plumbing

    /// <summary>
    /// Renders a document off the UI thread, and remembers the outline that came with it.
    ///
    /// The document id is here rather than at the call sites so that rendering and
    /// remembering cannot come apart. Every render already produces an outline - the parse
    /// collects it on the way past, which is what the broken-anchor check reads - so the
    /// panel costs a dictionary write rather than a second walk over the document.
    /// </summary>
    private async Task<RenderedMarkdown> RenderAsync(Guid documentId, string text)
    {
        // Read here rather than inside the lambda: the answer is settled on this thread
        // before the render leaves it, and one document cannot be numbered halfway.
        HeadingNumbering numbering = NumberingFor(documentId);

        RenderedMarkdown rendered = await Task.Run(() => _renderer.Render(text, numbering))
            .ConfigureAwait(true);

        // The text the preview is about to show, kept by reference so a table right-clicked in
        // the preview copies from what was drawn rather than from source that has moved on.
        _renderedText[documentId] = text;

        // Recorded on the way past, so the live-applying Preferences window can tell which
        // documents a changed preference actually moves. See ReapplyHeadingNumberingAsync.
        _renderedNumbering[documentId] = numbering;

        CarryCollapsedSections(documentId, rendered.Outline);

        _outlines[documentId] = rendered.Outline;

        // Only the tab on screen has a panel to refresh. A background tab's outline is kept
        // so that switching to it is instant, and read when it comes forward.
        if (_workspace.Active?.Id == documentId)
        {
            RebuildOutlineRows();
        }

        return rendered;
    }

    private async void OnEditorTextChanged(object? sender, EditorTextChangedEventArgs e)
    {
        try
        {
            // Recorded here, at the top of the edit path, rather than beside
            // RestartAutoSaveTimer at the foot of it: this is the moment typing happened, and
            // the render in between can take long enough on a large document to make the two
            // meaningfully different. The update reminder waits on it - see UpdateReminderIdle.
            _lastEditUtc = DateTimeOffset.UtcNow;

            // Everything below this line works from e.Text: the preview is drawn from it, the
            // pasted-image reconciliation acts on it, and the spelling and link checks report
            // against its line numbers. A document whose buffer is going to turn this text away
            // therefore has to stop here rather than fall through - carrying on would paint a
            // preview of text the buffer does not hold and underline words at lines that are
            // not in it.
            //
            // Asked of the document rather than read off ApplyEdit's answer, which is also
            // false for text that simply matches what is already there. That case still wants
            // everything below, and has had it since long before any of this.
            //
            // The editor was told the same thing and has stopped taking keystrokes, so this is
            // the backstop for the moment between the two rather than the usual path.
            if (_workspace.Find(e.DocumentId) is { IsReadOnly: true })
            {
                return;
            }

            _workspace.ApplyEdit(e.DocumentId, e.Text);

            /*
              Settle the disk before anything reads it.

              Reconciling a pasted image can put a file back or take one away, and two things
              downstream answer questions by going to the filesystem: the preview asks for every
              image it draws, and the link check asks whether each one is there. Both were
              running first.

              Undoing the removal of an image showed it plainly - the tag came back, the preview
              requested a file still sitting in the recycle folder and drew a broken image, the
              check reported "No image at..." about the same file, and the restore happened a
              moment later with nothing left to re-ask. The document was left underlining a
              picture that was sitting right there.

              It belongs here rather than inside PublishChecksAsync because the preview update
              comes between the two, and the preview is the half a reader notices first.
            */
            await ReviewPastedImagesAsync(e.DocumentId, e.Text).ConfigureAwait(true);

            // Rendering a large document is measured in milliseconds but happens on every
            // keystroke burst, so it stays off the UI thread.
            RenderedMarkdown rendered = await RenderAsync(e.DocumentId, e.Text).ConfigureAwait(true);

            if (_host is not null)
            {
                await _host.UpdatePreviewAsync(e.DocumentId, rendered).ConfigureAwait(true);
            }

            await PublishChecksAsync(
                e.DocumentId, e.Text, _workspace.Find(e.DocumentId)?.Path, rendered).ConfigureAwait(true);

            RestartAutoSaveTimer();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to re-render after an edit.");
        }
    }

    // -------------------------------------------------------------------- autosave

    /// <summary>
    /// Pending delayed autosave, cancelled and replaced on each edit so the countdown
    /// measures a pause in typing rather than time since the first keystroke.
    /// </summary>
    private CancellationTokenSource? _autoSaveCountdown;

    private void RestartAutoSaveTimer()
    {
        AppSettings current = _settings.Current;

        _autoSaveCountdown?.Cancel();
        _autoSaveCountdown?.Dispose();
        _autoSaveCountdown = null;

        if (current.AutoSave != AutoSaveMode.AfterDelay)
        {
            return;
        }

        _autoSaveCountdown = new CancellationTokenSource();

        _ = AutoSaveAfterDelayAsync(
            TimeSpan.FromSeconds(Math.Clamp(
                current.AutoSaveDelaySeconds,
                AppSettings.MinimumAutoSaveDelaySeconds,
                AppSettings.MaximumAutoSaveDelaySeconds)),
            _autoSaveCountdown.Token);
    }

    private async Task AutoSaveAfterDelayAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a later keystroke, which started its own countdown.
            return;
        }

        await AutoSaveAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Writes every modified document that already has a file, quietly.
    ///
    /// Deliberately not the Save command. Autosave must never put a dialog on screen: it
    /// fires when the user has just clicked into another application, or has paused typing,
    /// and neither is a moment to interrupt them. So an untitled document is skipped rather
    /// than prompting for a location, and a write that fails is logged and shown in the
    /// status bar rather than raised - the document keeps its unsaved changes and Ctrl+S
    /// still reports the problem properly when the user asks for it.
    ///
    /// Format-on-save is honoured, because the user asked for their file to be formatted
    /// when it is written and this is a write.
    /// </summary>
    private async Task AutoSaveAsync()
    {
        // Copied first: saving mutates the workspace, and format-on-save replaces a
        // document's text partway through.
        //
        // A document with an external change waiting is left alone. Its file has been edited
        // or deleted by something else, and writing over that without asking is precisely
        // what the reload prompt exists to prevent - Ctrl+S is where the user says they
        // meant it.
        List<Guid> pending =
        [
            .. _workspace.Documents
                // A document marked read-only is left alone, and this one clause is the whole of
                // why the feature exists. Autosave is the only path that writes a file nobody
                // asked it to write, and FormatBeforeSaveAsync runs inside the loop below - so
                // without this a single stray keystroke in a reference document reformats it and
                // puts it on disk, with no prompt and nothing but a log line if it fails.
                .Where(d => d.IsDirty && !d.IsUntitled && !d.HasExternalChange && !d.IsReadOnly)
                .Select(d => d.Id)
        ];

        if (pending.Count == 0)
        {
            return;
        }

        int saved = 0;

        foreach (Guid id in pending)
        {
            try
            {
                await FormatBeforeSaveAsync(id).ConfigureAwait(true);

                if (_workspace.Find(id) is null)
                {
                    continue;
                }

                // Counted on the write, not on the attempt. The filter above has already put
                // marked documents out of reach, but a mark can arrive between the two - the
                // list is copied first precisely because saving mutates the workspace - and
                // "Autosaved 3 documents" has to mean three.
                if (await _workspace.SaveAsync(id).ConfigureAwait(true))
                {
                    saved++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or DirectoryNotFoundException)
            {
                _logger.LogWarning(ex, "Autosave could not write document {DocumentId}.", id);
            }
        }

        if (saved > 0)
        {
            StatusText = saved == 1 ? "Autosaved" : $"Autosaved {saved} documents";
        }
    }

    private void OnRecentFilesChanged(object? sender, EventArgs e) => _ui.Post(RefreshRecentFiles);

    private void RefreshRecentFiles()
    {
        RecentFiles.Clear();

        foreach (RecentFile file in _recent.Items)
        {
            RecentFiles.Add(new RecentFileViewModel(file));
        }

        OnPropertyChanged(nameof(HasRecentFiles));
    }

    private async void OnEffectiveThemeChanged(object? sender, AppTheme effective)
    {
        try
        {
            if (_host is not null)
            {
                await _host.SetThemeAsync(effective).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to push the theme to the preview.");
        }
    }

    private void OnHostZoomChanged(object? sender, ZoomChangedEventArgs e)
    {
        // Originated in the shell, so only the local mirror and settings need updating.
        ActivePane = e.Pane;
        ActiveZoomPercent = e.Percent;
        PersistZoom(e.Pane, e.Percent);
    }

    private void PersistZoom(EditorPane pane, int percent) =>
        _settings.Update(s => pane == EditorPane.Source
            ? s with { SourceZoomPercent = percent }
            : s with { PreviewZoomPercent = percent });

    private void OnSplitterMoved(object? sender, double position) =>
        _settings.Update(s => s with { SplitterPosition = position });

    /// <summary>
    /// Returns the split to an even one. Bound to a double-click on the Split button as well
    /// as on the divider itself, since the divider is a six-pixel target and the button is
    /// the thing people actually aim at.
    /// </summary>
    [RelayCommand]
    private async Task ResetSplitAsync()
    {
        if (_host is null)
        {
            return;
        }

        // Switch to split view first: recentering a divider that is not on screen would look
        // like the double-click did nothing.
        if (ViewMode != ViewMode.SideBySide)
        {
            SetViewModeCommand.Execute("SideBySide");
        }

        await _host.ResetSplitterAsync().ConfigureAwait(true);
        StatusText = "Split reset to an even one";
    }

    private async void OnHostCommand(object? sender, string command)
    {
        try
        {
            // Keyboard shortcuts pressed while the WebView holds the keyboard arrive here,
            // because XAML accelerators do not fire while it does. That is both panes: the
            // editor when the caret is in it, and the preview when someone is reading.
            // HOST_SHORTCUTS in app.js is the list of what can turn up.
            switch (command)
            {
                case "save" when SaveCommand.CanExecute(null):
                    await SaveCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // Ctrl+V with a picture on the clipboard, pressed while the keyboard was in the
                // preview. Said rather than done: an image has to go somewhere in the source,
                // and moving the caret on the user's behalf to a place they cannot see is worse
                // than telling them where the paste belongs.
                case "imagePasteNeedsSource":
                    StatusText = "Paste an image into the source pane";
                    break;

                // Split source's keys answered with words rather than a change: Preview view,
                // too little room, or F6 with one pane on screen. See MainViewModel.SplitSource.
                case "sourceSplitNeedsSource" or "sourceSplitNoRoom" or "nothingToMoveTo":
                    TryShowSourceSplitStatus(command);
                    break;

                // Ctrl+V of what looks like spreadsheet cells, with the preference on. The shell only
                // guesses; the paste decides, and pastes plain text when the cells are not a grid.
                case "pasteTabular":
                    await PasteFromClipboardAsync().ConfigureAwait(true);
                    break;

                // Escape that nothing in the page wanted, so the review sidebar can close the
                // note under the pointer; see CollapseHoveredNote.
                case "escape":
                    CollapseHoveredNote();
                    break;

                case "saveAll" when SaveAllCommand.CanExecute(null):
                    await SaveAllCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "saveAs" when SaveAsCommand.CanExecute(null):
                    await SaveAsCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "open":
                    await OpenCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "openFolder":
                    await OpenFolderCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "newTab":
                    await NewTabCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "bookmarks.clearDocument" when ClearDocumentBookmarksCommand.CanExecute(null):
                    await ClearDocumentBookmarksCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "bookmarks.window":
                    ShowBookmarksCommand.Execute(null);
                    break;

                case "findAll":
                    await FindAllCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "replaceAll":
                    await ReplaceAllCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "close" when CloseTabCommand.CanExecute(null):
                    await CloseTabCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "closeAll" when CloseAllTabsCommand.CanExecute(null):
                    await CloseAllTabsCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "reopenLastClosedTab" when ReopenLastClosedTabCommand.CanExecute(null):
                    await ReopenLastClosedTabCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "print" when PrintCommand.CanExecute(null):
                    await PrintCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "nextTab":
                    NextTabCommand.Execute(null);
                    break;

                case "previousTab":
                    PreviousTabCommand.Execute(null);
                    break;

                // Ctrl+1 to Ctrl+9. The last tab has its own name rather than a number,
                // because which number it is depends on how many are open.
                case "tab.last":
                    ActivateLastTab();
                    break;

                case not null when command.StartsWith("tab.", StringComparison.Ordinal)
                    && int.TryParse(command["tab.".Length..], CultureInfo.InvariantCulture, out int tabNumber):
                    ActivateTabByNumber(tabNumber);
                    break;

                case "wordWrap":
                    await ToggleWordWrapCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // Alt+4 and Alt+Shift+4 pressed with the keyboard in a pane rather than in
                // the chrome, where the window's own accelerators would have caught them.
                //
                // focusOutline can only ever mean "take me there" when it arrives by this
                // route: the panel cannot have the keyboard, or the key would have reached
                // the window instead of the shell.
                case "toggleOutline":
                    await ToggleOutlineCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "focusOutline" when FocusOutlineCommand.CanExecute(null):
                    await FocusOutlineCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // Alt+6 and Alt+Shift+6, by the same route and for the same reason.
                case "toggleFolderPanel":
                    await ToggleFolderPanelCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "focusFolderPanel":
                    await FocusFolderPanelCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "toggleSpellCheck":
                    await ToggleSpellCheckCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "toggleHeadingNumbers" when ToggleHeadingNumbersCommand.CanExecute(null):
                    await ToggleHeadingNumbersCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // "headingNumbers.FromHeading2" and its two neighbours. Dotted as the tab
                // commands above are, because the level is a value the shell is passing rather
                // than three commands that happen to look alike; the name after the dot is the
                // enum member, so the parse on the other side is the mapping.
                case not null when command.StartsWith("headingNumbers.", StringComparison.Ordinal)
                    && SetHeadingNumbersCommand.CanExecute(null):
                    await SetHeadingNumbersCommand
                        .ExecuteAsync(command["headingNumbers.".Length..])
                        .ConfigureAwait(true);
                    break;

                case "formatDocument" when FormatDocumentCommand.CanExecute(null):
                    await FormatDocumentCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // CanFormat rather than CanExecute: the list check behind the gray lags the editor by
                // a debounce, and a key pressed straight after typing a list must not be swallowed.
                // Outside a list the command says so on the status line.
                case "renumberList" when CanFormat:
                    await RenumberListCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "cheatsheet":
                    await ToggleCheatsheetCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "viewSource":
                    await SetViewModeCommand.ExecuteAsync("Source").ConfigureAwait(true);
                    break;

                case "viewSplit":
                    await SetViewModeCommand.ExecuteAsync("SideBySide").ConfigureAwait(true);
                    break;

                case "viewPreview":
                    await SetViewModeCommand.ExecuteAsync("Preview").ConfigureAwait(true);
                    break;

                // An Edit command was invoked while only the preview was showing.
                case "showSource":
                    await ApplyViewModeAsync(ViewMode.SideBySide, persist: true, takeFocus: true)
                        .ConfigureAwait(true);
                    break;

                // The same, for a Find command: Ctrl+F and its family are dead keys in
                // preview view, where neither Monaco nor a XAML accelerator is listening.
                //
                // Split rather than source only, so the preview being read stays beside it,
                // and remembered like any other view change - it is the view the user is now
                // in, however they arrived.
                //
                // Focus is deliberately not taken. The shell puts the keyboard in the search
                // box itself once this switch has laid the pane out; the restore that
                // takeFocus queues would arrive afterwards and pull it back into the
                // document, leaving the widget open and the typing going elsewhere.
                case "showSourceForFind":
                    await ApplyViewModeAsync(ViewMode.SideBySide, persist: true, takeFocus: false)
                        .ConfigureAwait(true);
                    break;

                // Alt+letter pressed while the editor had the keyboard, so it arrived here
                // rather than reaching the window's own accelerators.
                case not null when command.StartsWith("menu.", StringComparison.Ordinal):
                    MenuRequested?.Invoke(this, command["menu.".Length..]);
                    break;

                case "review.toggle":
                    await ToggleReviewCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "copyRichText" when CopyAsRichTextCommand.CanExecute(null):
                    await CopyAsRichTextCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // The color shortcuts and swatches, which carry their color with them:
                // "md.color.text:red".
                case not null when command.StartsWith("md.color.", StringComparison.Ordinal):
                    await ApplyColorCommand.ExecuteAsync(command["md.color.".Length..]).ConfigureAwait(true);
                    break;

                // The table keys' requests: lining a table up as the caret leaves an edited cell,
                // and the commands Monaco forwards from inside a table. Not under "md.", whose
                // catch-all below would hand them to ApplyMarkdownCommand.
                case not null when command.StartsWith("table.", StringComparison.Ordinal):
                    await ApplyTableCommand.ExecuteAsync(command["table.".Length..]).ConfigureAwait(true);
                    break;

                // The format painter's keys. Not under "md.": a copy is a read, not a markdown
                // edit, and the catch-all below would hand both to ApplyMarkdownCommand.
                case "formatPainter.copy":
                    await CopyFormatCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                case "formatPainter.paste":
                    await PasteFormatCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;

                // The format painter's brush: a paint where the mouse was let go, and the page putting it
                // down on Escape.
                case "formatPainter.brush":
                    await PaintWithFormatBrushAsync().ConfigureAwait(true);
                    break;

                case "formatPainter.disarm":
                    IsFormatBrushArmed = false;
                    break;

                // The Format menu's shortcuts, which Monaco owns while the editor has
                // focus and forwards here under an "md." prefix.
                case not null when command.StartsWith("md.", StringComparison.Ordinal):
                    await ApplyMarkdownCommand.ExecuteAsync(command["md.".Length..]).ConfigureAwait(true);
                    break;

                default:
                    _logger.LogDebug("Ignoring unknown shell command {Command}.", command);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shell command {Command} failed.", command);
        }
    }

    private async void OnExternalLinkActivated(object? sender, Uri uri)
    {
        try
        {
            // Two things arrive here as file URIs: a link to a sibling document, and a file
            // dropped onto the preview, which the browser turns into a navigation.
            if (uri.IsFile && File.Exists(uri.LocalPath))
            {
                // Checked here rather than in OpenPathAsync, which the command line and Recent
                // share: a review page is resumed only when someone hands it over.
                if (LooksLikeReviewPage(uri.LocalPath))
                {
                    await ResumeReviewAsync(uri.LocalPath).ConfigureAwait(true);
                }
                else if (LooksLikeLegacyReviewPage(uri.LocalPath))
                {
                    await ExplainLegacyReviewPageAsync(uri.LocalPath).ConfigureAwait(true);
                }
                else if (MarkdownFileTypes.IsSupported(uri.LocalPath) || LooksLikeFolio(uri.LocalPath))
                {
                    await OpenPathAsync(uri.LocalPath).ConfigureAwait(true);
                }
                else
                {
                    await _dialogs.ShowMessageAsync(
                        "Unsupported file",
                        "Marqora opens markdown files: " + string.Join(", ", MarkdownFileTypes.Extensions))
                        .ConfigureAwait(true);
                }

                return;
            }

            // A folder dropped onto the text or the preview: the browser turns it into one
            // navigation to the folder, which becomes the folder panel's root, as a folder
            // dropped on the window's chrome does (P22, C12). A folder link clicked in the
            // preview does not come this way; it arrives as a local link and opens Explorer.
            if (uri.IsFile && Directory.Exists(uri.LocalPath))
            {
                await UseFolderAsRootAsync(uri.LocalPath).ConfigureAwait(true);
                return;
            }

            if (uri.Scheme is "http" or "https" or "mailto")
            {
                await Windows.System.Launcher.LaunchUriAsync(uri);
                return;
            }

            _logger.LogInformation("Ignoring link with unsupported scheme {Scheme}.", uri.Scheme);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not follow link {Uri}.", uri);
        }
    }

    /// <summary>
    /// A link to a file or a folder on this machine, clicked in the preview.
    ///
    /// Markdown opens here, at the heading the anchor names. Anything else opens the way
    /// Explorer would open it, or is shown in Explorer, as the preference says - and a file
    /// that would run as a program asks first either way.
    /// </summary>
    private async void OnLocalLinkActivated(object? sender, LocalLinkActivatedEventArgs e)
    {
        try
        {
            if (e.Path is not { } path)
            {
                await _dialogs.ShowMessageAsync(
                    "Link cannot be followed",
                    $"\"{e.Target}\" is relative to the document's folder, and this document is "
                    + "not saved in one yet. Save it first, then follow the link.")
                    .ConfigureAwait(true);
                return;
            }

            if (Directory.Exists(path))
            {
                LaunchPath(path);
                return;
            }

            if (!File.Exists(path))
            {
                await _dialogs.ShowMessageAsync(
                    "File not found",
                    $"The link points to a file that is not there:\n\n{path}")
                    .ConfigureAwait(true);
                return;
            }

            if (LooksLikeReviewPage(path))
            {
                await ResumeReviewAsync(path).ConfigureAwait(true);
            }
            else if (LooksLikeLegacyReviewPage(path))
            {
                await ExplainLegacyReviewPageAsync(path).ConfigureAwait(true);
            }
            else if (LooksLikeFolio(path))
            {
                await OpenPathAsync(path).ConfigureAwait(true);
            }
            else if (MarkdownFileTypes.IsSupported(path))
            {
                await OpenLinkedDocumentAsync(path, e.Fragment).ConfigureAwait(true);
            }
            else
            {
                await OpenLinkedFileAsync(path).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not follow the local link {Target}.", e.Target);
        }
    }

    /// <summary>
    /// Opens a linked markdown document, or goes to its tab when it is already open, and then
    /// to the heading the link's anchor names.
    /// </summary>
    private async Task OpenLinkedDocumentAsync(string path, string fragment)
    {
        await OpenPathAsync(path).ConfigureAwait(true);

        if (string.IsNullOrEmpty(fragment)
            || _workspace.Active is not { } document
            || !string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Behind the workspace chain, for the reason GoToExportedLine gives: a newly opened
        // tab is rendered there, and its headings are not known until that render has run.
        Guid documentId = document.Id;
        _ui.Post(() => _workspaceChain = RevealAnchorAfterAsync(_workspaceChain, documentId, fragment));
    }

    /// <summary>Swallows its own failures, so the workspace chain can never fault.</summary>
    private async Task RevealAnchorAfterAsync(Task previous, Guid documentId, string fragment)
    {
        await previous.ConfigureAwait(true);

        if (_host is null || _workspace.Active?.Id != documentId)
        {
            return;
        }

        try
        {
            IReadOnlyList<OutlineHeading> outline =
                _outlines.TryGetValue(documentId, out IReadOnlyList<OutlineHeading>? cached) ? cached : [];

            if (LocalLinks.FindHeading(outline, fragment) is not { } heading)
            {
                StatusText = $"No heading here matches #{fragment}";
                return;
            }

            // Recorded before the jump, as the outline does, so the caret moving is not read
            // back as the reader having scrolled somewhere of their own.
            _followedLine = heading.SourceLine;

            await _host.ScrollToLineAsync(heading.SourceLine).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not go to #{Fragment} in a linked document.", fragment);
        }
    }

    /// <summary>
    /// A linked file Marqora does not open itself: handed to its own app, or shown in Explorer,
    /// as the preference says. A file that would run as a program is never started without
    /// asking.
    /// </summary>
    private async Task OpenLinkedFileAsync(string path)
    {
        if (_settings.Current.LocalLinks == LocalLinkAction.ShowInFolder)
        {
            RevealInExplorer(path);
            return;
        }

        if (LocalLinks.IsRunnable(path))
        {
            ConfirmResult answer = await _dialogs.ConfirmAsync(
                "Run this file?",
                $"The link opens {Path.GetFileName(path)}, which Windows will run as a program "
                + "rather than open as a document. Run it only if you trust where this document "
                + $"came from.\n\n{path}",
                primaryText: "Run",
                secondaryText: "Show in folder",
                destructivePrimary: true).ConfigureAwait(true);

            if (answer == ConfirmResult.Secondary)
            {
                RevealInExplorer(path);
            }

            if (answer != ConfirmResult.Primary)
            {
                return;
            }
        }

        LaunchPath(path);
    }

    /// <summary>Opens a file or a folder the way double-clicking it in Explorer would.</summary>
    public void LaunchPath(string path)
    {
        try
        {
            Explorer.Launch(path);
        }
        catch (Exception ex)
        {
            // Most often a file type with nothing registered to open it. Windows would offer
            // "Open with" from Explorer; from here it throws, so Explorer is the fallback.
            _logger.LogWarning(ex, "Could not open {Path} with its default app.", path);
            RevealInExplorer(path);
            StatusText = $"Nothing is set to open {Path.GetFileName(path)}";
        }
    }

    /// <summary>Applied from the shell's status reports.</summary>
    public void UpdateStats(int line, int column, int words, int characters, string? half = null)
    {
        UpdateSourceHalf(half);
        CursorLine = line;
        CursorColumn = column;
        WordCount = words;
        CharacterCount = characters;

        // Format > Diagram Layout follows the caret. Here rather than on the caret report
        // because this one also arrives after an edit, which can change the diagram's type or
        // direction without the caret moving at all.
        RefreshCaretDiagram();
        RefreshCaretNumberedList();
        RefreshCaretTable();

        // The caret is what the outline follows while the source pane is the one in use.
        // Monaco counts lines from one and every line inside this app is counted from zero.
        if (ActivePane == EditorPane.Source)
        {
            FollowLine(line - 1);
        }
    }

    /// <summary>
    /// Records which pane zoom commands should target, and that the keyboard has left the
    /// outline.
    /// </summary>
    /// <remarks>
    /// This is the only thing that clears <see cref="OutlineHasFocus"/>, and deliberately:
    /// it is raised when a document pane reports taking the keyboard, which is the one event
    /// that means the user has genuinely moved on. A menu opening and closing does not reach
    /// here, which is what stops a flyout from being mistaken for leaving the panel.
    /// </remarks>
    public void SetActivePane(EditorPane pane)
    {
        ActivePane = pane;
        OutlineHasFocus = false;
        FolderPanelHasFocus = false;

        // A click into the text is a click outside a slid-out panel. The WebView keeps its
        // pointer events to itself, so a pane taking the keyboard is how the window hears of it.
        NotifyClickedOutsideSlidOutPanel();

        // A pane holding the keyboard is the hand-off complete, whichever way it got there.
        _leavingOutline = false;
        _leftFolderPanelUtc = DateTime.MinValue;

        AppSettings current = _settings.Current;
        ActiveZoomPercent = pane == EditorPane.Source
            ? current.SourceZoomPercent
            : current.PreviewZoomPercent;
    }
}
