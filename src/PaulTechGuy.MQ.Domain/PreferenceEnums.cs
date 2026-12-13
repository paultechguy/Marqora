// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// What a launch with no file on the command line opens.
///
/// <see cref="RestoreSession"/> is member zero because it is what the app has always done,
/// and a settings file written before this preference existed must keep doing it.
/// </summary>
public enum StartupBehavior
{
    /// <summary>Reopen the documents that were on screen when the app last closed.</summary>
    RestoreSession = 0,

    /// <summary>Start on a single empty, untitled tab.</summary>
    EmptyTab = 1,

    /// <summary>Open the welcome document.</summary>
    WelcomeDocument = 2,
}

/// <summary>
/// When a modified document is written back without being asked.
///
/// <see cref="Off"/> is member zero: autosave is the kind of thing that must be opted into,
/// never inherited by surprise from an upgrade.
/// </summary>
public enum AutoSaveMode
{
    /// <summary>Never. Documents are saved only when asked.</summary>
    Off = 0,

    /// <summary>Save when the window loses focus, and when a tab is switched away from.</summary>
    OnFocusLoss = 1,

    /// <summary>Save once typing has paused for the configured number of seconds.</summary>
    AfterDelay = 2,
}

/// <summary>
/// Whether headings are numbered, and which level starts the count.
///
/// One preference for both places a heading is shown: the preview and the outline panel.
/// The panel follows this rather than carrying a switch of its own, so that a section named
/// "2.3" in one is named "2.3" in the other.
///
/// The numbers are added to the rendered copy, never to the document: the markdown source is
/// not rewritten, so nothing here can damage a file. See <see cref="HeadingNumbers"/> for the
/// rule, and HeadingNumberPass for where it is written in.
///
/// The level named is the one that becomes "1", "2", "3"; every level below it becomes a
/// further component, so <see cref="FromHeading2"/> gives 1, 1.1, 1.1.1 starting at h2 and
/// leaves the document's title unnumbered.
///
/// A heading above the chosen level is not numbered, but it does begin a new section: every
/// level beneath it starts again from one. So with <see cref="FromHeading2"/>, each "#"
/// chapter restarts its own "##" numbering rather than the count running on through the
/// whole document.
///
/// The member values are the heading levels themselves, which <see cref="HeadingNumbers"/>
/// relies on: the cast from this enum to the level the count starts at is the mapping rather
/// than a coincidence.
/// </summary>
public enum HeadingNumbering
{
    Off = 0,
    FromHeading1 = 1,
    FromHeading2 = 2,
    FromHeading3 = 3,
}

/// <summary>
/// What sits between a hard-coded section number and the words after it.
///
/// Only reaches a document that has been through <c>Number Sections</c>, which writes the
/// numbers into the markdown itself. It has nothing to say about the numbers the preview and
/// the outline panel show — those are written by HeadingNumberPass and are not text the user
/// owns, so there is nothing there to choose a separator for.
///
/// <see cref="TwoSpaces"/> is member zero and the default because it is what the preview
/// already inserts, which makes <c>Number Sections</c> on an untouched document produce a file
/// that reads the way the screen did a moment earlier. The rest are here because a document
/// that has to match a house style, or a tool at the other end, usually differs in exactly this
/// one character.
/// </summary>
public enum HeadingNumberStyle
{
    /// <summary>1.2␣␣Scope — what the preview inserts.</summary>
    TwoSpaces = 0,

    /// <summary>1.2␣Scope</summary>
    OneSpace = 1,

    /// <summary>1.2.␣Scope</summary>
    DotSpace = 2,

    /// <summary>1.2)␣Scope</summary>
    ParenSpace = 3,

    /// <summary>1.2␣→␣Scope, for a document whose headings line up in a fixed-width editor.</summary>
    Tab = 4,
}

/// <summary>
/// Where a pasted image is written, relative to the document it is pasted into.
///
/// <see cref="DocumentAssets"/> is member zero and the default. A folder per document makes
/// "which images belong to this one" answerable from the path alone, which is what a Save As
/// that has to bring them along, and any later report of images nothing references, both need.
///
/// The other two exist because a repository usually has a convention already. Pasting into a
/// README that has sat beside a docs/images folder for three years should not have to create
/// README.assets next to it.
/// </summary>
public enum ImageFolderMode
{
    /// <summary>A folder per document: "guide.md" gets "guide.assets".</summary>
    DocumentAssets = 0,

    /// <summary>One "images" folder beside the document, shared by every document in it.</summary>
    SharedImages = 1,

    /// <summary>Directly beside the document, with no folder at all.</summary>
    BesideDocument = 2,
}

/// <summary>
/// What clicking a link to a local file that is not markdown does.
///
/// Markdown is not covered: a link to another document always opens it in Marqora, which is
/// what the app is for. This is only about the spreadsheet, the PDF or the picture a document
/// points at.
///
/// <see cref="OpenWithDefaultApp"/> is member zero because it is what the reader asked for by
/// clicking. A file type that can run code still asks first either way; see
/// <see cref="LocalLinks.IsRunnable"/>.
/// </summary>
public enum LocalLinkAction
{
    /// <summary>Open the file in whatever Windows opens it with.</summary>
    OpenWithDefaultApp = 0,

    /// <summary>Launch nothing; show the file selected in Explorer.</summary>
    ShowInFolder = 1,
}

/// <summary>
/// What the preview follows in split view while scroll sync is on.
///
/// <see cref="Scrolling"/> is member zero because it is the default, chosen when the
/// preference was added: a preview that steps with every arrow key while the source stands
/// still is a distraction. Settings files are written with enum names, so a file that chose
/// <see cref="Caret"/> keeps it whatever the numbers are. A file written before the preference
/// existed comes up following scrolling; the release notes say so.
/// </summary>
public enum ScrollFollowMode
{
    /// <summary>
    /// The preview moves when the source scrolls, and otherwise only as far as it must to keep
    /// the caret in view.
    /// </summary>
    Scrolling = 0,

    /// <summary>Every caret move places the preview, so its block sits level with the caret.</summary>
    Caret = 1,
}

/// <summary>
/// The forms Copy Table As puts a table on the clipboard in. Chosen at each copy rather than in
/// Preferences, and the one used last is remembered. Settings files are written with enum names.
/// </summary>
public enum TableCopyFormat
{
    /// <summary>Comma-separated values, RFC 4180.</summary>
    Csv = 0,

    /// <summary>Semicolon-separated, for spreadsheets in regions where the comma is the decimal mark.</summary>
    CsvSemicolon = 1,

    /// <summary>Tab-separated, quoted the way spreadsheets copy their own cells.</summary>
    Tsv = 2,

    /// <summary>A lined-up pipe table, for another markdown document.</summary>
    Markdown = 3,
}

/// <summary>What a copied table's cells hold in the CSV and tab-separated forms.</summary>
public enum TableCopyCellText
{
    /// <summary>The words the preview shows: emphasis, link addresses and escapes taken away.</summary>
    Plain = 0,

    /// <summary>The markdown as written, with only the table's own escapes undone.</summary>
    Markdown = 1,
}
