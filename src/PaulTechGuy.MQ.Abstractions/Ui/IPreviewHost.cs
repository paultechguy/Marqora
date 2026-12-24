// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>Text the editor reports back after the user types, tagged with its tab.</summary>
public sealed class EditorTextChangedEventArgs(Guid documentId, string text) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public string Text { get; } = text;
}

/// <summary>Identifies a pane and its new zoom percentage.</summary>
public sealed class ZoomChangedEventArgs(EditorPane pane, int percent) : EventArgs
{
    public EditorPane Pane { get; } = pane;

    public int Percent { get; } = percent;
}

/// <summary>
/// A relative link clicked in the preview, resolved against the document's folder.
///
/// Kept apart from <see cref="IPreviewHost.ExternalLinkActivated"/> because a file dropped onto
/// the preview arrives there as a file address too, and the two must not be answered alike: a
/// click on a link to a spreadsheet opens the spreadsheet, while a spreadsheet dropped on the
/// preview is a file Marqora cannot open.
/// </summary>
public sealed class LocalLinkActivatedEventArgs(string target, string? path, string fragment) : EventArgs
{
    /// <summary>The link as written, for a message that has no path to show.</summary>
    public string Target { get; } = target;

    /// <summary>
    /// The full path the link names, or null when the document has not been saved and so
    /// has no folder to resolve against. It may name something that is not there.
    /// </summary>
    public string? Path { get; } = path;

    /// <summary>The anchor after the '#', decoded, or empty when there is none.</summary>
    public string Fragment { get; } = fragment;
}

/// <summary>
/// A right-click inside one of the panes, and everything the host needs to put a menu up
/// for it.
///
/// The panes draw no menu of their own. Monaco's is switched off and so is Chromium's, so
/// that both context menus are ordinary WinUI flyouts styled from Themes/Menus.xaml along
/// with the header menu bar - rather than three menus from three toolkits, one of which
/// followed Edge's dark mode instead of the app's theme.
///
/// The position is in the WebView's own coordinates, measured from its top-left corner in
/// device-independent pixels, which is what a flyout wants. Pane zoom does not enter into
/// it: the source pane zooms by changing font size and the preview by scaling its content,
/// so neither moves the pointer relative to the surface it was clicked on.
///
/// What was under the pointer travels with the event rather than being fetched afterwards.
/// A menu is only worth showing at the moment of the click, and asking the page about it
/// later would race with the user typing.
/// </summary>
public sealed class PaneContextMenuEventArgs(
    EditorPane pane,
    double x,
    double y,
    bool hasSelection,
    string? linkUrl,
    string? imageUrl,
    SpellingHit? spelling,
    LinkFindingHit? linkFinding,
    DiagramHit? diagram,
    int sourceLine = -1,
    string? openableImage = null,
    int tableLine = -1,
    PreviewPlace? place = null) : EventArgs
{
    /// <summary>
    /// Where in the document the preview was right-clicked, or what is selected there; null in the
    /// source pane, and where the preview has nothing that came from a source line.
    /// </summary>
    public PreviewPlace? Place { get; } = place;

    /// <summary>
    /// The zero-based source line of the header of the table right-clicked in the preview, as the
    /// preview drew it; -1 when the click was not on a table.
    /// </summary>
    public int TableLine { get; } = tableLine;

    /// <summary>
    /// The address of the picture under the pointer, as the preview loaded it, when that
    /// picture can open in a window of its own; null otherwise. Unlike <see cref="ImageUrl"/>
    /// it is never turned into a path, because the image window resolves it itself.
    /// </summary>
    public string? OpenableImage { get; } = openableImage;

    public EditorPane Pane { get; } = pane;

    public double X { get; } = x;

    public double Y { get; } = y;

    /// <summary>Whether anything is selected in that pane, which is what enables Copy and Cut.</summary>
    public bool HasSelection { get; } = hasSelection;

    /// <summary>The link that was right-clicked, already absolute, or null.</summary>
    public string? LinkUrl { get; } = linkUrl;

    /// <summary>The image that was right-clicked, already absolute, or null.</summary>
    public string? ImageUrl { get; } = imageUrl;

    /// <summary>The misspelling that was right-clicked, or null if the pointer was not on one.</summary>
    public SpellingHit? Spelling { get; } = spelling;

    /// <summary>The dead link that was right-clicked, or null if the pointer was not on one.</summary>
    public LinkFindingHit? LinkFinding { get; } = linkFinding;

    /// <summary>The rendered diagram that was right-clicked, or null if there was none.</summary>
    public DiagramHit? Diagram { get; } = diagram;

    /// <summary>
    /// The zero-based source line under the pointer, or -1 off the text or in the preview. What
    /// the Diagram Layout submenu reads to find the diagram it is about; the spelling and link
    /// blocks carry their own lines because theirs come from a marker, not the pointer.
    /// </summary>
    public int SourceLine { get; } = sourceLine;
}

/// <summary>
/// A place in the preview, for Select in Source: the two ends of its selection, the same one twice
/// when it stays in one block, or the block under the pointer when nothing is selected.
/// </summary>
public sealed record PreviewPlace(bool IsSelection, PreviewSpot First, PreviewSpot Last);

/// <summary>
/// One end of a <see cref="PreviewPlace"/>: the block, and the part of its text that was selected.
/// </summary>
/// <param name="Line">Zero-based source line the block starts on.</param>
/// <param name="NextLine">The line the next block starts on, or -1 when there is none.</param>
/// <param name="Cell">Which cell of a table row, counting from zero, or -1 outside a table.</param>
/// <param name="IsCode">Whether the block is a code block.</param>
/// <param name="Before">The block's text in front of the selected part, as the preview shows it.</param>
/// <param name="Quote">The selected part; empty when it has no text to match, such as an equation.</param>
/// <param name="After">The rest of the block's text.</param>
public sealed record PreviewSpot(int Line, int NextLine, int Cell, bool IsCode, string Before, string Quote, string After);

/// <summary>
/// Where to put Insert Reference's heading picker when it was asked for from the keyboard or
/// the Insert menu rather than a right-click: just below the caret, in the WebView's own
/// coordinates like <see cref="PaneContextMenuEventArgs"/>.
/// </summary>
public sealed class ReferenceRequestedEventArgs(double x, double y, bool hasSelection) : EventArgs
{
    public double X { get; } = x;

    public double Y { get; } = y;

    /// <summary>Whether text is selected, which is what decides that it becomes the link.</summary>
    public bool HasSelection { get; } = hasSelection;
}

/// <summary>
/// Where to put Copy Table As's list when it was asked for from the keyboard: just below the
/// caret, in the WebView's own coordinates like <see cref="PaneContextMenuEventArgs"/>.
/// </summary>
public sealed class TableCopyRequestedEventArgs(double x, double y) : EventArgs
{
    public double X { get; } = x;

    public double Y { get; } = y;
}

/// <summary>
/// A rendered diagram the pointer was over.
///
/// The markup travels with the click rather than being fetched when an item is chosen, for
/// the same reason the pop-out window is handed the SVG rather than the definition: it is
/// what Copy as SVG and the HTML export write, and it cannot then disagree with what was on
/// screen when the menu went up.
///
/// The hash names the diagram for the one thing markup alone cannot do - rasterizing it -
/// which happens back in the shell, where the diagram is laid out.
/// </summary>
/// <param name="Hash">Names the diagram, for the rasterizing and for finding an open window.</param>
/// <param name="Svg">What was on screen when the menu went up.</param>
/// <param name="Index">
/// Where it sits in the document, which is the number the pop-out window puts in its title.
/// Only the Open items need it.
/// </param>
/// <param name="OutputSvg">
/// The same diagram drawn for leaving the app, which is light whatever the screen shows. The
/// same markup as <paramref name="Svg"/> while the app is light.
/// </param>
public readonly record struct DiagramHit(string Hash, string Svg, int Index, string OutputSvg);

/// <summary>
/// A dead link the pointer was over, and the range the whole reference occupies.
///
/// The range comes from the decoration the analyzer published rather than from re-reading the
/// line, for the same reason <see cref="SpellingHit"/> does: the decoration has moved with every
/// edit since, so it is the one place that still knows where the reference is. Positions are
/// zero-based, like everything else inside the app.
/// </summary>
public readonly record struct LinkFindingHit(
    string Url,
    LinkFindingKind Kind,
    int Line,
    int Start,
    int End);

/// <summary>
/// A misspelled word the pointer was over, and the range that would be replaced.
///
/// The range comes from the marker the analyzer published rather than from asking the editor
/// what word is at that position: the two can disagree about where a hyphenated or
/// apostrophised word begins, and the one that was underlined is the one the user is pointing
/// at. Positions are zero-based, like everything else inside the app.
/// </summary>
public readonly record struct SpellingHit(string Word, int Line, int Start, int End, bool Repeated);

/// <summary>
/// What the preview needs in order to keep following a diagram on behalf of a window.
///
/// The id belongs to the window and never changes. <see cref="Hash"/> is the diagram's
/// definition as the window last saw it, which is where the preview resumes tracking from;
/// it moves as the diagram is edited, and the preview reports each new value back.
/// </summary>
public readonly record struct DiagramWatch(Guid Id, Guid DocumentId, string Hash);

/// <summary>
/// A diagram the user asked to see in its own window.
///
/// Carries the rendered SVG rather than the mermaid definition: the preview has already done
/// the work, so a pop-out costs nothing and cannot disagree with what is on screen. The hash
/// of the definition comes too, so a second double-click on the same diagram can find the
/// window already showing it.
/// </summary>
public sealed class DiagramActivatedEventArgs(
    Guid documentId,
    int index,
    string hash,
    string svg,
    string outputSvg,
    bool shiftHeld) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    /// <summary>Where the diagram sat when it was opened. A label, not an identity.</summary>
    public int Index { get; } = index;

    public string Hash { get; } = hash;

    public string Svg { get; } = svg;

    /// <summary>
    /// The drawing the window prints, exports and copies: light, whatever the screen shows.
    /// Dark mode is a screen setting, and nothing that leaves the app is dark.
    /// </summary>
    public string OutputSvg { get; } = outputSvg;

    /// <summary>
    /// Whether Shift was down for the double-click, as a fact about the click rather than a
    /// decision about the window.
    ///
    /// It means "the other one", not "maximized": it inverts the MaximizeDiagramWindows
    /// preference, so with that preference on it is what asks for an ordinary window. The
    /// preference is read where every other one is read, which is why only the raw modifier
    /// travels this far.
    /// </summary>
    public bool ShiftHeld { get; } = shiftHeld;
}

/// <summary>
/// A picture the user double-clicked in the preview, to see in its own window.
///
/// Carries the address the preview loaded it from and never a path: the host resolves it
/// against the posting tab's folder, so the page cannot name a file outside it.
/// </summary>
public sealed class ImageActivatedEventArgs(Guid documentId, string source, bool shiftHeld) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    /// <summary>https://marqora.document/... or a data: address.</summary>
    public string Source { get; } = source;

    /// <summary>
    /// Shift, raw. Like a diagram's, it means "the other one": it inverts the
    /// MaximizeImageWindows preference where that is read.
    /// </summary>
    public bool ShiftHeld { get; } = shiftHeld;
}

/// <summary>
/// A watched diagram re-rendered after an edit. Only diagrams with a window open are
/// reported, and only when the SVG actually changed.
///
/// The hash is the definition the preview is now tracking, which the window keeps so that
/// reopening the same diagram finds it rather than opening a second copy.
/// </summary>
public sealed class DiagramUpdatedEventArgs(Guid diagramId, string hash, int index, string svg, string outputSvg)
    : EventArgs
{
    public Guid DiagramId { get; } = diagramId;

    public string Hash { get; } = hash;

    public int Index { get; } = index;

    public string Svg { get; } = svg;

    /// <summary>The light drawing; see <see cref="DiagramActivatedEventArgs.OutputSvg"/>.</summary>
    public string OutputSvg { get; } = outputSvg;
}

/// <summary>
/// A watched diagram whose definition no longer parses. The window keeps its last good
/// render and says that what it shows has stopped matching the source.
/// </summary>
public sealed class DiagramInvalidEventArgs(Guid diagramId, string message) : EventArgs
{
    public Guid DiagramId { get; } = diagramId;

    /// <summary>Mermaid's own complaint, passed through rather than summarised.</summary>
    public string Message { get; } = message;
}

/// <summary>
/// The reviewer asked to comment on the preview's selection - with the Comment button, or
/// Ctrl+Shift+M - and the shell has read it.
///
/// Either <see cref="Anchor"/> is set, or <see cref="Problem"/> says why the selection cannot be
/// one: <c>none</c> (nothing selected), <c>multiBlock</c> (it spans two blocks), <c>overlap</c>
/// (it runs into an existing comment), <c>unsupported</c> (a picture, diagram or equation is in
/// it) or <c>inactive</c> (no review is on).
/// </summary>
public sealed class CommentRequestedEventArgs(Guid documentId, ReviewAnchor? anchor, string? problem) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public ReviewAnchor? Anchor { get; } = anchor;

    public string? Problem { get; } = problem;
}

/// <summary>The reviewer clicked a comment in the preview, or selected inside one.</summary>
public sealed class CommentActivatedEventArgs(Guid documentId, Guid commentId) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public Guid CommentId { get; } = commentId;
}

/// <summary>
/// The pointer moved onto a comment in the preview, or off every comment
/// (<see cref="CommentId"/> null). Reported only when it changes.
/// </summary>
public sealed class CommentHoveredEventArgs(Guid documentId, Guid? commentId) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public Guid? CommentId { get; } = commentId;
}

/// <summary>
/// The shell drew a document's comments, and these could not be found in the page: their
/// passage is not where the anchor says, nor anywhere else on its line. Reported after every
/// draw, an empty list included, so a comment that comes back is heard about too.
/// </summary>
public sealed class CommentsPlacedEventArgs(Guid documentId, IReadOnlyList<Guid> missing) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public IReadOnlyList<Guid> Missing { get; } = missing;
}

/// <summary>
/// Where a document's bookmarks are now, as the source pane reports them.
/// <see cref="Generation"/> goes to <c>IBookmarks.ReportAsync</c>, which refuses a report
/// older than a whole-document replacement. <see cref="Toggled"/> is set when a toggle caused it.
/// </summary>
public sealed class BookmarksReportedEventArgs(
    Guid documentId,
    int generation,
    IReadOnlyList<Bookmark> marks,
    BookmarkToggle? toggled = null) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public int Generation { get; } = generation;

    public IReadOnlyList<Bookmark> Marks { get; } = marks;

    public BookmarkToggle? Toggled { get; } = toggled;
}

/// <summary>What a toggle did, for the status bar (D17): a bookmark added on <see cref="Line"/>, or removed from it.</summary>
public sealed record BookmarkToggle(bool Added, int Line);

/// <summary>
/// A whole-document replacement hid a document's bookmarks (D4). <see cref="Marks"/> are in the
/// coordinates of <see cref="TextBefore"/>, the text before the first replacement not yet
/// answered; the host relocates them into <see cref="TextAfter"/> and answers with
/// <see cref="IPreviewHost.SetBookmarksAsync"/>, passing <see cref="Generation"/> back. The page
/// sends both texts so that no call site of a replacement has to keep the old one.
/// </summary>
public sealed class BookmarksDisplacedEventArgs(
    Guid documentId,
    int generation,
    IReadOnlyList<Bookmark> marks,
    string textBefore,
    string textAfter) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public int Generation { get; } = generation;

    public IReadOnlyList<Bookmark> Marks { get; } = marks;

    public string TextBefore { get; } = textBefore;

    public string TextAfter { get; } = textAfter;
}

/// <summary>What moving between bookmarks has to say in the status bar (D6, D16).</summary>
public enum BookmarkStatus
{
    /// <summary>The document has no bookmarks to go to.</summary>
    None,

    /// <summary>Next went past the last bookmark to the first, or Previous past the first to the last.</summary>
    Wrapped,

    /// <summary>Ctrl+F2 in Preview view, where there is no line to toggle.</summary>
    ToggleInPreview,
}

public sealed class BookmarkStatusEventArgs(Guid documentId, BookmarkStatus status, bool forward) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public BookmarkStatus Status { get; } = status;

    /// <summary>For <see cref="BookmarkStatus.Wrapped"/>: whether it was Next.</summary>
    public bool Forward { get; } = forward;
}

/// <summary>
/// Whether the source pane of the document in front is split into two halves, and whether there
/// is room to split it. Reported by the shell, which owns the split: the host keeps it only for
/// View > Split Source's check mark and whether the item is lit.
/// </summary>
public sealed class SourceSplitChangedEventArgs(Guid documentId, bool isOpen, bool canSplit) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public bool IsOpen { get; } = isOpen;

    /// <summary>False when the source pane is too short to hold two halves of a line each.</summary>
    public bool CanSplit { get; } = canSplit;
}

/// <summary>
/// Go to Reference, asked from the source pane: the live text, the caret, and which of the
/// answers to go to when the same question is asked again. Line and column are zero-based.
/// </summary>
public sealed class ReferenceLookupEventArgs(
    Guid documentId, int version, string text, int line, int column, bool nextUse, int afterLine, int afterColumn) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    /// <summary>The editor's version of the text, sent back with the answer so a stale one is dropped.</summary>
    public int Version { get; } = version;

    public string Text { get; } = text;

    public int Line { get; } = line;

    public int Column { get; } = column;

    /// <summary>Go to Next Use (Shift+F12) rather than Go to Reference (F12).</summary>
    public bool NextUse { get; } = nextUse;

    /// <summary>
    /// For Go to Next Use in a split source, where the other half's last use is, zero-based, so
    /// the next is the one after it; negative when the caret's own place decides.
    /// </summary>
    public int AfterLine { get; } = afterLine;

    public int AfterColumn { get; } = afterColumn;
}

/// <summary>
/// Moving between files went past this document's last bookmark, or before its first (D6); the
/// host takes it on to the next file in window order.
/// </summary>
public sealed class BookmarkBoundaryEventArgs(Guid documentId, bool forward) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public bool Forward { get; } = forward;
}

/// <summary>A bookmark was gone to: the current one, for the Bookmarks window, and its line is now settled.</summary>
public sealed class BookmarkArrivedEventArgs(Guid documentId, string id) : EventArgs
{
    public Guid DocumentId { get; } = documentId;

    public string Id { get; } = id;
}

/// <summary>
/// One comment as the preview draws it: where, what number, whether it is still being written,
/// and its type, which colors its number.
/// </summary>
public sealed record ReviewMark(Guid Id, int Number, ReviewAnchor Anchor, bool Draft, ReviewCommentType Type = ReviewCommentType.Info);

/// <summary>
/// One comment as the review page carries it: its number, its type, and what it says as HTML
/// from <see cref="CommentMarkup.ToHtml"/> - built here so the page does not parse the markup a
/// second time.
/// </summary>
/// <param name="ShowLabel">
/// Whether the note shows its type's label. Only when the page holds two or more types: on a
/// page that is all Info, which most are, a label on every note would tell nobody anything.
/// </param>
public sealed record ReviewNote(Guid Id, int Number, string Html, ReviewCommentType Type = ReviewCommentType.Info, bool ShowLabel = false);

/// <summary>
/// A review page's body as the shell built it, and which comments it found a place for. A
/// comment missing from <paramref name="Placed"/> has no note in the margin; the page's summary
/// carries it instead.
/// </summary>
public sealed record ReviewPageBody(string Html, IReadOnlySet<Guid> Placed)
{
    public static ReviewPageBody Empty { get; } = new(string.Empty, new HashSet<Guid>());
}

/// <summary>
/// What a PDF export did: which engine wrote the file, and what the PDF lost that the
/// document asked for - diagrams the preview could not draw, by line - for the export report.
/// Pictures are not here: the host cannot see the
/// document's links, and the view model checks those itself.
/// </summary>
public sealed record PdfExportOutcome(PrintEngine Engine, IReadOnlyList<ExportIssue> Issues);

/// <summary>
/// The bridge to the WebView-hosted editor and preview surface.
///
/// The shell keeps one editor model and one cached preview per open document, so switching
/// tabs restores undo history, cursor and scroll position without re-rendering. The view
/// model talks to this interface only, so the hosting technology can be replaced without
/// touching MVVM code.
/// </summary>
public interface IPreviewHost
{
    /// <summary>True once the shell document has loaded and the bridge handshake completed.</summary>
    bool IsReady { get; }

    /// <summary>
    /// Which page the shell is: zero for the first, one more each time a crash lost the page
    /// and everything that had been sent to it.
    ///
    /// Something sent while this reads N reaches page N, whether it went straight in or waited
    /// in the queue for the page to be ready. So a caller that remembers what it sent, and to
    /// which page, knows what the page in front of it already has, and what a rebuilt one has
    /// lost.
    /// </summary>
    int PageGeneration { get; }

    event EventHandler? Ready;

    event EventHandler<EditorTextChangedEventArgs>? EditorTextChanged;

    /// <summary>Raised when the user activates a link that points outside the document.</summary>
    event EventHandler<Uri>? ExternalLinkActivated;

    /// <summary>Raised when the user clicks a relative link to a file or a folder.</summary>
    event EventHandler<LocalLinkActivatedEventArgs>? LocalLinkActivated;

    /// <summary>Raised when the user zooms with Ctrl and the mouse wheel inside a pane.</summary>
    event EventHandler<ZoomChangedEventArgs>? ZoomChanged;

    /// <summary>Raised when the user drags the in-page splitter. Value is the source-pane fraction.</summary>
    event EventHandler<double>? SplitterMoved;

    /// <summary>Raised for editor-originated commands such as save.</summary>
    event EventHandler<string>? CommandInvoked;

    /// <summary>
    /// Raised in response to <see cref="RequestSelectionForClipboardAsync"/> and to
    /// <see cref="RequestPreviewSelectionForClipboardAsync"/>. Either way the payload is
    /// text for the clipboard, so both replies come back the same way.
    /// </summary>
    event EventHandler<string>? SelectionCopied;

    /// <summary>Raised when the user right-clicks in either pane.</summary>
    event EventHandler<PaneContextMenuEventArgs>? ContextMenuRequested;

    /// <summary>
    /// The source pane wants the heading picker for Insert Reference, at the caret: Ctrl+R in
    /// the editor, or the shell's answer to <see cref="RequestReferenceAsync"/>.
    /// </summary>
    event EventHandler<ReferenceRequestedEventArgs>? ReferenceRequested;

    /// <summary>
    /// The source pane wants Copy Table As's list at the caret: Ctrl+Shift+Alt+C in the editor, or
    /// the shell's answer to <see cref="RequestTableCopyAsync"/>.
    /// </summary>
    event EventHandler<TableCopyRequestedEventArgs>? TableCopyRequested;

    /// <summary>
    /// Ctrl+V arrived with an image on the clipboard, and the editor stood down so the host
    /// could take it.
    ///
    /// Carries nothing on purpose. What the page can see of a pasted image is the browser's own
    /// re-encode of it, and a copied file's path it cannot see at all - so the host reads the
    /// Windows clipboard itself rather than being handed several megabytes across the bridge.
    /// </summary>
    event EventHandler? ImagePasteRequested;

    /// <summary>Raised when the user double-clicks a rendered diagram in the preview.</summary>
    event EventHandler<DiagramActivatedEventArgs>? DiagramActivated;

    /// <summary>Raised when the user double-clicks a picture in the preview.</summary>
    event EventHandler<ImageActivatedEventArgs>? ImageActivated;

    /// <summary>The reviewer asked to comment on the preview's selection.</summary>
    event EventHandler<CommentRequestedEventArgs>? CommentRequested;

    /// <summary>The reviewer clicked an existing comment in the preview.</summary>
    event EventHandler<CommentActivatedEventArgs>? CommentActivated;

    /// <summary>The reviewer double-clicked a comment in the preview, to edit it.</summary>
    event EventHandler<CommentActivatedEventArgs>? CommentEditRequested;

    /// <summary>The pointer moved onto a comment in the preview, or off it.</summary>
    event EventHandler<CommentHoveredEventArgs>? CommentHovered;

    /// <summary>The shell drew a document's comments, and says which it could not place.</summary>
    event EventHandler<CommentsPlacedEventArgs>? CommentsPlaced;

    /// <summary>
    /// A document's bookmarks moved with its text, or one was toggled.
    /// Sent at once after a toggle and after <see cref="SetBookmarksAsync"/>, otherwise 300 ms after
    /// the last edit that moved one, and when a tab closes with a report still waiting.
    /// </summary>
    event EventHandler<BookmarksReportedEventArgs>? BookmarksChanged;

    /// <summary>A whole-document replacement hid a document's bookmarks for the host to relocate (D4).</summary>
    event EventHandler<BookmarksDisplacedEventArgs>? BookmarksDisplaced;

    /// <summary>Moving between bookmarks wrapped or found none, or Ctrl+F2 was pressed in Preview view.</summary>
    event EventHandler<BookmarkStatusEventArgs>? BookmarkStatusReported;

    /// <summary>Moving between files ran out of bookmarks in the document in front (D6).</summary>
    event EventHandler<BookmarkBoundaryEventArgs>? BookmarkBoundaryReached;

    /// <summary>A bookmark was gone to (D6).</summary>
    event EventHandler<BookmarkArrivedEventArgs>? BookmarkArrived;

    /// <summary>Raised when a diagram named by <see cref="WatchDiagrams"/> re-rendered.</summary>
    event EventHandler<DiagramUpdatedEventArgs>? DiagramUpdated;

    /// <summary>The document in front was split or unsplit, or its room to split changed.</summary>
    event EventHandler<SourceSplitChangedEventArgs>? SourceSplitChanged;

    /// <summary>Go to Reference was asked for, by F12 or by a menu item sent through the shell.</summary>
    event EventHandler<ReferenceLookupEventArgs>? ReferenceLookupRequested;

    /// <summary>
    /// Raised when a watched diagram is no longer in its document - the fenced block was
    /// deleted, or the document was closed. Carries the window's id.
    /// </summary>
    event EventHandler<Guid>? DiagramRemoved;

    /// <summary>Raised when a watched diagram stops parsing, and again once it parses.</summary>
    event EventHandler<DiagramInvalidEventArgs>? DiagramInvalid;

    /// <summary>
    /// Names the diagrams worth reporting changes for, replacing any previous list.
    ///
    /// Pop-out windows are the only thing that cares, and there are usually none, so the
    /// shell is told what to watch rather than pushing every diagram it renders. A document
    /// full of diagrams would otherwise send its whole rendered output across the bridge on
    /// every keystroke.
    /// </summary>
    void WatchDiagrams(IReadOnlyCollection<DiagramWatch> diagrams);

    // --------------------------------------------------------------------- tabs

    /// <summary>Creates an editor model and preview cache for a newly opened document.</summary>
    Task OpenTabAsync(Guid documentId, string sourceText, RenderedMarkdown rendered);

    /// <summary>
    /// Brings a tab's editor model and cached preview on screen. The host maps the
    /// document's folder for relative assets before the preview is shown.
    /// </summary>
    Task ActivateTabAsync(Guid documentId, string? documentPath);

    /// <summary>Disposes a tab's editor model and cached preview.</summary>
    Task CloseTabAsync(Guid documentId);

    /// <summary>Replaces a tab's preview HTML, redrawing only if that tab is on screen.</summary>
    Task UpdatePreviewAsync(Guid documentId, RenderedMarkdown rendered);

    /// <summary>Replaces a tab's editor text, for a reload from disk.</summary>
    Task SetTabTextAsync(Guid documentId, string sourceText, RenderedMarkdown rendered);

    /// <summary>Clears the surface when the last tab closes.</summary>
    Task ClearAsync();

    // ----------------------------------------------------------------- app state

    Task SetViewModeAsync(ViewMode mode);

    Task SetThemeAsync(AppTheme effectiveTheme);

    /// <summary>
    /// Puts a color theme in force for every document, by id. The page holds every theme's
    /// palettes already, so this names one rather than sending colors. Nothing is saved here.
    /// </summary>
    /// <param name="preview">
    /// True for the theme gallery's hover: the theme shows, but is not the one a page rebuilt
    /// after a crash comes back in, and the page waits for the pointer to rest before it
    /// redraws diagrams, so sweeping across the gallery does not draw every one of them.
    /// </param>
    Task SetColorThemeAsync(string themeId, bool preview = false);

    /// <summary>
    /// The color theme exports are drawn in, by id, already resolved: the screen's own when the
    /// user has not named one for exports.
    /// </summary>
    Task SetExportColorThemeAsync(string themeId);

    /// <summary>
    /// Gives the page every palette again, after the user's own themes changed, and says which
    /// two are in force. Documents and diagrams recolor in place.
    /// </summary>
    Task ReloadColorThemesAsync(string themeId, string exportThemeId);

    Task SetZoomAsync(EditorPane pane, ZoomLevel zoom);

    Task SetScrollSyncAsync(bool enabled);

    /// <summary>
    /// Arms or puts down the format brush in the source pane: its pointer over the text, and a
    /// paint reported when the mouse is let go there. The view model
    /// owns the state; the page only shows it and says where the paint goes.
    /// </summary>
    Task SetFormatBrushAsync(bool armed);

    /// <summary>
    /// Asks the preview to report the source line at the top of its viewport as it scrolls,
    /// or to stop.
    ///
    /// The outline panel is what listens, and only while it is on screen. Scrolling is
    /// continuous and the panel is usually closed, so a standing broadcast would be the
    /// chattiest thing on the bridge in exchange for nothing - the same reasoning behind
    /// <see cref="WatchDiagrams"/> being a subscription rather than a broadcast.
    ///
    /// Only the preview needs asking. In the source pane the caret answers the same question
    /// and already travels with the editor statistics.
    /// </summary>
    Task SetOutlineTrackingAsync(bool enabled);

    Task SetWordWrapAsync(bool enabled);

    /// <summary>
    /// Tells the shell whether this document's model should take typing.
    ///
    /// Per document rather than per editor: one Monaco instance serves every tab, so the shell
    /// remembers the answer against the tab and applies it again each time that tab is brought
    /// forward.
    ///
    /// This stops the keyboard, and nothing more. It is not where the promise is kept - Monaco's
    /// readOnly blocks the editor's own commands while leaving the model API that the formatter,
    /// Replace All and a reload write through untouched - so the guards that matter are in the
    /// workspace. Sending it is about not letting somebody type into a document that will throw
    /// the keystroke away.
    /// </summary>
    Task SetReadOnlyAsync(Guid documentId, bool isReadOnly);

    Task SetLineNumbersAsync(bool enabled);

    /// <summary>Render spaces and tabs in the source pane.</summary>
    Task SetShowWhitespaceAsync(bool enabled);

    /// <summary>
    /// Replaces the diagnostics shown against one document; an empty list clears them.
    ///
    /// Markers belong to a document's model rather than to the editor, so a background tab
    /// can be updated without being brought forward.
    /// </summary>
    Task SetDiagnosticsAsync(Guid documentId, IReadOnlyList<Diagnostic> diagnostics);

    /// <summary>Clears diagnostics from every open document, for when linting is switched off.</summary>
    Task ClearDiagnosticsAsync();

    /// <summary>
    /// Replaces the misspellings shown against one document; an empty list clears them.
    ///
    /// Separate from <see cref="SetDiagnosticsAsync"/> and shaped differently on purpose. Document
    /// problems are Monaco markers, which carry a hover and a place in the problem list. A
    /// misspelling is drawn as a decoration instead - a squiggle and nothing else - so what
    /// crosses the bridge is the domain type rather than a marker.
    /// </summary>
    Task SetSpellingAsync(Guid documentId, IReadOnlyList<SpellingIssue> misspellings);

    /// <summary>
    /// Replaces the dead links shown against one document; an empty list clears them.
    ///
    /// A decoration rather than a marker, for the same reasons as
    /// <see cref="SetSpellingAsync"/>: a marker's hover repeats what the squiggle already said
    /// and carries an untrue "No quick fixes available" line, while the fixes worth offering -
    /// which heading was meant, which file was meant - only make sense one link at a time and
    /// belong on the menu. The message travels with the finding and is shown on hover.
    /// </summary>
    Task SetLinkFindingsAsync(Guid documentId, IReadOnlyList<LinkFinding> findings);

    /// <summary>
    /// Clears dead links from every open document. Goes with
    /// <see cref="ClearDiagnosticsAsync"/>: one switch turns both off, because underlining
    /// problems is one feature to the person reading the screen.
    /// </summary>
    Task ClearLinkFindingsAsync();

    /// <summary>
    /// The files a relative link or image in this document could point at, for completion.
    ///
    /// Pushed rather than pulled. The page cannot read a disk, so the list has to come from
    /// here either way, and pushing keeps the completion popup instant instead of making it wait
    /// on a round trip - and avoids being the first thing on the bridge to need a reply.
    ///
    /// Paths are relative to the document's own folder and already use forward slashes.
    /// </summary>
    Task SetLinkTargetsAsync(Guid documentId, IReadOnlyList<string> paths);

    /// <summary>Clears misspellings from every open document, for when spell check is switched off.</summary>
    Task ClearSpellingAsync();

    /// <summary>Mark where a wrapped source line continues.</summary>
    Task SetWrapGlyphAsync(bool enabled);

    /// <summary>
    /// The font the source pane uses when no preference names one, as the stylesheet
    /// declares it. Null until the shell has reported ready.
    ///
    /// A stack rather than a single name - "Cascadia Code, Cascadia Mono, Consolas, ..." -
    /// because that is what the stylesheet actually says, and which of them a machine has is
    /// not knowable from here. Reported by the shell rather than restated in C#, so the
    /// stylesheet stays the one place a default font is written down.
    /// </summary>
    string? DefaultSourceFont { get; }

    /// <summary>The preview's equivalent of <see cref="DefaultSourceFont"/>.</summary>
    string? DefaultPreviewFont { get; }

    /// <summary>
    /// The single font the source pane is actually drawn in, as opposed to the stack it was
    /// asked for. Null until the shell has reported it.
    ///
    /// A stack names fonts the machine may not have, and nothing in the DOM says which one
    /// won - the shell works it out by measuring. This is what lets the preferences dialog
    /// answer "did my font take?", which it otherwise could not: a name that is not installed
    /// changes nothing on screen and looks identical to a name that is.
    /// </summary>
    string? ResolvedSourceFont { get; }

    /// <summary>The preview's equivalent of <see cref="ResolvedSourceFont"/>.</summary>
    string? ResolvedPreviewFont { get; }

    /// <summary>
    /// Raised when the shell has re-measured which fonts are in use, after a preference
    /// changed one of them.
    /// </summary>
    event EventHandler? FontsResolved;

    /// <summary>
    /// Applies the preferences the web surface owns - typography, the editor's own options
    /// and heading numbering - in one message.
    ///
    /// One method rather than one per value, unlike the toggles above. Those are each driven
    /// by a menu item that changes exactly one thing; these only ever change together, from
    /// the preferences dialog, and a dozen more one-line methods here would earn nothing.
    /// </summary>
    Task ApplyPreferencesAsync(PreviewPreferences preferences);

    Task SetSplitterPositionAsync(double position);

    /// <summary>Returns the split to an even one, and reports the new position back.</summary>
    Task ResetSplitterAsync();

    /// <summary>
    /// Opens or closes the source pane's split (View > Split Source), or with
    /// <paramref name="even"/> gives it two equal halves, opening it if it is closed. The shell
    /// decides whether it can, and says why not.
    /// </summary>
    Task SetSourceSplitAsync(bool even);

    /// <summary>Moves the keyboard to the next pane on screen, or the previous one (F6, Shift+F6).</summary>
    Task CyclePanesAsync(bool forward);

    /// <summary>
    /// Asks the shell for Go to Reference at the caret: it answers with
    /// <see cref="ReferenceLookupRequested"/>, carrying the live text.
    /// </summary>
    Task GoToReferenceAsync();

    /// <summary>
    /// Asks the shell for Go to Next Use at the caret (Shift+F12): it answers with
    /// <see cref="ReferenceLookupRequested"/>, with <see cref="ReferenceLookupEventArgs.NextUse"/> set.
    /// </summary>
    Task GoToNextUseAsync();

    /// <summary>
    /// Shows Go to Reference's answer: the caret moves there in the half it was asked from, or,
    /// with <paramref name="inOtherHalf"/> and the source split, the other half is taken there and
    /// the asking half stays put. Never opens the split. Dropped by the shell when
    /// <paramref name="version"/> is no longer the text on screen. Zero-based;
    /// <paramref name="count"/> is how many answers there are to step through.
    /// </summary>
    Task RevealReferenceAsync(Guid documentId, int version, int line, int column, int length, int index, int count, bool inOtherHalf);

    /// <summary>Jumps a pane to the start or the end of its content.</summary>
    Task ScrollToEdgeAsync(EditorPane pane, bool toEnd, bool bothPanes);

    Task ScrollToLineAsync(int line);

    /// <summary>
    /// Selects a span in the source pane and brings it into view, bringing the pane itself
    /// into view first if the window is showing only the preview.
    ///
    /// <paramref name="documentId"/> is a guard rather than an address: it is checked against
    /// the tab actually on screen and the request dropped when they differ. Find All's
    /// results are a snapshot, so a pick can arrive after the editor has moved on. Activate
    /// the tab first, then call this.
    ///
    /// <paramref name="focusEditor"/> is false while the user steps through results and true
    /// when they ask to be taken to one, which is the difference between the keyboard staying
    /// in the results list and moving to the text.
    ///
    /// Line and column are zero-based, as everywhere else inside the app.
    ///
    /// <paramref name="revealAtTop"/> lifts the line to the top of the pane instead of
    /// centering it, and the difference is what the caller is showing. A search result is read
    /// with the text around it, so it is centered and a result already on screen does not move
    /// at all. A place picked out of a report - a line an export could not carry across - is a
    /// starting point rather than a match: what the reader wants is everything below it, which
    /// is the same argument the outline makes for lifting a heading to the top.
    /// </summary>
    Task SelectRangeAsync(
        Guid documentId,
        int line,
        int column,
        int length,
        bool focusEditor,
        bool revealAtTop = false);

    /// <summary>
    /// Selects a range that may run over several lines, brings it into view and gives the source
    /// pane the keyboard. Zero-based, end exclusive, and guarded by <paramref name="documentId"/>
    /// as <see cref="SelectRangeAsync"/> is.
    /// </summary>
    Task SelectSpanAsync(Guid documentId, int line, int column, int endLine, int endColumn);

    /// <summary>Puts the keyboard in the source pane. <see cref="FocusPaneAsync"/> for Source.</summary>
    Task FocusEditorAsync();

    /// <summary>
    /// Puts the keyboard in one of the two panes.
    ///
    /// Used to hand focus back after it has been taken by the chrome — a tab, the document
    /// list, a toolbar button — where the pane to return it to is whichever one had it, not
    /// necessarily the editor. The shell decides what to do when that pane is not on screen:
    /// it knows the view mode, and a hidden pane cannot hold the keyboard.
    /// </summary>
    /// <param name="pane">The pane to put the keyboard in.</param>
    /// <param name="keepPreviewSelection">
    /// Puts it in the preview instead when text is selected there and both panes are showing. The
    /// page has one selection, and the editor would take it along with the keyboard.
    /// </param>
    Task FocusPaneAsync(EditorPane pane, bool keepPreviewSelection = false);

    // -------------------------------------------------------------------- edit

    /// <summary>
    /// Runs a named editing command in the source pane, such as find or undo. The names are
    /// the vocabulary of the Edit menu; the host maps them onto the editor's own actions.
    /// </summary>
    Task RunEditorCommandAsync(string command);

    /// <summary>
    /// Asks the editor for its current selection so the host can place it on the system
    /// clipboard, optionally deleting it afterwards for a cut. The text comes back through
    /// <see cref="SelectionCopied"/>.
    ///
    /// Clipboard work is done host-side because a browser only permits copy and paste
    /// during a trusted user gesture, and a click on a native menu is not one.
    /// </summary>
    Task RequestSelectionForClipboardAsync(bool cut);

    /// <summary>
    /// The preview pane's equivalent: asks for whatever text is selected in the rendered
    /// document, which also comes back through <see cref="SelectionCopied"/>. Separate from
    /// the editor's because the two panes hold separate selections, and copying from the
    /// preview must not drag the source pane into view the way an editor command does.
    /// </summary>
    Task RequestPreviewSelectionForClipboardAsync();

    /// <summary>Selects the whole rendered document in the preview pane.</summary>
    Task SelectAllInPreviewAsync();

    /// <summary>
    /// Inserts text at the caret, replacing any selection. Dropped when
    /// <paramref name="documentId"/> is no longer the document in the editor, as
    /// <see cref="ApplyEditsAsync"/> is.
    /// </summary>
    Task InsertTextAsync(string text, Guid documentId);

    /// <summary>
    /// Inserts text where a drag was dropped, at a point in the web view in device-independent
    /// pixels: the folder panel's image link (WP-8). The web view does not take a drag that
    /// starts inside the app, so the window takes the drop and the source pane is asked what
    /// line and column lie under the point. A point outside the source pane inserts nothing,
    /// so a drop on the preview does nothing, as the preview never changes the source.
    /// </summary>
    Task InsertTextAtPointAsync(string text, double x, double y);

    /// <summary>
    /// Inserts a reference to a heading in the source pane.
    ///
    /// With nothing selected, <paramref name="link"/> goes in at the caret. With a selection,
    /// the selected text stays and becomes the link's text, pointing at <paramref name="slug"/>
    /// - so the editor decides which, at the moment of the edit, rather than the host deciding
    /// from a selection it last heard about at the right-click.
    ///
    /// Dropped when <paramref name="documentId"/>, the document whose headings were offered, is no
    /// longer the one in the editor.
    /// </summary>
    Task InsertReferenceAsync(string link, string slug, Guid documentId);

    /// <summary>
    /// Asks the source pane where its caret is and whether anything is selected, for Insert >
    /// Reference to Heading. The answer comes back through <see cref="ReferenceRequested"/>:
    /// only the shell knows where the caret is on screen.
    /// </summary>
    Task RequestReferenceAsync();

    /// <summary>
    /// Asks the source pane where its caret is, for Copy Table As's list. The answer comes back
    /// through <see cref="TableCopyRequested"/>.
    /// </summary>
    Task RequestTableCopyAsync();

    // ------------------------------------------------------------------ copying

    /// <summary>
    /// The preview's markup exactly as rendered, with mermaid diagrams as inline SVG, math
    /// laid out by KaTeX and code already highlighted, or empty when the shell did not hand it
    /// over. For Copy as SVG, which finds the diagrams in it.
    ///
    /// Exports do not ask here. Everything an export needs of a renderer is on
    /// <see cref="Rendering.IDocumentRenderer"/>, which the preview also implements, so the app
    /// and marqora-cli export through the same calls (CLI-ARC-04).
    /// </summary>
    Task<string> GetRenderedHtmlAsync();

    // ------------------------------------------------------------------ review

    /// <summary>
    /// A document's comments, the whole list every time, or <paramref name="active"/> false to
    /// take them all away. The shell draws them whenever the document is on screen and its
    /// render has settled, and redraws them after every render.
    /// </summary>
    Task SetReviewAsync(Guid documentId, bool active, IReadOnlyList<ReviewMark> comments);

    /// <summary>Scrolls a comment into view in the preview and flashes it.</summary>
    Task RevealCommentAsync(Guid documentId, Guid commentId);

    /// <summary>
    /// Pictures a document with no folder is to be shown with - a review resumed from its page,
    /// whose images are the ones that page carried - keyed by
    /// <see cref="ReviewAssets.NormalizeKey"/>. Null takes them away.
    /// </summary>
    void SetDocumentAssets(Guid documentId, IReadOnlyDictionary<string, ReviewAsset>? assets);

    /// <summary>Lights a comment in the preview while the pointer is over its card, or none (null).</summary>
    Task HoverCommentAsync(Guid documentId, Guid? commentId);

    /// <summary>
    /// Asks the shell to read the preview's selection as a comment, answered by
    /// <see cref="CommentRequested"/>. For Ctrl+Shift+M pressed while the window, rather than
    /// the page, has the keyboard.
    /// </summary>
    /// <param name="quiet">
    /// Say nothing when there is no selection to comment on, rather than answering with a
    /// problem. For Start Commenting, which takes a selection if the reader had one and is not
    /// asking for one if they did not.
    /// </param>
    Task CaptureCommentAsync(bool quiet = false);

    /// <summary>
    /// Asks the shell to start a comment on the whole of the diagram at
    /// <paramref name="diagramIndex"/> (its <see cref="DiagramHit.Index"/>), answered by
    /// <see cref="CommentRequested"/> like a selection. For the diagram menu's Comment on Diagram.
    /// </summary>
    Task CommentOnDiagramAsync(int diagramIndex);

    /// <summary>
    /// The preview as the reviewer sees it, made into a review page's body: each comment's
    /// number a link to its note, each note placed in the margin, drafts left out. Empty when
    /// the document is not the one on screen or the shell did not answer, which the caller must
    /// treat as a failure rather than write out. It also says which comments it placed: that is
    /// the page itself answering, firmer than the last report the preview made.
    /// </summary>
    Task<ReviewPageBody> GetReviewHtmlAsync(Guid documentId, IReadOnlyList<ReviewNote> notes);

    /// <summary>
    /// One rendered diagram as PNG bytes, or null when it could not be produced.
    ///
    /// Rasterized in the shell, by the same code the pop-out window uses for its own copy, so
    /// a diagram copied from the page and the same one copied from its window are one picture.
    ///
    /// Always the diagram's light drawing, whatever the app is showing: dark mode is a screen
    /// setting, and the picture is leaving for somebody's white page. See diagram-output.js.
    ///
    /// <paramref name="forCopy"/> is Copy as PNG asking, which gets a transparent margin around
    /// the drawing so its outermost shapes do not touch the picture's edge. Rich-text copy
    /// passes false and gets the tight crop, as an export does through
    /// <see cref="Rendering.IDocumentRenderer.DiagramPngAsync"/>: their document already sets a
    /// picture apart from its text.
    /// </summary>
    Task<byte[]?> RequestDiagramPngAsync(string hash, bool forCopy);

    /// <summary>
    /// One rendered diagram as SVG markup, light like <see cref="RequestDiagramPngAsync"/>,
    /// or null when it could not be produced.
    /// </summary>
    Task<string?> RequestDiagramSvgAsync(string hash);

    /// <summary>
    /// The preview's markup for whatever is selected there, or for the whole document when
    /// nothing is, together with the plain text of that same range.
    ///
    /// Rich-text copy uses this rather than <see cref="GetRenderedHtmlAsync"/> so that
    /// selecting part of the preview and copying gives that part, the way copying anything
    /// else does.
    /// </summary>
    Task<PreviewSelection?> GetPreviewHtmlAsync();

    /// <summary>
    /// The lines the user has selected in the editor, or null when nothing is selected.
    /// Zero-based and inclusive.
    /// </summary>
    Task<LineRange?> GetSelectionRangeAsync();

    // ----------------------------------------------------------------- authoring

    /// <summary>
    /// The selection with column precision, together with the text of the lines
    /// <paramref name="scope"/> asks for. Null when there is no editor to ask.
    ///
    /// The lines come back with the selection rather than being read from the workspace,
    /// which trails the editor by a debounce interval: typing a word and immediately
    /// pressing Ctrl+B would otherwise act on text that is a keystroke out of date.
    /// </summary>
    Task<EditContext?> GetEditContextAsync(EditContextScope scope = EditContextScope.Selection);

    /// <summary>
    /// Applies a batch of edits as one undoable step and leaves the caret where the
    /// command asked for it.
    ///
    /// Every edit is addressed against the document as <see cref="GetEditContextAsync"/>
    /// reported it, so they are applied together rather than in sequence — and for the same
    /// reason the whole batch is dropped if the document has changed since. Nothing here can
    /// stop a keystroke landing between reading the selection and applying the result; what it
    /// can do is refuse to write at offsets that have stopped meaning anything.
    ///
    /// Dropped too when <paramref name="documentId"/> is no longer the document in the editor.
    /// Required rather than optional: an edit that does not say whose it is would land in
    /// whichever tab happens to be in front when it arrives.
    ///
    /// True when the editor took the batch, false when it dropped it, so a command does not
    /// report a change that never happened. True as well when the editor did not answer in
    /// time, which says only that nothing is known.
    /// </summary>
    Task<bool> ApplyEditsAsync(EditResult result, Guid documentId, int version = 0);

    /// <summary>
    /// Replaces a document's text as a single undoable edit, rather than resetting the model.
    ///
    /// The formatter uses this so that Ctrl+Z takes a whole reformat back in one step, which
    /// is the first thing anyone reaches for when a formatter surprises them.
    /// </summary>
    Task ReplaceTextAsync(Guid documentId, string text, RenderedMarkdown rendered);

    /// <summary>
    /// Puts a document's bookmarks on these lines: found again on
    /// opening, relocated after a replacement, or put back by Undo Clear. The shell reports the
    /// result straight back through <see cref="BookmarksChanged"/>.
    /// </summary>
    /// <param name="generation">
    /// The generation of the <see cref="BookmarksDisplaced"/> this answers, or null when the host
    /// places them on its own account. An answer overtaken by a later replacement is dropped.
    /// </param>
    Task SetBookmarksAsync(Guid documentId, IReadOnlyList<Bookmark> marks, int? generation = null);

    /// <summary>Takes every bookmark off an open document, for a clear made in the host.</summary>
    Task ClearBookmarksAsync(Guid documentId);

    /// <summary>
    /// Takes one bookmark off an open document, by id: the Bookmarks window's Delete. The shell
    /// removes it where it is now and reports at once, as a toggle does.
    /// </summary>
    Task RemoveBookmarkAsync(Guid documentId, string id);

    /// <summary>Toggles the bookmark on the caret's line of the document in front.</summary>
    Task ToggleBookmarkAsync();

    /// <summary>
    /// Goes to the next or previous bookmark of the document in front, wrapping; or, with
    /// <paramref name="crossFiles"/>, raises <see cref="BookmarkBoundaryReached"/> instead of wrapping.
    /// </summary>
    Task GotoBookmarkAsync(bool forward, bool crossFiles);

    /// <summary>Goes to one bookmark of the document in front, by id: where it is now, not where it was stored.</summary>
    Task RevealBookmarkAsync(Guid documentId, string id);

    /// <summary>Goes to the first or last bookmark of the document in front, after moving between files brought it forward.</summary>
    Task RevealBookmarkEndAsync(Guid documentId, bool first);

    /// <summary>
    /// Prints the active document, for a paper copy rather than a file.
    ///
    /// Through the paged engine, so a printout and a PDF of the same document are one layout,
    /// unless the paged engine fails before sending anything, when the preview is printed as it
    /// stands. A failure after pages may
    /// have reached the printer throws rather than falling back, which would print twice.
    /// Answers which engine printed.
    ///
    /// The printer is already chosen: the caller shows the Windows print dialog and passes
    /// the answer in. That is what makes this a settings-driven print rather than one of the
    /// WebView's own dialogs, and so the only route on which the browser's header and footer
    /// can be switched off.
    /// </summary>
    /// <param name="title">The name the print queue lists the job under, chosen as for a PDF.</param>
    /// <param name="furniture">The cover, contents and header and footer, resolved for this document.</param>
    Task<PrintEngine> PrintAsync(PrintJob job, string title, PaperFurniture furniture);
}

/// <summary>An inclusive, zero-based range of editor lines.</summary>
public readonly record struct LineRange(int Start, int End);

/// <summary>
/// A slice of the rendered preview in both flavours the clipboard wants.
/// <see cref="Text"/> is empty when the whole document was taken rather than a selection.
/// </summary>
public sealed record PreviewSelection(string Html, string Text);
