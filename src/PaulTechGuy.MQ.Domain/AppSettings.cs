// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// User-facing settings persisted between sessions. Every member has a sensible
/// default so a missing or partially corrupt settings file still yields a usable app.
///
/// The properties are <c>set</c> rather than <c>init</c>, and that is load-bearing rather
/// than an oversight.
///
/// System.Text.Json treats an init-only property as a constructor parameter, because that is
/// the only point at which it could assign one. The source generator then emits a single
/// object initializer that assigns <em>every</em> property from an argument array, and any
/// property the JSON did not mention arrives as <c>default(T)</c> - so the initializers on
/// this type were silently overwritten with zero, false and null. A settings file written by
/// an earlier build, which is what every existing user has, therefore came back with word
/// wrap off, line numbers off, diagnostics off and a source font size of nothing.
///
/// An ordinary setter makes the generator construct the object normally and assign only the
/// properties actually present, which is what leaves the defaults below meaning what they
/// say. The record is still only ever changed through <c>with</c>, so nothing mutates one of
/// these in place; the setter exists for the deserializer's benefit.
///
/// The same applies to every record that is persisted - <see cref="WindowPlacement"/>,
/// <see cref="FormatOptions"/>, <see cref="PdfPageSetup"/> and <see cref="RecentFile"/> - and
/// AppSettingsTests holds the test that catches it coming back.
/// </summary>
public sealed record AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>
    /// The color theme every document is drawn and exported in, by id. One for the whole app:
    /// a theme is how Marqora shows and exports markdown, not something a document carries, and
    /// the document's file is never touched.
    ///
    /// Null for Default. The ids belong to the Themes library, which this project does not
    /// reference, so Default's is not written here a second time; an id that no longer names a
    /// theme - one removed in a later version - falls back to Default there as well.
    /// </summary>
    public string? ColorTheme { get; set; }

    /// <summary>
    /// The color theme everything that leaves the app is drawn in - print, PDF, HTML, Folio, Word,
    /// a shared review and the clipboard - by id. Null for the same theme as the screen, which
    /// is the default: an export looks like the preview unless the user has said otherwise.
    /// Exports always take the theme's light palette, because they are white.
    /// </summary>
    public string? ExportColorTheme { get; set; }

    public ViewMode ViewMode { get; set; } = ViewMode.SideBySide;

    public int SourceZoomPercent { get; set; } = ZoomLevel.Default;

    public int PreviewZoomPercent { get; set; } = ZoomLevel.Default;

    public bool ScrollSyncEnabled { get; set; } = true;

    /// <summary>
    /// What the preview follows while scroll sync is on in split view: the source's scrolling,
    /// with the caret only kept in view, which is the default, or every caret move, which is
    /// what it did before the choice existed. Kept while sync is off, so turning sync back on
    /// finds the same choice.
    /// </summary>
    public ScrollFollowMode ScrollFollow { get; set; } = ScrollFollowMode.Scrolling;

    public bool WordWrapEnabled { get; set; } = true;

    public bool ShowLineNumbers { get; set; } = true;

    /// <summary>Render spaces and tabs in the source pane.</summary>
    public bool ShowWhitespace { get; set; }

    /// <summary>Mark where a wrapped source line continues, in the manner of a text editor.</summary>
    public bool ShowWrapGlyph { get; set; }

    /// <summary>
    /// Underline broken links, missing images and the style rules the formatter would fix.
    /// On by default: a dead link renders exactly like a live one, so nothing else in the
    /// app would ever tell you about it.
    /// </summary>
    public bool ShowDiagnostics { get; set; } = true;

    /// <summary>
    /// Underline words that are not in the dictionary.
    ///
    /// On by default, matching <see cref="ShowDiagnostics"/> and the rest of the field: a spell
    /// checker nobody switches on is a spell checker nobody has.
    /// </summary>
    public bool SpellCheckEnabled { get; set; } = true;

    /// <summary>
    /// How many spelling suggestions the right-click menu offers.
    ///
    /// Deliberately not on any preferences page. It is the sort of number almost nobody changes,
    /// and the dialog is better for not carrying a control for it - but a hand-edited settings
    /// file can set it, which is the same escape hatch <see cref="TabSize"/> documents. The menu
    /// builds <see cref="MaximumSpellSuggestionCount"/> slots once and shows this many, so the
    /// value can change without the menu being rebuilt.
    /// </summary>
    public int SpellSuggestionCount { get; set; } = DefaultSpellSuggestionCount;

    public const int DefaultSpellSuggestionCount = 5;

    public const int MinimumSpellSuggestionCount = 1;

    /// <summary>The number of slots the context menu pre-builds, and the ceiling on the setting.</summary>
    public const int MaximumSpellSuggestionCount = 10;

    /// <summary>Reload the document automatically when it changes on disk and has no unsaved edits.</summary>
    public bool ReloadOnExternalChange { get; set; } = true;

    /// <summary>
    /// Show the outline panel beside the document, docked or on the window's edge
    /// (<see cref="OutlinePinned"/>).
    ///
    /// On by default, and docked, beside the folder panel (Paul, 2026-11-17): a new install shows
    /// both panels pinned in the left column, so the two are found rather than hunted for. An
    /// existing settings file keeps whatever it says.
    /// </summary>
    public bool ShowOutline { get; set; } = true;

    /// <summary>
    /// Deepest heading level the outline lists, or 0 for every level.
    ///
    /// Unlimited by default, deliberately. An outline that quietly stopped at H3 would look
    /// like a document with no deeper headings rather than like a setting, and the first
    /// thing anyone would do is go looking for the bug.
    /// </summary>
    public int OutlineMaxDepth { get; set; }

    /// <summary>Fraction of the content width given to the source pane in side-by-side view.</summary>
    public double SplitterPosition { get; set; } = 0.5;

    /// <summary>
    /// Width of the outline panel in device-independent pixels.
    ///
    /// State rather than preference, exactly as <see cref="SplitterPosition"/> is: it
    /// records where a splitter was left on this machine, at this window size, and carrying
    /// it to another machine would be as unwelcome as carrying the window position. Listed
    /// in <see cref="SessionKeys"/> and <see cref="WithSessionOf"/> for that reason.
    /// </summary>
    public double OutlineWidth { get; set; } = DefaultOutlineWidth;

    /// <summary>
    /// What the panel opens at before it has been dragged.
    ///
    /// Wide enough for a third-level heading at the default font without the indent eating
    /// the text, which is the width the panel stops being readable below.
    /// </summary>
    public const double DefaultOutlineWidth = 240;

    /// <summary>
    /// Narrowest the panel may be dragged.
    ///
    /// Below this an indented outline is a column of ellipses: the deepest headings have
    /// spent most of the width on their own indent before the first character is drawn.
    /// </summary>
    public const double MinimumOutlineWidth = 160;

    // ------------------------------------------------------------ folder panel (P10)

    /// <summary>
    /// Show the folder panel above the outline, docked or on the window's edge
    /// (<see cref="FolderPanelPinned"/>).
    ///
    /// On by default, and docked (Paul, 2026-11-17, replacing P6's "off until a folder is chosen"):
    /// with a document open and no folder chosen it offers Open Folder and Use this document's
    /// folder. With no document and no folder it has nothing to show and stays out of the way, so
    /// the landing page still has the window.
    /// </summary>
    public bool ShowFolderPanel { get; set; } = true;

    /// <summary>Open the tree to the active document as tabs change. On by default; the panel menu's switch.</summary>
    public bool FolderRevealActive { get; set; } = true;

    /// <summary>List every file, not only markdown and images. The always-hidden folders stay hidden.</summary>
    public bool FolderShowAllFiles { get; set; }

    /// <summary>Order files newest first rather than by name. Folders stay first, by name (P19).</summary>
    public bool FolderSortByModified { get; set; }

    /// <summary>
    /// Mark the files that differ from the last commit, in the folder panel and the status bar.
    /// On by default: it only reads, stays on this PC, and shows nothing outside a repository.
    /// </summary>
    public bool ShowGitStatus { get; set; } = true;

    /// <summary>
    /// The folder the panel shows, or null when none has been chosen. State, in
    /// <see cref="SessionKeys"/>: a folder on one machine is not a place on another. Restored on
    /// start whatever the startup preference says (P21), because it opens no tabs.
    /// </summary>
    public string? FolderRoot { get; set; }

    /// <summary>
    /// Folders recently chosen as the root, newest first, at most <see cref="MaximumRecentFolders"/>.
    /// State. Nullable for the same reason as <see cref="OpenDocuments"/>; read it through
    /// <see cref="RecentFolderList"/>.
    /// </summary>
    public List<string>? RecentFolders { get; set; }

    /// <summary>The recent-folder list, safe to enumerate whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> RecentFolderList => RecentFolders ?? [];

    public const int MaximumRecentFolders = 10;

    // ------------------------------------------------- docked, on the edge, closed (P29)

    /// <summary>
    /// Whether the folder panel is pinned in the left column (true) or lives on the window's
    /// edge as a tab that slides it out over the text (false). State: the panel's own pin and
    /// unpin set it. Closing the panel is <see cref="ShowFolderPanel"/>, and leaves this alone,
    /// which is how a closed panel comes back where it was.
    /// </summary>
    public bool FolderPanelPinned { get; set; } = true;

    /// <summary>The same for the outline, whose closed state is <see cref="ShowOutline"/>.</summary>
    public bool OutlinePinned { get; set; } = true;

    /// <summary>A panel slid out from the edge slides back when the text or anything else outside it is clicked.</summary>
    public bool SlideAwayOnClickOutside { get; set; } = true;

    /// <summary>A panel slid out from the edge slides back on Escape, and the keyboard returns to the text.</summary>
    public bool SlideAwayOnEscape { get; set; } = true;

    /// <summary>A folder panel slid out from the edge slides back once a file has been opened from it.</summary>
    public bool SlideAwayOnOpenFile { get; set; } = true;

    /// <summary>An outline slid out from the edge slides back once a heading has been picked in it.</summary>
    public bool SlideAwayOnPickHeading { get; set; } = true;

    /// <summary>
    /// The outline's share of the left column's height when the two are stacked, from 0 to 1.
    /// A proportion rather than pixels, so both halves grow with the window. Even halves until
    /// the splitter is dragged; double-clicking it comes back here. State, like
    /// <see cref="SplitterPosition"/>.
    /// </summary>
    public double FolderSplit { get; set; } = DefaultFolderSplit;

    public const double DefaultFolderSplit = 0.5;

    public WindowPlacement Window { get; set; } = WindowPlacement.Default;

    /// <summary>
    /// Geometry of the floating cheatsheet window.
    ///
    /// Nullable rather than defaulted, because the default it would need -
    /// <see cref="DefaultCheatsheetWindow"/> - is not the one <see cref="Window"/> uses, and
    /// a null here says "never placed" without a sentinel size having to stand for it. Read
    /// it through <see cref="CheatsheetPlacement"/>, which never returns null.
    /// </summary>
    public WindowPlacement? CheatsheetWindow { get; set; }

    /// <summary>
    /// The cheatsheet's geometry, safe to use whatever the settings file held. It carries
    /// its own default rather than <see cref="WindowPlacement.Default"/>, which is sized for
    /// the main window.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement CheatsheetPlacement => CheatsheetWindow ?? DefaultCheatsheetWindow;

    /// <summary>A tall, narrow reference panel: wide enough for a table, narrow enough to sit beside the editor.</summary>
    public static WindowPlacement DefaultCheatsheetWindow { get; } = new() { Width = 560, Height = 840 };

    /// <summary>
    /// Where the cheatsheet was scrolled to, in CSS pixels from the top.
    ///
    /// An offset rather than a fraction of the document: the window size is restored
    /// alongside it, so the same offset puts the same text under the same edge. A fraction
    /// would survive a resize better but would drift whenever the cheatsheet was edited.
    /// </summary>
    public int CheatsheetScrollTop { get; set; }

    /// <summary>
    /// Geometry of the Find All window. Nullable for the same reason as
    /// <see cref="CheatsheetWindow"/>; read it through <see cref="FindAllPlacement"/>.
    /// </summary>
    public WindowPlacement? FindAllWindow { get; set; }

    /// <summary>Find All's geometry, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement FindAllPlacement => FindAllWindow ?? DefaultFindAllWindow;

    /// <summary>Wide enough for a line of markdown beside its line number, deep enough to scan.</summary>
    public static WindowPlacement DefaultFindAllWindow { get; } = new() { Width = 760, Height = 560 };

    /// <summary>
    /// Geometry of the export report window. Nullable for the same reason as
    /// <see cref="CheatsheetWindow"/>; read it through <see cref="ExportReportPlacement"/>.
    /// </summary>
    public WindowPlacement? ExportReportWindow { get; set; }

    /// <summary>The export report's geometry, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement ExportReportPlacement => ExportReportWindow ?? DefaultExportReportWindow;

    /// <summary>
    /// Wide enough for a reason and the thing it happened to on one line, and short enough not
    /// to cover the document it is describing - the reader works between the two.
    /// </summary>
    public static WindowPlacement DefaultExportReportWindow { get; } = new() { Width = 720, Height = 460 };

    /// <summary>
    /// Geometry of the Bookmarks window. Nullable for the same reason as
    /// <see cref="CheatsheetWindow"/>; read it through <see cref="BookmarksPlacement"/>.
    /// </summary>
    public WindowPlacement? BookmarksWindow { get; set; }

    /// <summary>The Bookmarks window's geometry, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement BookmarksPlacement => BookmarksWindow ?? DefaultBookmarksWindow;

    /// <summary>Narrow enough to sit beside the editor, deep enough for a few files' bookmarks.</summary>
    public static WindowPlacement DefaultBookmarksWindow { get; } = new() { Width = 520, Height = 560 };

    /// <summary>
    /// Geometry of the Folio preflight window. Nullable for the same reason as
    /// <see cref="CheatsheetWindow"/>; read it through <see cref="FolioPlacement"/>.
    /// </summary>
    public WindowPlacement? FolioWindow { get; set; }

    /// <summary>The Folio window's geometry, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement FolioPlacement => FolioWindow ?? DefaultFolioWindow;

    /// <summary>
    /// Wide enough for a file name and the folder beside it without the folder giving up most
    /// of its characters, and tall enough to arrange a set of documents rather than peer at one.
    /// </summary>
    public static WindowPlacement DefaultFolioWindow { get; } = new() { Width = 940, Height = 660 };

    /// <summary>
    /// How tall the Folio window's problems pane was left, in device-independent pixels.
    ///
    /// Zero means it was never dragged, so the pane opens at its own default. Stored beside the
    /// window rather than inside <see cref="WindowPlacement"/> because it is a split within the
    /// window, exactly as <see cref="SplitterPosition"/> is for the main one.
    /// </summary>
    public double FolioProblemsHeight { get; set; }

    /// <summary>The order the last Folio was shared with, as the window's Order box has it.</summary>
    public FolioOrder FolioOrder { get; set; }

    /// <summary>
    /// The order a Folio's documents were last dragged into, by path. Kept when another order is
    /// picked, so Custom can be gone back to, and cleared by the window's Reset order. Null for
    /// none; <see cref="FolioArrangement"/> has how it meets a set that has changed since.
    /// </summary>
    public List<string>? FolioCustomOrder { get; set; }

    /// <summary>
    /// The documents unticked when a Folio was last shared, by path. Null for none;
    /// <see cref="FolioSelection"/> has how it meets a set that has changed since.
    /// </summary>
    public List<string>? FolioLeftOut { get; set; }

    /// <summary>
    /// Geometry of the preferences window. Nullable for the same reason as
    /// <see cref="CheatsheetWindow"/>; read it through <see cref="PreferencesPlacement"/>.
    /// </summary>
    public WindowPlacement? PreferencesWindow { get; set; }

    /// <summary>The preferences window's geometry, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowPlacement PreferencesPlacement => PreferencesWindow ?? DefaultPreferencesWindow;

    /// <summary>
    /// Room for the sidebar beside a page, and for the longest page without scrolling.
    ///
    /// Wider than it strictly needs to be, deliberately: the wrapping notes at the foot of
    /// several pages are the widest thing on them, and a narrow window turns each into a
    /// column of six words.
    /// </summary>
    public static WindowPlacement DefaultPreferencesWindow { get; } = new() { Width = 900, Height = 620 };

    /// <summary>
    /// Find All's switches, remembered so a search never has to be set up twice. They are
    /// separate from anything the editor's own find widget keeps, which lives in Monaco.
    /// </summary>
    public bool FindMatchCase { get; set; }

    public bool FindWholeWord { get; set; }

    public bool FindUseRegex { get; set; }

    public FindScope FindScope { get; set; } = FindScope.AllDocuments;

    /// <summary>
    /// Find All looks in the folder panel's folder rather than in the open tabs.
    ///
    /// A setting of its own rather than one more <see cref="FindScope"/>, for two reasons. A
    /// version that does not know the name of an enum value cannot read the file at all, and
    /// starts again from defaults; a property it does not know, it ignores. And the tab scope has
    /// to survive beside it, as what is searched when no folder is open.
    /// </summary>
    public bool FindInFolder { get; set; }

    /// <summary>
    /// Select the first match as soon as a Find All search finishes, and put the keyboard on
    /// it - exactly what clicking that row does: the document holding it is activated, the
    /// panes are split if the preview had them to itself, and the match is selected in the
    /// source.
    ///
    /// Off by default. A search that moves you to another tab before you have read the
    /// summary line is a surprise, and the window answers "how many, and where?" at least as
    /// often as it is used to go somewhere. Anyone who does want the jump wants it on every
    /// search, which is what makes this a preference rather than a second button.
    /// </summary>
    public bool FindSelectFirstResult { get; set; }

    /// <summary>
    /// With the source split, Go to Reference shows its answer in the other half and leaves the
    /// half being written in, caret and all, where it was. Off, it moves the caret in the half it
    /// was asked from, as it always does with one source pane.
    ///
    /// On by default: reading a definition beside the text that uses it is what the split is
    /// for. It moves a caret and never changes a document, so either default is safe.
    /// </summary>
    public bool GoToReferenceInOtherHalf { get; set; } = true;

    /// <summary>
    /// Recent search terms, most recent first. Nullable for the same reason as
    /// <see cref="OpenDocuments"/>; read it through <see cref="RecentSearches"/>.
    /// </summary>
    public List<string>? FindHistory { get; set; }

    /// <summary>The recent-search list, safe to enumerate whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> RecentSearches => FindHistory ?? [];

    /// <summary>
    /// Documents to reopen at launch, in tab order. Untitled documents are absent because
    /// they have no path to reopen from.
    ///
    /// Nullable, and read through <see cref="DocumentsToRestore"/>, which never returns null.
    ///
    /// An empty list and "no list at all" mean the same thing here, so there is nothing to
    /// gain from an initializer that would have to be allocated for every settings object
    /// ever constructed. The accessor is what spares every caller the null check.
    /// </summary>
    public List<string>? OpenDocuments { get; set; }

    /// <summary>The open-document list, safe to enumerate whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> DocumentsToRestore => OpenDocuments ?? [];

    /// <summary>
    /// The folder each file dialog was last used in, by what the dialog is for - "open",
    /// "save", "export Word document", "import Open a Folio" - so each opens where it was last
    /// used for that purpose rather than wherever any dialog was last used.
    ///
    /// Kept here rather than left to Windows' own per-dialog memory, which the dialogs also
    /// ask for: Windows never records a folder under %TEMP%, so a Word export saved there
    /// opened in Documents the next time, and nothing said why. Session state, never exported:
    /// a folder on one machine is not a place on another.
    /// </summary>
    public Dictionary<string, string>? DialogFolders { get; set; }

    /// <summary>The folder a dialog was last used in for this purpose, or null.</summary>
    /// <remarks>
    /// Matched whatever the case, by hand: the dictionary a settings file is read into has the
    /// default, case-sensitive comparer, whatever the one it was written from had.
    /// </remarks>
    public string? DialogFolderFor(string purpose) =>
        DialogFolders?.FirstOrDefault(pair => string.Equals(pair.Key, purpose, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>These settings with one dialog's folder remembered.</summary>
    public AppSettings WithDialogFolder(string purpose, string folder) => this with
    {
        DialogFolders = new Dictionary<string, string>(DialogFolders ?? [], StringComparer.OrdinalIgnoreCase)
        {
            [purpose] = folder,
        },
    };

    /// <summary>Index into <see cref="OpenDocuments"/> that was active when the app closed.</summary>
    public int ActiveDocumentIndex { get; set; }

    /// <summary>
    /// The version whose welcome document has already been shown, or null if none has.
    ///
    /// The whole trigger for the welcome document is this string differing from the running
    /// build's version, so a settings file from an earlier build - which has no such key -
    /// correctly reads as "not yet shown".
    /// </summary>
    public string? LastWelcomeVersion { get; set; }

    /// <summary>
    /// The text color the toolbar's Text Color button and Ctrl+Shift+J apply: the last one
    /// picked. Red until one is. Never stored in a document.
    /// </summary>
    public string LastTextColor { get; set; } = DefaultTextColor;

    /// <summary>The background color the Background Color button and Ctrl+Shift+G apply. Yellow until one is picked.</summary>
    public string LastFillColor { get; set; } = DefaultFillColor;

    public const string DefaultTextColor = "red";

    public const string DefaultFillColor = "yellow";

    /// <summary>
    /// Which formatter rules are switched on. Nullable for the same reason as
    /// <see cref="OpenDocuments"/>; read it through <see cref="Formatting"/>.
    /// </summary>
    public FormatOptions? FormatRules { get; set; }

    /// <summary>The formatter rules, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FormatOptions Formatting => FormatRules ?? FormatOptions.Default;

    // ------------------------------------------------------------------ typography

    /// <summary>
    /// Source pane font, or null to keep the stylesheet's stack.
    ///
    /// Null rather than the name of a font: --mq-font-mono in app.css names four faces so a
    /// machine without Cascadia Code still gets something monospaced, and naming only the
    /// first of them here would throw the rest away.
    /// </summary>
    public string? SourceFontFamily { get; set; }

    public int SourceFontSize { get; set; } = TypographyDefaults.SourceFontSize;

    /// <summary>Preview font, or null to keep the stylesheet's stack.</summary>
    public string? PreviewFontFamily { get; set; }

    public double PreviewFontSize { get; set; } = TypographyDefaults.PreviewFontSize;

    /// <summary>Widest the preview column gets, or zero - the default - for no limit.</summary>
    public int PreviewMaxWidth { get; set; } = TypographyDefaults.UnlimitedPreviewWidth;

    // --------------------------------------------------------------------- editor

    public int TabSize { get; set; } = 4;

    /// <summary>
    /// The range the tab-size box accepts, and the range an imported file is held to.
    ///
    /// Stated here rather than in the dialog, because import has to clamp to the same numbers
    /// and a second copy of them would be free to disagree. A hand-edited preferences file is
    /// the only way a tab size the dialog could not produce gets into the settings at all.
    /// </summary>
    public const int MinimumTabSize = 1;

    public const int MaximumTabSize = 16;

    /// <summary>Insert spaces when Tab is pressed rather than a tab character.</summary>
    public bool InsertSpaces { get; set; } = true;

    /// <summary>Off by default: the source pane is narrow in split view, and a minimap costs width.</summary>
    public bool ShowMinimap { get; set; }

    // ---------------------------------------------------------------------- images

    /// <summary>Where a pasted image is written. Member zero is the default; see the enum.</summary>
    public ImageFolderMode ImageFolder { get; set; } = ImageFolderMode.DocumentAssets;

    /// <summary>
    /// Cap the width of an image Marqora encodes from the clipboard.
    ///
    /// On by default. A screenshot from a 4K monitor is several megabytes of PNG, which bloats
    /// the folder beside the document and is too large for the HTML export to embed - and it is
    /// wider than the preview will ever show it at, so the pixels are not doing anything.
    /// </summary>
    public bool LimitPastedImageWidth { get; set; } = true;

    public int MaxPastedImageWidth { get; set; } = 1920;

    /// <summary>
    /// The range the width box accepts, and the range an imported file is held to. Stated here
    /// for the same reason as <see cref="MinimumTabSize"/>: import clamps to these numbers and a
    /// second copy of them would be free to disagree.
    /// </summary>
    public const int MinimumPastedImageWidth = 320;

    public const int MaximumPastedImageWidth = 7680;

    /// <summary>
    /// Whether the cap above also applies to an image file copied in or picked, rather than only
    /// to a bitmap off the clipboard.
    ///
    /// Off, deliberately. A file the user chose is a file they meant, and it is copied byte for
    /// byte; re-encoding it would throw away the original to save space they did not ask to
    /// save. The clipboard case is different because there is no original to preserve - the
    /// bytes are being created here either way.
    /// </summary>
    public bool DownscaleImageFiles { get; set; }

    /// <summary>
    /// Underline images that carry no alt text.
    ///
    /// On by default, and subordinate to <see cref="ShowDiagnostics"/> - with underlining off
    /// nothing is drawn regardless. Its own switch rather than riding that one, because a reader
    /// who finds the accessibility nudge noisy should not have to give up dead-link checking to
    /// silence it.
    /// </summary>
    public bool CheckImageAltText { get; set; } = true;

    /// <summary>
    /// Underline pictures that will not appear: the ones addressed on the web, and the ones kept
    /// somewhere else on this machine.
    ///
    /// On by default, and subordinate to <see cref="ShowDiagnostics"/> like the rule above. Its
    /// own switch for a reason of quantity rather than taste: a README carrying a row of build
    /// badges has eight of these on one line and nothing whatever wrong with it, and somebody who
    /// works on such documents should be able to quiet them without also losing the dead links
    /// and the broken anchors.
    /// </summary>
    public bool ShowBlockedImages { get; set; } = true;

    public bool HighlightCurrentLine { get; set; } = true;

    /// <summary>Carry a list marker onto the next line when Enter is pressed.</summary>
    public bool ContinueLists { get; set; } = true;

    /// <summary>
    /// Repeat an ordered item's number when the item above it already carries the same one.
    ///
    /// The "1. 1. 1." shorthand, where the counting is left to the renderer so that an item
    /// can be inserted mid-list without renumbering the rest by hand. Two siblings agreeing
    /// is the whole signal: nothing fires until the same number has been written twice, and
    /// a list typed out 1, 2, 3 still counts up with this on.
    ///
    /// Off by default because it changes what Enter does, and counting up is what every
    /// document written before this setting existed was typed against. Subordinate to
    /// <see cref="ContinueLists"/> — with that off, Enter is left alone entirely and this
    /// has nothing to act on.
    /// </summary>
    public bool RepeatListNumbers { get; set; }

    /// <summary>
    /// Inside a pipe table, Tab and Shift+Tab move between cells, Enter moves down a row,
    /// Shift+Enter writes a line break in the cell, Ctrl+Enter adds a row below, and Alt with an
    /// arrow moves a row or a column. Outside a table every one of those keys keeps the meaning it
    /// has everywhere else.
    ///
    /// Its own switch because it changes what Tab and Enter do. On by default: none of the keys
    /// writes on its own, only when someone presses it to add a row or a break.
    /// </summary>
    public bool TableEditingKeys { get; set; } = true;

    /// <summary>
    /// Line a table up when the caret leaves a cell whose text was changed, by Tab, Shift+Tab or
    /// Enter. Only that table, and never one merely moved through. Format Document still lines up
    /// every table in the file whatever this says. Subordinate to <see cref="TableEditingKeys"/>.
    /// </summary>
    public bool AlignTablesAsYouType { get; set; } = true;

    /// <summary>
    /// Turn cells copied from a spreadsheet into a pipe table when they are pasted with Ctrl+V.
    /// Off by default: a paste is otherwise text in, text out, and Edit &gt; Paste as Table does
    /// the conversion when it is asked for.
    /// </summary>
    public bool PasteTabularAsTable { get; set; }

    /// <summary>
    /// What a table copied as CSV or tab-separated text holds in its cells: the words the preview
    /// shows, or the markdown as written. The Markdown format always copies the markdown.
    /// </summary>
    public TableCopyCellText TableCopyCellText { get; set; } = TableCopyCellText.Plain;

    /// <summary>
    /// Put an HTML table on the clipboard beside a CSV or tab-separated copy, so a spreadsheet or a
    /// letter pastes real cells whichever separator was chosen. On by default.
    /// </summary>
    public bool TableCopyIncludesHtml { get; set; } = true;

    /// <summary>
    /// Keep a copied cell that starts like a spreadsheet formula from running as one when pasted:
    /// an apostrophe before it in text, the spreadsheet's text format in HTML. On by default.
    /// </summary>
    public bool TableCopyGuardsFormulas { get; set; } = true;

    /// <summary>
    /// The format Copy Table As used last, which the keyboard's list starts on. Not a preference:
    /// the format is chosen at each copy, and this only remembers the choice.
    /// </summary>
    public TableCopyFormat LastTableCopyFormat { get; set; } = TableCopyFormat.Csv;

    /// <summary>
    /// The choices Convert to Table's dialog was last closed with, which it opens on next time
    /// unless the text names its own separator. Not a preference: only the memory of a choice.
    /// </summary>
    public ConvertToTableOptions LastConvertToTable { get; set; } = new();

    /// <summary>Close a bracket, quote or emphasis marker as it is typed.</summary>
    public bool AutoCloseBrackets { get; set; } = true;

    // -------------------------------------------------------------------- preview

    /// <summary>
    /// Whether the preview numbers headings, and from which level.
    ///
    /// Rendered by the stylesheet, never written into the document, so switching it on and
    /// off cannot alter a file.
    /// </summary>
    public HeadingNumbering HeadingNumbering { get; set; }

    /// <summary>
    /// What <c>Number Sections</c> writes between a number and the words after it.
    ///
    /// Unlike <see cref="HeadingNumbering"/> this one does reach the document, because that
    /// command writes real text into the markdown. Member zero is two spaces, which is what the
    /// preview inserts, so a document numbered by the command reads the way the screen did.
    ///
    /// The level to count from is deliberately not stored beside it. The dialog starts from
    /// whatever the document in front of the user is showing, which is a better answer than any
    /// remembered one — and a remembered level would quietly fight it.
    /// </summary>
    public HeadingNumberStyle HeadingNumberStyle { get; set; }

    /// <summary>
    /// Whether opening a document that already numbers its own headings turns Marqora's
    /// numbering off for it.
    ///
    /// On by default. Without it a document carrying "1.2 Scope" in its heading text is rendered
    /// with Marqora's numbers beside the author's, and the reader meets "1  1.2  Scope" before
    /// finding Alt+5. Nothing is written to disk either way: this only sets the per-document
    /// override the reader could have set themselves, and View, Heading Numbers still overrules
    /// it for any document they disagree about.
    ///
    /// Stored nullable so a settings file written before this existed is not read as a decision
    /// to switch it off; read it through <see cref="NumberingDefersToDocument"/>.
    /// </summary>
    public bool? DeferToDocumentNumbering { get; set; }

    /// <summary>
    /// <see cref="DeferToDocumentNumbering"/> with its default applied. Read this rather than
    /// the stored property.
    /// </summary>
    public bool NumberingDefersToDocument => DeferToDocumentNumbering ?? true;

    /// <summary>
    /// Whether double-clicking a diagram in the preview opens its window maximized, with the
    /// diagram fitted to it.
    ///
    /// Off, which is the window the app has always opened: a cascade-sized one beside the
    /// editor, where the point was to glance at a diagram and keep typing. Someone who reads
    /// diagrams on a second monitor wants the other thing every time, and turns this on.
    ///
    /// Holding Shift inverts it rather than forcing maximized, so whichever way this is set
    /// the other window is still one modifier away and neither needs a trip back here.
    /// </summary>
    public bool MaximizeDiagramWindows { get; set; }

    /// <summary>
    /// Whether double-clicking a picture in the preview opens its window maximized.
    ///
    /// Its own switch rather than the diagram one, which would have changed what an existing
    /// setting means. Off, for the same reason that one is: a window beside the editor. Shift
    /// inverts it, as it does for diagrams.
    /// </summary>
    public bool MaximizeImageWindows { get; set; }

    /// <summary>
    /// Move a flowchart's edge labels apart where mermaid drew one on top of another.
    ///
    /// Mermaid puts each label at the middle of its edge and never checks what is already
    /// there, so two edges that pass close together get their labels stacked. With this on,
    /// the preview slides one along its own edge until both can be read - in the drawing only;
    /// the document is never touched. Exports take the same drawing.
    ///
    /// On by default: it changes no file, and readable labels are what anyone drawing the
    /// diagram meant. Its own switch for someone who wants mermaid's drawing exactly as
    /// mermaid made it - to compare with another viewer, say.
    /// </summary>
    public bool SeparateDiagramLabels { get; set; } = true;

    /// <summary>
    /// What clicking a link to a local file that is not markdown does. A link to markdown
    /// always opens in Marqora and is not governed by this.
    /// </summary>
    public LocalLinkAction LocalLinks { get; set; }

    // ---------------------------------------------------------------------- files

    /// <summary>What a launch with no file named on the command line opens.</summary>
    public StartupBehavior Startup { get; set; } = StartupBehavior.RestoreSession;

    /// <summary>
    /// Show the splash screen - the logo, version, architecture, license and project address -
    /// while the main window is being built.
    ///
    /// On by default (Paul, 2026-12-09): it touches no file, and the build it names is what
    /// someone reporting a problem most needs to know. A launch that only hands a file to the
    /// copy already running shows nothing either way, because no window is being built.
    /// </summary>
    public bool ShowSplashScreen { get; set; } = true;

    /// <summary>
    /// Keep bookmarks between sessions, in Marqora's own bookmarks file.
    /// Bookmarks are never written into a document either way.
    ///
    /// On by default: a bookmark that vanished at the next launch would look like a bug. Turned
    /// off, the file is deleted and nothing more is written; the bookmarks of this session stay
    /// until it ends.
    /// </summary>
    public bool KeepBookmarks { get; set; } = true;

    /// <summary>How many unpinned entries the recent list keeps. Pinned entries are never dropped.</summary>
    public int RecentFilesLimit { get; set; } = DefaultRecentFilesLimit;

    public const int DefaultRecentFilesLimit = 15;

    public const int MinimumRecentFilesLimit = 5;

    public const int MaximumRecentFilesLimit = 50;

    public AutoSaveMode AutoSave { get; set; } = AutoSaveMode.Off;

    /// <summary>Seconds of quiet before <see cref="AutoSaveMode.AfterDelay"/> writes.</summary>
    public int AutoSaveDelaySeconds { get; set; } = DefaultAutoSaveDelaySeconds;

    public const int DefaultAutoSaveDelaySeconds = 30;

    public const int MinimumAutoSaveDelaySeconds = 5;

    public const int MaximumAutoSaveDelaySeconds = 600;

    /// <summary>
    /// Line ending written into a document that has never been saved.
    ///
    /// A file that already exists keeps whatever it uses: the workspace reads each document's
    /// ending along with its encoding and writes the same back, and this preference does not
    /// override that. Detect - the default - means a new file gets the platform's own.
    /// </summary>
    public LineEndingStyle NewFileLineEnding { get; set; } = LineEndingStyle.Detect;

    /// <summary>
    /// Write a UTF-8 byte order mark into a document that has never been saved.
    ///
    /// Off by default, matching what the workspace has always written. An existing file keeps
    /// the encoding it was read with either way.
    /// </summary>
    public bool WriteUtf8Bom { get; set; }

    // ----------------------------------------------------------- export and print

    /// <summary>
    /// Page setup the PDF export dialog opens on. Nullable for the same reason as
    /// <see cref="FormatRules"/>; read it through <see cref="PdfDefaults"/>.
    /// </summary>
    public PdfPageSetup? PdfSetup { get; set; }

    /// <summary>The PDF page setup, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PdfPageSetup PdfDefaults => PdfSetup ?? PdfPageSetup.Default;

    /// <summary>
    /// Page setup and extras the Word export dialog opens on. Nullable for the same reason as
    /// <see cref="PdfSetup"/>; read it through <see cref="DocxDefaults"/>.
    /// </summary>
    public DocxExportSetup? DocxSetup { get; set; }

    /// <summary>
    /// The Word export setup, safe to use whatever the settings file held.
    ///
    /// Seeded from the PDF setup until the Word dialog has been answered once, so that
    /// somebody who has already said they work in A4 does not have to say it again to reach
    /// the same paper. After that the two are remembered apart, because a document meant for
    /// editing and one meant for printing want different margins.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DocxExportSetup DocxDefaults => DocxSetup ?? DocxExportSetup.SeededFrom(PdfDefaults);

    /// <summary>
    /// What the HTML export dialog opens on. Nullable for the same reason as
    /// <see cref="PdfSetup"/>; read it through <see cref="HtmlDefaults"/>.
    /// </summary>
    public HtmlExportSetup? HtmlSetup { get; set; }

    /// <summary>The HTML export setup, safe to use whatever the settings file held.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HtmlExportSetup HtmlDefaults => HtmlSetup ?? HtmlExportSetup.Default;

    /// <summary>
    /// The cover, contents and header boxes both export dialogs open on. Nullable for the same
    /// reason as <see cref="PdfSetup"/>; read it through <see cref="LayoutDefaults"/>, and write
    /// it through <see cref="WithLayout"/>.
    /// </summary>
    public ExportLayout? Layout { get; set; }

    /// <summary>
    /// The export layout, safe to use whatever the settings file held.
    ///
    /// A file written before the layout was shared has no <see cref="Layout"/>, and carries the
    /// three boxes on the Word setup instead; that answer is the one read until a new one is
    /// saved. Migrating here, at the one place every reader goes through, rather than in a
    /// loader means both JSON contexts - the settings file and a preferences import - migrate
    /// without either having to remember to.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ExportLayout LayoutDefaults => Layout ?? DocxSetup?.LegacyLayout() ?? ExportLayout.Default;

    /// <summary>
    /// These settings with a new export layout, and the Word setup's old copy of the boxes
    /// dropped, so the file holds one answer rather than a current one and a stale one.
    /// </summary>
    public AppSettings WithLayout(ExportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        return this with { Layout = layout, DocxSetup = DocxSetup?.WithoutLegacyLayout() };
    }

    // ------------------------------------------------------------------- advanced

    /// <summary>Days a log file is kept before it is swept up. Zero keeps them indefinitely.</summary>
    public int LogRetentionDays { get; set; } = DefaultLogRetentionDays;

    public const int DefaultLogRetentionDays = 14;

    public const int MaximumLogRetentionDays = 365;

    // ---------------------------------------------------------------- updates

    /// <summary>
    /// Days between reminders to go and look for a new release. Zero never reminds.
    ///
    /// This is a clock, not a check. Marqora asks GitHub nothing and so cannot tell you
    /// whether a newer version exists - only how long it has been since it last suggested you
    /// look. The reminder hands the releases page to your browser and that is the whole of it,
    /// which is what keeps "no network calls" literally true rather than nearly true.
    ///
    /// Thirty days by default: roughly a release cycle, and a dozen quiet mentions a year for
    /// someone who ignores every one of them. Zero switches it off, matching
    /// <see cref="LogRetentionDays"/>, where zero also means "never do the thing".
    /// </summary>
    public int UpdateReminderDays { get; set; } = DefaultUpdateReminderDays;

    public const int DefaultUpdateReminderDays = 30;

    /// <summary>A year, matching <see cref="MaximumLogRetentionDays"/>. Past that, zero says it better.</summary>
    public const int MaximumUpdateReminderDays = 365;

    /// <summary>
    /// When the reader was last pointed at the releases page, either by the reminder appearing
    /// or by Help, Marqora Releases Online. State rather than a preference, and listed as such in
    /// <see cref="SessionKeys"/>.
    ///
    /// It records what this installation has done, so carrying it to another machine would
    /// import a countdown that machine never started. Null means it has never happened, which
    /// the reminder service reads as "start the clock now" rather than "you are overdue" - a
    /// fresh install is already running the newest release there is.
    /// </summary>
    public DateTimeOffset? LastUpdateReminderUtc { get; set; }

    /// <summary>
    /// The version that was running when <see cref="LastUpdateReminderUtc"/> was last written.
    /// State, for the same reason as the date beside it.
    ///
    /// Compared against the running build so that installing an update restarts the clock:
    /// someone who upgraded last week does not need reminding this week. Kept apart from
    /// <see cref="LastWelcomeVersion"/> deliberately, even though both change on the same
    /// launch - the welcome document and the reminder answer different questions, and letting
    /// one borrow the other's record would tie them together for no gain.
    /// </summary>
    public string? LastUpdateReminderVersion { get; set; }

    public static AppSettings Default => new();

    /// <summary>
    /// Every preference back to its default, with the session's own record of itself left
    /// alone.
    ///
    /// The settings file holds two different kinds of thing: preferences, which the user
    /// chose, and state, which the app recorded about itself - where the window was, which
    /// documents were open, what was searched for. "Restore defaults" means the first of
    /// those. Closing every tab and forgetting the window position would be a surprise, and
    /// not one the button offered to perform.
    ///
    /// See <see cref="WithSessionOf"/> for why the carried-over members are listed by hand.
    /// </summary>
    public static AppSettings ResetPreferences(AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);

        return Default.WithSessionOf(current);
    }

    /// <summary>
    /// The same members as <see cref="WithSessionOf"/>, named as they appear in the settings
    /// file: the state the app recorded about itself rather than anything the user chose.
    ///
    /// Exporting preferences strips these, and importing ignores them if a hand-made file
    /// carries them anyway. Without that, moving preferences between two machines would move
    /// one machine's open tabs and window position onto the other, which is not what the
    /// button offered to do.
    ///
    /// camelCase because that is the naming policy the settings file is written with, and
    /// matched case-insensitively at the point of use so a hand-edited file still lines up.
    ///
    /// Listed by hand for the same reason <see cref="WithSessionOf"/> lists them: the
    /// persistence layer is source-generated to keep the app trim- and AOT-friendly, and a
    /// reflective walk here would undo that. Adding session state means adding it in both
    /// places, and PreferencesTransferTests holds the test that catches only one of them
    /// being done.
    /// </summary>
    public static IReadOnlySet<string> SessionKeys { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "window",
            "cheatsheetWindow",
            "cheatsheetScrollTop",
            "findAllWindow",
            "exportReportWindow",
            "bookmarksWindow",
            "folioWindow",
            "folioProblemsHeight",
            "folioOrder",
            "folioCustomOrder",
            "folioLeftOut",
            "preferencesWindow",
            "findHistory",
            "openDocuments",
            "dialogFolders",
            "activeDocumentIndex",
            "splitterPosition",
            "outlineWidth",
            "folderRoot",
            "recentFolders",
            "folderPanelPinned",
            "outlinePinned",
            "folderSplit",
            "lastWelcomeVersion",
            "lastUpdateReminderUtc",
            "lastUpdateReminderVersion",
        };

    /// <summary>
    /// These preferences, carrying <paramref name="current"/>'s record of the session.
    ///
    /// Used wherever a set of preferences has to be put back without disturbing what the app
    /// has since recorded about itself: restoring defaults, and abandoning a preferences
    /// dialog. In both, the user asked about their settings and said nothing at all about
    /// their open tabs or where the window is.
    ///
    /// It also gives a way to ask whether two settings differ *as preferences*, by
    /// normalising both onto the same session first - which is how the dialog knows whether
    /// there is anything to discard.
    ///
    /// The members are listed by name rather than discovered by reflection: the persistence
    /// layer is source-generated precisely so that the app stays trim- and AOT-friendly, and
    /// a reflective walk here would undo that. The cost is that a new piece of session state
    /// has to be added to this list, which is why they are grouped together and commented as
    /// state above.
    /// </summary>
    public AppSettings WithSessionOf(AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);

        return this with
        {
            Window = current.Window,
            CheatsheetWindow = current.CheatsheetWindow,
            CheatsheetScrollTop = current.CheatsheetScrollTop,
            FindAllWindow = current.FindAllWindow,
            ExportReportWindow = current.ExportReportWindow,
            BookmarksWindow = current.BookmarksWindow,
            FolioWindow = current.FolioWindow,
            FolioProblemsHeight = current.FolioProblemsHeight,
            FolioOrder = current.FolioOrder,
            FolioCustomOrder = current.FolioCustomOrder,
            FolioLeftOut = current.FolioLeftOut,
            PreferencesWindow = current.PreferencesWindow,
            FindHistory = current.FindHistory,
            OpenDocuments = current.OpenDocuments,
            DialogFolders = current.DialogFolders,
            ActiveDocumentIndex = current.ActiveDocumentIndex,
            SplitterPosition = current.SplitterPosition,
            OutlineWidth = current.OutlineWidth,
            FolderRoot = current.FolderRoot,
            RecentFolders = current.RecentFolders,
            FolderPanelPinned = current.FolderPanelPinned,
            OutlinePinned = current.OutlinePinned,
            FolderSplit = current.FolderSplit,
            LastWelcomeVersion = current.LastWelcomeVersion,
            LastUpdateReminderUtc = current.LastUpdateReminderUtc,
            LastUpdateReminderVersion = current.LastUpdateReminderVersion,
        };
    }
}
