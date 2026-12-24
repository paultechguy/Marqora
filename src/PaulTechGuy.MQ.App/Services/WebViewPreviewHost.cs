// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Abstractions.Rendering;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Exporting;
using PaulTechGuy.MQ.Themes;
using PaulTechGuy.MQ.WebRender;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Bridges the view model to the WebView-hosted editor and preview.
///
/// Both panes live in one page so scroll synchronization is a local calculation rather than
/// a round trip through the host. This class therefore does no layout work: it forwards
/// state in, translates messages out, and keeps the two sides from talking past each other
/// before the page is ready.
/// </summary>
public sealed class WebViewPreviewHost : IPreviewHost, IDocumentRenderer, IDisposable
{

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Panel _surface;
    private readonly Func<WebView2> _createWebView;
    private readonly IWebAssetProvider _assets;
    private readonly ThemeLibrary _colorThemes;

    /// <summary>
    /// The color theme in force, which the page is told again whenever it reports ready - so a
    /// page rebuilt after a crash comes back in the theme the user chose rather than in Default.
    /// </summary>
    private string _colorThemeId = ThemeCatalog.DefaultId;

    /// <summary>The color theme exports are drawn in, resent on every ready for the same reason.</summary>
    private string _exportColorThemeId = ThemeCatalog.DefaultId;
    private readonly ILogger<WebViewPreviewHost> _logger;

    /// <summary>
    /// Messages raised before the page finished loading. Without this, opening a file from
    /// the command line races the shell and the document silently never appears.
    /// </summary>
    private readonly List<string> _pending = [];

    /// <summary>The picture files the preview has shown, watched so a saved change shows there too.</summary>
    private readonly PreviewPictureWatch _pictureWatch;

    /// <summary>
    /// Pictures whose file changed while the app was open, by full path, with how many times.
    /// The page has been sent each one's new bytes; see <see cref="OnPictureChangedAsync"/>.
    /// </summary>
    private readonly Dictionary<string, int> _changedPictures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The control currently sitting in <see cref="_surface"/>.
    ///
    /// Not readonly, and this is the whole reason the host owns the control rather than
    /// being handed one: a browser process that exits takes its control down with it, and
    /// the way back is a different object in the same place.
    /// </summary>
    private WebView2 _webView;

    private string? _documentDirectory;

    /// <summary>The tab the preview is showing, so a request can be answered for the right document.</summary>
    private Guid? _activeDocumentId;

    /// <summary>
    /// Pictures for documents that have no folder: a review resumed from its page. Keyed by
    /// document, and each by <see cref="ReviewAssets.NormalizeKey"/>. Touched only on the UI
    /// thread, which is where WebView2 raises its resource requests.
    /// </summary>
    private readonly Dictionary<Guid, IReadOnlyDictionary<string, ReviewAsset>> _documentAssets = [];

    /// <summary>
    /// The effective theme, as last known here.
    ///
    /// Kept so it can be written into the shell's URL before the page loads. The shell used
    /// to come up dark whatever the setting said and wait to be told otherwise, and being
    /// told is the far end of a Monaco load: under a light theme the boot screen, both panes
    /// and every restored document painted dark first and then repainted. See
    /// <see cref="AttachAsync"/> for the seed and shell.html for the end that reads it.
    ///
    /// Updated by <see cref="SetThemeAsync"/> as well as set at start-up, because a WebView
    /// rebuilt after a crash navigates again and has to come back the color the window is
    /// now rather than the color it was when the app started.
    /// </summary>
    private AppTheme _theme = AppTheme.Light;

    /// <summary>
    /// Where WebView2's own crash handler writes its minidumps, read while the environment
    /// is alive because by the time a process has failed there is nothing left to ask.
    ///
    /// Only ever logged. It is the one thread from a failure back to why it happened: the
    /// dump has the native stack, which is the only stack there is when the process that
    /// died was not this one.
    /// </summary>
    private string? _failureReportFolder;

    private bool _disposed;

    /// <param name="surface">
    /// The panel the WebView sits in. Its children belong to this class; nothing else
    /// should add to it.
    /// </param>
    /// <param name="createWebView">
    /// Supplies a control ready to be attached. The window makes them rather than the host,
    /// because a new one has to be given the background color of the current theme and the
    /// theme is the window's business.
    /// </param>
    /// <param name="colorThemes">
    /// Every color theme, which the page is given in full each time it reports ready.
    /// </param>
    public WebViewPreviewHost(
        Panel surface,
        Func<WebView2> createWebView,
        IWebAssetProvider assets,
        ThemeLibrary colorThemes,
        ILogger<WebViewPreviewHost> logger)
    {
        _surface = surface;
        _createWebView = createWebView;
        _assets = assets;
        _colorThemes = colorThemes;
        _logger = logger;

        _pictureWatch = new PreviewPictureWatch(logger);
        _pictureWatch.PictureChanged += OnPictureFileChanged;

        _webView = createWebView();
        _surface.Children.Add(_webView);

        // The control is replaced on recovery, so the transport reads the current one each time,
        // and none once the page has been given up on (see BeginRecovery).
        _bridge = new ShellBridge(new CoreWebView2Transport(() => _abandoned ? null : _webView.CoreWebView2));
    }

    /// <summary>
    /// The export-shaped requests - rendered and finished markup, print markup, diagram and math
    /// pictures - which the headless host makes of the same shell the same way (CLI-ARC-05).
    /// </summary>
    private readonly ShellBridge _bridge;

    public bool IsReady { get; private set; }

    public int PageGeneration { get; private set; }

    public string? DefaultSourceFont { get; private set; }

    public string? DefaultPreviewFont { get; private set; }

    public string? ResolvedSourceFont { get; private set; }

    public string? ResolvedPreviewFont { get; private set; }

    public event EventHandler? Ready;

    /// <summary>The first document is on screen, painted; raised once per shell. See app.js, announceFirstDocumentShown.</summary>
    public event EventHandler? FirstDocumentShown;

    public event EventHandler? FontsResolved;

    public event EventHandler<EditorTextChangedEventArgs>? EditorTextChanged;

    public event EventHandler<Uri>? ExternalLinkActivated;

    public event EventHandler<LocalLinkActivatedEventArgs>? LocalLinkActivated;

    public event EventHandler<ZoomChangedEventArgs>? ZoomChanged;

    public event EventHandler<double>? SplitterMoved;

    public event EventHandler<string>? CommandInvoked;

    public event EventHandler<string>? SelectionCopied;

    public event EventHandler<PaneContextMenuEventArgs>? ContextMenuRequested;

    public event EventHandler<ReferenceRequestedEventArgs>? ReferenceRequested;

    public event EventHandler<TableCopyRequestedEventArgs>? TableCopyRequested;

    /// <summary>
    /// Ctrl+V arrived with an image on the clipboard and the shell stood down for it.
    ///
    /// Carries nothing. The bytes are read from the Windows clipboard on the host side, where
    /// the original file and the raw PNG flavor are both reachable and where a multi-megabyte
    /// screenshot does not have to be base64-encoded across the bridge to be seen.
    /// </summary>
    public event EventHandler? ImagePasteRequested;

    public event EventHandler<DiagramActivatedEventArgs>? DiagramActivated;

    public event EventHandler<ImageActivatedEventArgs>? ImageActivated;

    public event EventHandler<CommentRequestedEventArgs>? CommentRequested;

    public event EventHandler<CommentActivatedEventArgs>? CommentActivated;

    public event EventHandler<CommentActivatedEventArgs>? CommentEditRequested;

    public event EventHandler<CommentHoveredEventArgs>? CommentHovered;

    public event EventHandler<CommentsPlacedEventArgs>? CommentsPlaced;

    public event EventHandler<BookmarksReportedEventArgs>? BookmarksChanged;

    public event EventHandler<BookmarksDisplacedEventArgs>? BookmarksDisplaced;

    public event EventHandler<BookmarkStatusEventArgs>? BookmarkStatusReported;

    public event EventHandler<BookmarkBoundaryEventArgs>? BookmarkBoundaryReached;

    public event EventHandler<BookmarkArrivedEventArgs>? BookmarkArrived;

    public event EventHandler<DiagramUpdatedEventArgs>? DiagramUpdated;

    public event EventHandler<SourceSplitChangedEventArgs>? SourceSplitChanged;

    public event EventHandler<ReferenceLookupEventArgs>? ReferenceLookupRequested;

    public event EventHandler<Guid>? DiagramRemoved;

    public event EventHandler<DiagramInvalidEventArgs>? DiagramInvalid;

    /// <summary>
    /// What the caret is sitting in, for the formatting toolbar. Null when the selection
    /// was too large to report on.
    /// </summary>
    public event EventHandler<EditContext?>? CaretStateChanged;

    /// <summary>
    /// Whether undo and redo have anything to act on. Rides the same message as
    /// <see cref="CaretStateChanged"/> - the two go stale at exactly the same moments -
    /// but stays a separate event so the undo stack does not have to be smuggled into
    /// <see cref="EditContext"/>, which the editing rules require to describe nothing but
    /// text and a selection.
    /// </summary>
    public event EventHandler<HistoryState>? HistoryStateChanged;

    /// <summary>Editor statistics for the status bar: cursor position and counts.</summary>
    public event EventHandler<EditorStats>? StatsChanged;

    /// <summary>Which pane the user last interacted with, so zoom commands have a target.</summary>
    public event EventHandler<EditorPane>? PaneFocused;

    /// <summary>
    /// The zero-based source line now at the top of the preview, for the outline panel to
    /// highlight against.
    ///
    /// Silent unless <see cref="SetOutlineTrackingAsync"/> has asked for it. The source
    /// pane needs no equivalent: the caret answers the same question there and already
    /// travels with <see cref="StatsChanged"/>.
    /// </summary>
    public event EventHandler<int>? ViewportLineChanged;

    // ------------------------------------------------------------------ startup

    /// <param name="initialTheme">
    /// What the window has already resolved the theme to. Passed in rather than pushed as a
    /// message because a message cannot arrive before the page paints and this has to: see
    /// <see cref="_theme"/>.
    /// </param>
    public async Task InitializeAsync(AppTheme initialTheme)
    {
        _theme = initialTheme;

        if (!_assets.IsAvailable)
        {
            _logger.LogError(
                "Refusing to start the preview: missing web assets {Missing}.",
                string.Join(", ", _assets.MissingAssets));
            return;
        }

        await AttachAsync();
    }

    /// <summary>
    /// What the startup failure says: about the other copy when one is running, and about a
    /// left-over browser process otherwise. <paramref name="otherCopy"/> is its program's path,
    /// empty when Windows would not say, and null when there is no other copy.
    /// </summary>
    private static string BrowserDidNotStart(string? otherCopy)
    {
        const string blank = "The preview's browser did not start, so the editor and preview will stay blank. ";

        return otherCopy switch
        {
            null => blank
                + "A Marqora browser process left over from an earlier session may still be "
                + "running: close Marqora, end any msedgewebview2.exe processes left behind (or "
                + "sign out and back in), and start Marqora again.",
            "" => blank
                + "Another copy of Marqora is already running and is using the preview's browser "
                + "data. Close both copies, then start the one you want.",
            _ => blank
                + $"Another copy of Marqora is already running ({otherCopy}) and is using the "
                + "preview's browser data. Close both copies, then start the one you want.",
        };
    }

    /// <summary>
    /// The program path of another running Marqora, empty when Windows will not say whose it
    /// is, or null when this is the only one.
    /// </summary>
    private static string? OtherCopyRunning()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        string? found = null;

        foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
            {
                if (found is not null || process.Id == self.Id)
                {
                    continue;
                }

                try
                {
                    found = process.MainModule?.FileName ?? string.Empty;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    found = string.Empty;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Brings the current control up: creates its core, applies the settings, subscribes to
    /// it and points it at the shell.
    ///
    /// Split out of <see cref="InitializeAsync"/> because it runs again every time a crashed
    /// WebView is replaced, while the missing-assets check above belongs to startup alone.
    /// </summary>
    private async Task AttachAsync()
    {
        await _webView.EnsureCoreWebView2Async();

        // Null rather than an exception when the browser could not be started. Seen two ways,
        // both holding the WebView2 data folder this copy needs: a browser process left over
        // from an earlier session (a print stuck inside Chromium outlived the app), and another
        // copy of Marqora running from somewhere else - an installed one beside a development
        // build, which share the folder. Said in words the dialog can show, where the null went
        // on to fail as "Object reference not set", and naming the other copy when there is
        // one, since ending browser processes is no help while it runs.
        CoreWebView2 core = _webView.CoreWebView2
            ?? throw new InvalidOperationException(BrowserDidNotStart(OtherCopyRunning()));

        // Chromium's own context menu is off. It offered browser commands the document has
        // no use for - Back, Reload, Save as, Inspect - and it was drawn by Edge, so it
        // followed Edge's dark mode rather than Marqora's theme and came up dark in a light
        // window. Both panes now report the right-click across the bridge and the host puts
        // a WinUI flyout up instead, styled from Themes/Menus.xaml along with every other
        // menu in the app. Turning the menu off does not stop the page seeing the click:
        // the setting suppresses the menu, not the DOM event.
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        // Zoom is driven through the bridge so both panes and the toolbar agree.
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;

#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = false;
#endif

        // Note on drag and drop: WinUI's WebView2 in Windows App SDK 2.2 does not expose
        // AllowExternalDrop, so the browser keeps ownership of drops landing on the page.
        // That is handled rather than fought: Chromium responds to a dropped file by
        // navigating to its file:// URL, NavigationStarting below cancels that navigation
        // and hands the path to the host, which opens it as a document. Drops on the window
        // chrome take the ordinary WinUI path. Both routes end up opening the file.

        core.SetVirtualHostNameToFolderMapping(
            _assets.VirtualHostName,
            _assets.RootDirectory,
            CoreWebView2HostResourceAccessKind.Allow);

        // Relative images and media in a document are served from its folder; see
        // SetDocumentLocation for why this is a handler rather than a folder mapping.
        core.AddWebResourceRequestedFilter($"{DocumentBaseUrl}*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;

        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ProcessFailed += OnProcessFailed;

        try
        {
            _failureReportFolder = core.Environment.FailureReportFolderPath;
        }
        catch (Exception ex)
        {
            // Diagnostics about diagnostics. Not being able to name the dump folder is no
            // reason to hold up a preview that is otherwise coming up fine.
            _logger.LogDebug(ex, "Could not read the WebView failure report folder.");
        }

        Uri shell = ShellUriForTheme(_theme);

        _logger.LogInformation("Navigating the preview shell to {Uri}.", shell);
        _webView.Source = shell;
    }

    /// <summary>
    /// The shell's address with the theme written into its fragment.
    ///
    /// A fragment rather than a query string: it is not part of the request, so the virtual
    /// host still resolves shell.html as a plain file, and the guard in
    /// <see cref="OnNavigationStarting"/> matches on the part in front of it either way.
    ///
    /// The page reads it in the head, before the body is parsed, and is already the right
    /// color by its first paint. The setTheme message that follows once the shell reports
    /// ready then changes nothing, which is the point - it is still sent, because it also
    /// carries the match colors and because the theme can change later.
    ///
    /// The accent rides along for the same reason. app.css names no teal - it is chosen in
    /// <see cref="AccentColors"/>, because WinUI paints the same color - so a page that has
    /// not been told yet has no accent at all, and the first thing drawn with it is the pulse
    /// on the boot splash. Without this it would be an invisible square until the message
    /// landed, which is exactly the flash the theme was moved into the address to stop.
    ///
    /// Bare hex, no '#': it would otherwise have to be escaped as %23 in a fragment, and a
    /// color that has to be encoded on the way out and decoded on the way in is a color with
    /// two more places to go wrong. The page puts the '#' back.
    /// </summary>
    private Uri ShellUriForTheme(AppTheme theme) =>
        new($"{_assets.ShellUri}"
            + $"#theme={(theme == AppTheme.Dark ? "dark" : "light")}"
            + $"&accent={AccentColors.HexFor(theme).TrimStart('#')}"
            + $"&accentPrint={AccentColors.LightHex.TrimStart('#')}");

    /// <summary>
    /// Records the open document's folder so relative images and links in the markdown
    /// resolve against it, the way they would in any other viewer. The requests for
    /// marqora.document are answered in <see cref="OnWebResourceRequested"/>, against whatever
    /// folder is current at the time of each request; <see cref="DocumentFiles"/> says why.
    /// </summary>
    private void SetDocumentLocation(string? documentPath)
    {
        string? directory = DocumentFiles.FolderOf(documentPath);

        if (!string.Equals(directory, _documentDirectory, StringComparison.OrdinalIgnoreCase))
        {
            _documentDirectory = directory;
            _logger.LogDebug("Document folder for relative assets is now {Directory}.", directory ?? "(none)");
        }
    }

    /// <summary>
    /// Serves a file from the current document's folder in answer to a request for
    /// https://marqora.document/..., or a resumed review's own picture for a tab with no folder.
    /// </summary>
    private void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (ResolveDocumentAsset(e.Request.Uri) is { } asset)
        {
            // The type is the one the bytes were recognized as when the page was read, never the
            // one the page claimed - see ReviewAssets.
            e.Response = sender.Environment.CreateWebResourceResponse(
                new MemoryStream(asset.Bytes, writable: false).AsRandomAccessStream(),
                200,
                "OK",
                $"Content-Type: {asset.MediaType}{DocumentFiles.NoStore}");
            return;
        }

        if (DocumentFiles.Resolve(_documentDirectory, e.Request.Uri, _logger) is { } served)
        {
            _pictureWatch.Track(served);
        }

        DocumentFiles.Serve(sender, e, _documentDirectory, _logger);
    }

    /// <summary>
    /// The picture a marqora.document URL names, for a tab with no folder that was handed its
    /// pictures - a review resumed from its page. Null for every tab that has a folder, so a
    /// document on disk is always shown what is on disk.
    /// </summary>
    private ReviewAsset? ResolveDocumentAsset(string url)
    {
        if (_documentDirectory is not null
            || _activeDocumentId is not { } id
            || !_documentAssets.TryGetValue(id, out IReadOnlyDictionary<string, ReviewAsset>? assets)
            || !url.StartsWith(DocumentBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return ReviewAssets.NormalizeKey(url[DocumentBaseUrl.Length..]) is { } key
            && assets.TryGetValue(key, out ReviewAsset? asset)
                ? asset
                : null;
    }

    public void SetDocumentAssets(Guid documentId, IReadOnlyDictionary<string, ReviewAsset>? assets)
    {
        if (assets is null || assets.Count == 0)
        {
            _documentAssets.Remove(documentId);
        }
        else
        {
            _documentAssets[documentId] = assets;
        }
    }

    public static string DocumentBaseUrl => DocumentFiles.BaseUrl;

    // ------------------------------------------------------------------ outbound

    public Task OpenTabAsync(Guid documentId, string sourceText, RenderedMarkdown rendered) =>
        SendAsync("openTab", new { id = documentId, text = sourceText, html = rendered.Html });

    public Task ActivateTabAsync(Guid documentId, string? documentPath)
    {
        // The folder mapping has to move before the preview is drawn, or the incoming tab's
        // relative images would resolve against the outgoing tab's folder.
        SetDocumentLocation(documentPath);
        _activeDocumentId = documentId;

        // The path is for the printed page header, which names the file the output came from.
        _ = SendAsync(
            "activateTab",
            new { id = documentId, documentBaseUrl = DocumentBaseUrl, documentPath = documentPath ?? string.Empty });

        // After the tab, which forgets the last folder's list: the same name can be another file here.
        return SendChangedPicturesAsync();
    }

    // ------------------------------------------------------------------ pictures changed on disk

    /// <summary>The largest picture whose new bytes are sent to the page; a bigger one keeps its old drawing.</summary>
    private const long MaximumChangedPictureBytes = 32L * 1024 * 1024;

    // The watch reports on a pool thread; the page is spoken to from this one.
    private void OnPictureFileChanged(object? sender, string path) =>
        _surface.DispatcherQueue.TryEnqueue(() => _ = OnPictureChangedAsync(path));

    /// <summary>
    /// Sends a changed picture's new bytes to the page, which draws them over the old picture.
    ///
    /// Drawing the preview again is not enough, and that is why the bytes travel. The page is
    /// one document for the whole session, and Chromium keeps every picture a document has
    /// loaded for as long as the document lives - an img asking for the same address again is
    /// handed the copy it already has, whatever the response said about caching. Changing the
    /// address would fetch it, but the address is what exports, Copy as Rich Text, the image
    /// window and Copy Image Address all read, and each of them reads the file itself and so
    /// already sees the new picture. So the address stays as it is and only the screen is
    /// corrected, from a style rule outside the document that nothing copies (app.js,
    /// applyChangedPictures).
    /// </summary>
    private async Task OnPictureChangedAsync(string path)
    {
        if (_disposed)
        {
            return;
        }

        byte[]? bytes = await ReadChangedPictureAsync(path).ConfigureAwait(true);

        if (bytes is null || _disposed)
        {
            return;
        }

        _changedPictures[path] = _changedPictures.TryGetValue(path, out int count) ? count + 1 : 1;

        _logger.LogInformation("{Picture} changed on disk; the preview will show the new one.", Path.GetFileName(path));

        await SendAsync(
            "pictureChanged",
            new { key = path.ToLowerInvariant(), type = DocumentFiles.ContentTypeFor(path), data = Convert.ToBase64String(bytes) })
            .ConfigureAwait(true);

        await SendChangedPicturesAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// The new bytes, allowing for a program still holding the file a moment after it last
    /// wrote. Null when it cannot be read, is gone, or is too large to send.
    /// </summary>
    private async Task<byte[]?> ReadChangedPictureAsync(string path)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var file = new FileInfo(path);

                if (!file.Exists)
                {
                    return null;
                }

                if (file.Length > MaximumChangedPictureBytes)
                {
                    _logger.LogInformation("{Picture} changed but is too large to redraw in the preview.", file.Name);
                    return null;
                }

                return await File.ReadAllBytesAsync(path).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "{Picture} could not be read yet (attempt {Attempt}).", Path.GetFileName(path), attempt + 1);
                await Task.Delay(250).ConfigureAwait(true);
            }
        }

        return null;
    }

    /// <summary>
    /// Tells the page which of the active document's pictures have changed, by their path from
    /// its folder. Sent again on every tab switch, because the same path names a different file
    /// in another document's folder.
    /// </summary>
    private Task SendChangedPicturesAsync()
    {
        string? folder = _documentDirectory;
        var entries = new List<object>();

        if (folder is not null)
        {
            string root = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;

            foreach (string path in _changedPictures.Keys)
            {
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    entries.Add(new
                    {
                        rel = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/'),
                        key = path.ToLowerInvariant(),
                    });
                }
            }
        }

        return SendAsync("changedPictures", new { entries });
    }

    public Task CloseTabAsync(Guid documentId)
    {
        _documentAssets.Remove(documentId);

        return SendAsync("closeTab", new { id = documentId });
    }

    public Task UpdatePreviewAsync(Guid documentId, RenderedMarkdown rendered) =>
        SendAsync("updatePreview", new { id = documentId, html = rendered.Html });

    public Task SetTabTextAsync(Guid documentId, string sourceText, RenderedMarkdown rendered) =>
        SendAsync("setTabText", new { id = documentId, text = sourceText, html = rendered.Html });

    public Task ClearAsync()
    {
        SetDocumentLocation(null);
        _activeDocumentId = null;
        return SendAsync("clearSurface", new { });
    }

    public Task SetViewModeAsync(ViewMode mode) =>
        SendAsync("setViewMode", new { mode = mode.ToString() });

    /// <summary>
    /// The theme, and with it the colors both sides of the app draw with.
    ///
    /// They ride along here rather than being written into app.css because WinUI paints the
    /// same colors with brushes of its own, and a color written down twice is a color that
    /// will one day disagree with itself. <see cref="MatchColors"/> and
    /// <see cref="AccentColors"/> are where they are chosen; the shell puts them into
    /// --mq-selection, --mq-selection-text and --mq-accent-screen as they arrive, so Monaco
    /// and the stylesheet both read one value.
    ///
    /// The accent goes over twice. --mq-accent-screen is the shade for the theme on screen,
    /// and --mq-accent-print is always the light one: a printed page and an exported PDF are
    /// white whatever the window is wearing, and the dark teal is chosen to sit on a dark
    /// surface, not on paper. app.css maps the two.
    /// </summary>
    public Task SetExportColorThemeAsync(string themeId)
    {
        _exportColorThemeId = _colorThemes.Current.Find(themeId).Id;

        return SendAsync("setExportColorTheme", new { id = _exportColorThemeId });
    }

    public Task SetColorThemeAsync(string themeId, bool preview = false)
    {
        string id = _colorThemes.Current.Find(themeId).Id;

        // A preview is the gallery's hover; the theme a rebuilt page returns to is the chosen one.
        if (!preview)
        {
            _colorThemeId = id;
        }

        return SendAsync("setColorTheme", new { id, preview });
    }

    public Task ReloadColorThemesAsync(string themeId, string exportThemeId)
    {
        _colorThemeId = _colorThemes.Current.Find(themeId).Id;
        _exportColorThemeId = _colorThemes.Current.Find(exportThemeId).Id;

        // Before the page is up there is nothing to send: OnShellReady gives it the themes there
        // are by then.
        return IsReady
            ? SendAsync("setColorThemes", ColorThemePayloads.Catalog(_colorThemes.Current, _colorThemeId, _exportColorThemeId))
            : Task.CompletedTask;
    }

    public Task SetThemeAsync(AppTheme effectiveTheme)
    {
        // Remembered as well as sent, so a WebView rebuilt after a crash navigates to the
        // color the window is wearing now. See _theme.
        _theme = effectiveTheme;

        return SendAsync(
            "setTheme",
            new
            {
                theme = effectiveTheme.ToString(),
                selection = MatchColors.BackgroundHex,
                selectionText = MatchColors.ForegroundHex,
                accent = AccentColors.HexFor(effectiveTheme),
                accentPrint = AccentColors.LightHex,

                // The review comment types' colors, from the one place they are written. The
                // screen's shade only: print hides every badge.
                commentTypes = ReviewCommentTypes.All.ToDictionary(
                    ReviewCommentTypes.Token,
                    type => ReviewCommentTypes.HexFor(type, effectiveTheme)),
            });
    }

    public Task SetZoomAsync(EditorPane pane, ZoomLevel zoom) =>
        SendAsync("setZoom", new { pane = pane.ToString(), percent = zoom.Percent });

    public Task SetScrollSyncAsync(bool enabled) => SendAsync("setScrollSync", new { enabled });

    public Task SetFormatBrushAsync(bool armed) => SendAsync("setFormatBrush", new { armed });

    public Task SetOutlineTrackingAsync(bool enabled) =>
        SendAsync("setOutlineTracking", new { enabled });

    public Task SetWordWrapAsync(bool enabled) => SendAsync("setWordWrap", new { enabled });

    public Task SetReadOnlyAsync(Guid documentId, bool isReadOnly) =>
        SendAsync("setReadOnly", new { documentId, readOnly = isReadOnly });

    public Task SetLineNumbersAsync(bool enabled) => SendAsync("setLineNumbers", new { enabled });

    public Task SetShowWhitespaceAsync(bool enabled) => SendAsync("setShowWhitespace", new { enabled });

    public Task ApplyPreferencesAsync(PreviewPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        // The same message the export renderer is sent (ShellPreferences). Heading numbering is
        // not in it: see ReapplyHeadingNumberingAsync, which re-renders instead.
        return SendAsync(ShellPreferences.Message, ShellPreferences.Payload(preferences));
    }

    public Task SetDiagnosticsAsync(Guid documentId, IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        return SendAsync("setDiagnostics", new { id = documentId, markers = ToMarkers(diagnostics) });
    }

    public Task ClearDiagnosticsAsync() => SendAsync("clearDiagnostics", new { });

    public Task SetSpellingAsync(Guid documentId, IReadOnlyList<SpellingIssue> misspellings)
    {
        ArgumentNullException.ThrowIfNull(misspellings);

        // The domain type, near enough as it stands, rather than dressed up as a Monaco marker.
        // Misspellings are drawn as decorations - see the shell's setSpelling - so there is no
        // marker shape to fit and no severity to invent, and the zero-based positions stay
        // zero-based all the way across. The shell adds the one, as it does for edits.
        var issues = misspellings.Select(issue => new
        {
            line = issue.Line,
            start = issue.Start,
            length = issue.Length,
            repeated = issue.Kind == SpellingIssueKind.RepeatedWord,
        });

        return SendAsync("setSpelling", new { id = documentId, issues });
    }

    public Task ClearSpellingAsync() => SendAsync("clearSpelling", new { });

    public Task ClearLinkFindingsAsync() => SendAsync("clearLinkFindings", new { });

    public Task SetLinkTargetsAsync(Guid documentId, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        return SendAsync("setLinkTargets", new { id = documentId, paths });
    }

    public Task SetLinkFindingsAsync(Guid documentId, IReadOnlyList<LinkFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);

        // The domain type again rather than a marker, for the reasons on the interface. The
        // kind travels as its name so the shell can put it straight back on the context-menu
        // message without either side keeping a table of numbers in step.
        var links = findings.Select(finding => new
        {
            line = finding.Line,
            start = finding.Start,
            length = finding.Length,
            url = finding.Url,
            kind = finding.Kind.ToString(),
            message = finding.Message,
        });

        return SendAsync("setLinkFindings", new { id = documentId, links });
    }

    /// <summary>
    /// Turns diagnostics into Monaco's own IMarkerData shape.
    ///
    /// The one place the app's zero-based positions meet Monaco's one-based ones. Unlike
    /// ApplyEditsAsync, where the JS side adds the one, the conversion happens here because what
    /// is being produced is Monaco's own structure rather than an instruction to be translated.
    /// </summary>
    private static object ToMarkers(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(diagnostic => new
        {
            startLineNumber = diagnostic.Line + 1,
            startColumn = diagnostic.Column + 1,
            endLineNumber = diagnostic.Line + 1,
            endColumn = diagnostic.EndColumn + 1,

            // Monaco's own severity scale, which is not a simple ordinal: Hint 1, Info 2,
            // Warning 4, Error 8.
            severity = diagnostic.Severity switch
            {
                DiagnosticSeverity.Warning => 4,
                DiagnosticSeverity.Information => 2,
                _ => 1,
            },
            message = diagnostic.Message,
            source = diagnostic.Rule,
        });

    public Task SetWrapGlyphAsync(bool enabled) => SendAsync("setWrapGlyph", new { enabled });

    /// <summary>
    /// Runs one of the editor's own actions in the page: undo, redo, select all, find.
    ///
    /// Claims XAML focus on the way through, because every caller is a menu item or a
    /// toolbar button and the click that got here left focus on the chrome. The page
    /// cannot fix that from the inside - see <see cref="FocusWebView"/> - so an undo would
    /// land in the text while the next keystroke went to the button.
    ///
    /// Only the XAML half is claimed. Where focus lands inside the page belongs to the
    /// command: undo wants the text, and Find wants its own box.
    /// </summary>
    public Task RunEditorCommandAsync(string command)
    {
        FocusWebView();

        return SendAsync("editorCommand", new { command });
    }

    public Task RequestSelectionForClipboardAsync(bool cut) => SendAsync("requestSelection", new { cut });

    public Task RequestPreviewSelectionForClipboardAsync() => SendAsync("requestPreviewSelection", new { });

    public Task SelectAllInPreviewAsync() => SendAsync("selectAllInPreview", new { });

    // -------------------------------------------------------------------- export

    /// <summary>
    /// The active document's markup as the preview shows it, or empty when the shell did not
    /// hand it over. For Copy as SVG; an export asks <see cref="RenderAsync"/>.
    /// </summary>
    public async Task<string> GetRenderedHtmlAsync() =>
        (await RenderedMarkupAsync(CancellationToken.None).ConfigureAwait(true)).Value ?? string.Empty;

    /// <summary>
    /// The document on screen, which is the one the app exports. The request names what the
    /// preview is already showing, so nothing is rendered again: the preview's own markup is
    /// handed over, which is why what is exported is what was on screen.
    /// </summary>
    public async Task<BridgeOutcome<RenderedDocument>> RenderAsync(RenderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        BridgeOutcome<string> outcome = await RenderedMarkupAsync(cancellationToken).ConfigureAwait(true);

        return outcome.Map(html => new RenderedDocument(html ?? string.Empty));
    }

    /// <summary>
    /// The preview's markup for the active document. The reply is matched to its request by id,
    /// in the bridge, so an export stays correct whatever other traffic arrives meanwhile.
    /// </summary>
    private async Task<BridgeOutcome<string>> RenderedMarkupAsync(CancellationToken cancellationToken)
    {
        if (!IsReady)
        {
            return BridgeOutcome.Failed<string>(new InvalidOperationException("The preview is not ready."));
        }

        // A shell that has stopped responding must not hang the export for ever.
        BridgeOutcome<string> outcome = await _bridge
            .RenderedHtmlAsync(TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(true);

        if (!outcome.IsRendered)
        {
            LogUnanswered(outcome, "The preview did not return its markup within ten seconds.");
        }

        return outcome;
    }

    /// <summary>Says why a request to the shell came back without an answer.</summary>
    private void LogUnanswered(BridgeOutcome<string> outcome, string timedOut)
    {
        if (outcome.Result == BridgeResult.Failed)
        {
            _logger.LogWarning(outcome.Error, "Could not post a message to the preview shell.");
        }
        else
        {
            _logger.LogWarning("{Message}", timedOut);
        }
    }

    // ------------------------------------------------------------------ review

    public Task SetReviewAsync(Guid documentId, bool active, IReadOnlyList<ReviewMark> comments) =>
        SendAsync("setReview", new
        {
            documentId,
            active,
            comments = comments.Select(c => new
            {
                id = c.Id,
                number = c.Number,
                line = c.Anchor.Line,
                index = c.Anchor.Index,
                start = c.Anchor.Start,
                end = c.Anchor.End,
                quote = c.Anchor.Quote,
                kind = c.Anchor.IsDiagram ? "diagram" : "text",
                draft = c.Draft,
                type = ReviewCommentTypes.Token(c.Type),
                typeLabel = ReviewCommentTypes.Label(c.Type),
            }).ToArray(),
        });

    public Task RevealCommentAsync(Guid documentId, Guid commentId) =>
        SendAsync("revealComment", new { documentId, id = commentId });

    public Task HoverCommentAsync(Guid documentId, Guid? commentId) =>
        SendAsync("hoverComment", new { documentId, id = commentId?.ToString() ?? string.Empty });

    public Task CaptureCommentAsync(bool quiet = false) => SendAsync("captureComment", new { quiet });

    public Task CommentOnDiagramAsync(int diagramIndex) => SendAsync("commentOnDiagram", new { index = diagramIndex });

    /// <summary>Outstanding review-page requests, matched by id like the HTML ones above.</summary>
    private readonly Dictionary<Guid, TaskCompletionSource<ReviewPageBody>> _reviewRequests = [];

    public async Task<ReviewPageBody> GetReviewHtmlAsync(Guid documentId, IReadOnlyList<ReviewNote> notes)
    {
        if (!IsReady)
        {
            return ReviewPageBody.Empty;
        }

        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<ReviewPageBody>(TaskCreationOptions.RunContinuationsAsynchronously);

        _reviewRequests[id] = completion;

        try
        {
            await SendAsync("requestReviewHtml", new
            {
                requestId = id,
                documentId,
                notes = notes.Select(n => new
                {
                    id = n.Id,
                    number = n.Number,
                    html = n.Html,
                    type = ReviewCommentTypes.Token(n.Type),
                    typeLabel = ReviewCommentTypes.Label(n.Type),
                    showLabel = n.ShowLabel,
                }).ToArray(),
            }).ConfigureAwait(true);

            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10)))
                .ConfigureAwait(true);

            if (finished != completion.Task)
            {
                _logger.LogWarning("The preview did not return the review page within ten seconds.");
                return ReviewPageBody.Empty;
            }

            return await completion.Task.ConfigureAwait(true);
        }
        finally
        {
            _reviewRequests.Remove(id);
        }
    }

    /// <summary>
    /// Finishes a document that is not on screen: mermaid, KaTeX and highlighting applied to
    /// markup Markdig has already produced.
    ///
    /// A Folio of twelve tabs needs this eleven times, because <see cref="RenderAsync"/> can
    /// only ever answer for the document in front. The shell does the work in a container of
    /// its own and never touches the preview, so the reader's scroll position and diagram
    /// numbering survive being exported around.
    ///
    /// The timeout is longer than the preview's ten seconds: a document full of diagrams is
    /// slower than anything the live preview is asked for, and a Folio is not a keystroke.
    /// </summary>
    public async Task<BridgeOutcome<string>> RenderDetachedAsync(string html, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);

        if (!IsReady)
        {
            return BridgeOutcome.Failed<string>(new InvalidOperationException("The preview is not ready."));
        }

        BridgeOutcome<string> outcome = await _bridge
            .ExportHtmlAsync(html, TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(true);

        if (!outcome.IsRendered)
        {
            LogUnanswered(outcome, "The preview did not finish a document for export within thirty seconds.");
        }

        return outcome;
    }

    public async Task<byte[]?> RequestDiagramPngAsync(string hash, bool forCopy)
    {
        if (string.IsNullOrEmpty(hash))
        {
            return null;
        }

        return await AskShellAsync("a diagram's picture", (bridge, timeout) => bridge.DiagramPngAsync(hash, forCopy, timeout))
                .ConfigureAwait(true) is { } data
            ? ShellAnswers.DiagramPng(data, _logger)
            : null;
    }

    /// <summary>The tight crop: the export's document already sets a picture apart from its text.</summary>
    public Task<byte[]?> DiagramPngAsync(string hash, CancellationToken cancellationToken = default) =>
        RequestDiagramPngAsync(hash, forCopy: false);

    public async Task<MathPicture?> MathPngAsync(int line, int ordinal, CancellationToken cancellationToken = default) =>
        await AskShellAsync("an equation's picture", (bridge, timeout) => bridge.MathPngAsync(line, ordinal, timeout))
                .ConfigureAwait(true) is { } data
            ? ShellAnswers.MathPng(data, _logger)
            : null;

    /// <summary>One diagram's light drawing: null when the shell had none to give, or did not answer in time.</summary>
    public Task<string?> RequestDiagramSvgAsync(string hash) =>
        string.IsNullOrEmpty(hash)
            ? Task.FromResult<string?>(null)
            : AskShellAsync("a diagram's drawing", (bridge, timeout) => bridge.DiagramSvgAsync(hash, timeout));

    public Task<string?> DiagramSvgAsync(string hash, CancellationToken cancellationToken = default) =>
        RequestDiagramSvgAsync(hash);

    /// <summary>
    /// Asks the shell one of the bridge's questions and waits for the answer: null when the
    /// answer was empty, or did not come in time. <paramref name="what"/> names it in the log.
    /// </summary>
    private async Task<string?> AskShellAsync(
        string what,
        Func<ShellBridge, TimeSpan, Task<BridgeOutcome<string>>> ask)
    {
        if (!IsReady)
        {
            return null;
        }

        BridgeOutcome<string> outcome = await ask(_bridge, TimeSpan.FromSeconds(20)).ConfigureAwait(true);

        if (!outcome.IsRendered)
        {
            LogUnanswered(outcome, $"The shell did not answer the request for {what}.");
            return null;
        }

        string data = outcome.Value ?? string.Empty;

        // An empty reply is the shell saying it could not produce one, which it reports
        // on its own side; there is nothing to add to that here.
        return data.Length == 0 ? null : data;
    }

    /// <summary>Outstanding selection-range requests, keyed the same way as the HTML ones.</summary>
    private readonly Dictionary<Guid, TaskCompletionSource<LineRange?>> _selectionRequests = [];

    public async Task<LineRange?> GetSelectionRangeAsync()
    {
        if (!IsReady)
        {
            return null;
        }

        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<LineRange?>(TaskCreationOptions.RunContinuationsAsynchronously);

        _selectionRequests[id] = completion;

        try
        {
            await SendAsync("requestSelectionRange", new { requestId = id }).ConfigureAwait(true);

            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)))
                .ConfigureAwait(true);

            if (finished != completion.Task)
            {
                _logger.LogWarning("The editor did not report its selection within five seconds.");
                return null;
            }

            return await completion.Task.ConfigureAwait(true);
        }
        finally
        {
            _selectionRequests.Remove(id);
        }
    }

    /// <summary>Outstanding preview-markup requests, keyed the same way as the others.</summary>
    private readonly Dictionary<Guid, TaskCompletionSource<PreviewSelection?>> _previewHtmlRequests = [];

    public async Task<PreviewSelection?> GetPreviewHtmlAsync()
    {
        if (!IsReady)
        {
            return null;
        }

        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<PreviewSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);

        _previewHtmlRequests[id] = completion;

        try
        {
            await SendAsync("requestPreviewHtml", new { requestId = id }).ConfigureAwait(true);

            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10)))
                .ConfigureAwait(true);

            if (finished != completion.Task)
            {
                _logger.LogWarning("The preview did not report its markup within ten seconds.");

                return null;
            }

            return await completion.Task.ConfigureAwait(true);
        }
        finally
        {
            _previewHtmlRequests.Remove(id);
        }
    }

    /// <summary>Outstanding edit-context requests, keyed the same way as the others.</summary>
    private readonly Dictionary<Guid, TaskCompletionSource<EditContext?>> _editContextRequests = [];

    public async Task<EditContext?> GetEditContextAsync(EditContextScope scope = EditContextScope.Selection)
    {
        if (!IsReady)
        {
            return null;
        }

        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<EditContext?>(TaskCreationOptions.RunContinuationsAsynchronously);

        _editContextRequests[id] = completion;

        try
        {
            // The shell speaks the enum's own names; anything it does not know reads as the
            // selection, which is the window every command but list indenting wants.
            await SendAsync("requestEditContext", new
            {
                requestId = id,
                scope = scope == EditContextScope.Document ? "document" : "selection",
            }).ConfigureAwait(true);

            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)))
                .ConfigureAwait(true);

            if (finished != completion.Task)
            {
                _logger.LogWarning("The editor did not report its selection within five seconds.");
                return null;
            }

            return await completion.Task.ConfigureAwait(true);
        }
        finally
        {
            _editContextRequests.Remove(id);
        }
    }

    /// <summary>Outstanding edit batches waiting to hear whether the editor took them.</summary>
    private readonly Dictionary<Guid, TaskCompletionSource<bool>> _applyEditsRequests = [];

    public async Task<bool> ApplyEditsAsync(EditResult result, Guid documentId, int version = 0)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.IsEmpty)
        {
            return true;
        }

        if (!IsReady)
        {
            return false;
        }

        var requestId = Guid.NewGuid();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        _applyEditsRequests[requestId] = completion;

        try
        {
            await SendEditsAsync(result, documentId, version, requestId).ConfigureAwait(true);

            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("The editor did not say within five seconds whether it applied an edit.");

            return true;
        }
        finally
        {
            _applyEditsRequests.Remove(requestId);
        }
    }

    private Task SendEditsAsync(EditResult result, Guid documentId, int version, Guid requestId)
    {

        // The page focuses the editor once the edits land, but only within the page. This
        // is the other half: without it the keyboard stays with the toolbar button that was
        // just clicked, and the arrow keys appear to stop working.
        FocusWebView();

        var edits = result.Edits.Select(edit => new
        {
            startLine = edit.Range.Start.Line,
            startColumn = edit.Range.Start.Column,
            endLine = edit.Range.End.Line,
            endColumn = edit.Range.End.Column,
            text = edit.Text,
        });

        return SendAsync("applyEdits", new
        {
            id = documentId,
            requestId,
            edits,
            version,
            selection = result.Selection is { } selection
                ? new
                {
                    startLine = selection.Start.Line,
                    startColumn = selection.Start.Column,
                    endLine = selection.End.Line,
                    endColumn = selection.End.Column,
                }
                : null,
        });
    }

    public Task ReplaceTextAsync(Guid documentId, string text, RenderedMarkdown rendered) =>
        SendAsync("replaceText", new { id = documentId, text, html = rendered.Html });

    // ------------------------------------------------------------------ bookmarks

    // Only the id, line and flag: the shell reads each line's text itself, from the text it has.
    public Task SetBookmarksAsync(Guid documentId, IReadOnlyList<Bookmark> marks, int? generation = null)
    {
        ArgumentNullException.ThrowIfNull(marks);

        return SendAsync("setBookmarks", new
        {
            documentId,
            generation,
            marks = marks.Select(mark => new { id = mark.Id, line = mark.Line, moved = mark.Moved }).ToArray(),
        });
    }

    public Task ClearBookmarksAsync(Guid documentId) => SendAsync("clearBookmarks", new { documentId });

    public Task ToggleBookmarkAsync() => SendAsync("toggleBookmark", new { });

    public Task GotoBookmarkAsync(bool forward, bool crossFiles) =>
        SendAsync("gotoBookmark", new { direction = forward ? "next" : "previous", crossFiles });

    public Task RevealBookmarkAsync(Guid documentId, string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        return SendAsync("revealBookmark", new { documentId, id });
    }

    public Task RemoveBookmarkAsync(Guid documentId, string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        return SendAsync("removeBookmark", new { documentId, id });
    }

    public Task RevealBookmarkEndAsync(Guid documentId, bool first) =>
        SendAsync("revealBookmark", new { documentId, which = first ? "first" : "last" });

    /// <summary>
    /// Paints the canvas behind the page white until the returned handle is disposed.
    ///
    /// The print stylesheet already forces every color in the document to its light values,
    /// but the canvas the page is drawn onto is not part of the document: it is the
    /// WebView's own background, set to match the app's theme so the window does not flash
    /// white on a dark desktop. Chromium composites it underneath the printed page, so a
    /// PDF exported from a dark window came out with a #1F1F1F undercoat showing along
    /// every edge where the page's own white did not quite reach.
    ///
    /// Restored afterwards, so the window goes straight back to matching its theme.
    /// </summary>
    private CanvasColor ForceLightCanvas()
    {
        Windows.UI.Color previous = _webView.DefaultBackgroundColor;
        _webView.DefaultBackgroundColor = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);

        return new CanvasColor(_webView, previous);
    }

    private sealed class CanvasColor(WebView2 view, Windows.UI.Color previous) : IDisposable
    {
        public void Dispose() => view.DefaultBackgroundColor = previous;
    }

    /// <summary>
    /// Gets the page ready for a print or a PDF on this paper.
    ///
    /// The print stylesheet holds every diagram to one page, because the browser cannot split
    /// an SVG across pages and a taller one was cut off. It is told the printable area's shape
    /// - height over width, between the margins - rather than its height, because Chromium lays
    /// a printed page out wider than the paper and scales it down, so an inch in print layout
    /// is not an inch on paper. The shape survives the scaling. It also shows each diagram's
    /// light drawing in place of the screen's, so a print from a dark window is light without
    /// anything on screen changing - but a light drawing is made a moment after the dark one,
    /// so this waits for the last of them. Bounded by the shell request's own timeout: a print
    /// in the wrong colors beats a print that never happens.
    ///
    /// The title becomes the page's, which is what Chromium writes into a PDF's Title property
    /// and what the print queue lists the job under. It used to be the window caption, full
    /// path and all, so every PDF carried the author's folder layout to whoever it was sent.
    /// </summary>
    private async Task PrepareForPrintAsync(double pageRatio, string title) =>
        await AskShellAsync("print readiness", (bridge, timeout) => bridge.PrepareForPrintAsync(pageRatio, title, timeout))
            .ConfigureAwait(true);

    public async Task<PdfExportOutcome> PrintPdfAsync(
        string path,
        PdfPageSetup setup,
        string title,
        PaperFurniture furniture,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(furniture);

        if (_webView.CoreWebView2 is not { } core)
        {
            throw new InvalidOperationException("The preview is not ready to export.");
        }

        // Kept for the report: the markup also lists the diagrams that would not draw.
        string? markup = null;

        PdfJob job = await PagedJobs.ExportPdfAsync(
            ParentWindow(),
            _assets,
            async () => markup = await RequestPrintMarkupAsync().ConfigureAwait(true),
            path,
            setup,
            title,
            furniture,
            OnWebResourceRequested,
            _logger,
            () => ExportClassicPdfAsync(core, path, setup, title)).ConfigureAwait(true);

        return new PdfExportOutcome(job.Engine, ShellAnswers.PdfIssues(markup, job, _logger));
    }

    /// <summary>
    /// Prints the active document to the printer the user chose: the paged engine, so a
    /// printout and a PDF are one layout, unless the classic engine is asked for or the paged
    /// engine fails before sending anything. See <see cref="PagedJobs"/>.
    /// </summary>
    public async Task<PrintEngine> PrintAsync(PrintJob job, string title, PaperFurniture furniture)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(furniture);

        if (_webView.CoreWebView2 is not { } core)
        {
            throw new InvalidOperationException("The preview is not ready to print.");
        }

        return await PagedJobs.PrintAsync(
            ParentWindow(),
            _assets,
            RequestPrintMarkupAsync,
            job,
            title,
            furniture,
            OnWebResourceRequested,
            _logger,
            () => PrintClassicAsync(core, job, title)).ConfigureAwait(true);
    }

    /// <summary>
    /// The shell's print markup for the active document - laid-out math, the light drawings,
    /// no comment marks - or null when it did not answer within the request's bound.
    /// </summary>
    private Task<string?> RequestPrintMarkupAsync() =>
        AskShellAsync("the print markup", (bridge, timeout) => bridge.PrintHtmlAsync(timeout));

    /// <summary>The window the preview sits in, which a print view's controller is parented to.</summary>
    private IntPtr ParentWindow() =>
        Microsoft.UI.Win32Interop.GetWindowFromWindowId(_webView.XamlRoot.ContentIslandEnvironment.AppWindowId);

    /// <summary>The classic engine: the live preview printed as it stands, through the print stylesheet.</summary>
    private async Task ExportClassicPdfAsync(CoreWebView2 core, string path, PdfPageSetup setup, string title)
    {
        _logger.LogInformation(
            "Printing to {Path} at {Width}x{Height}in, {Vertical}x{Horizontal}in margins.",
            path,
            setup.WidthInches,
            setup.HeightInches,
            setup.VerticalMarginInches,
            setup.HorizontalMarginInches);

        using var _ = ForceLightCanvas();
        await PrepareForPrintAsync(PrintArea.Ratio(
            setup.WidthInches, setup.HeightInches, setup.HorizontalMarginInches, setup.VerticalMarginInches), title)
            .ConfigureAwait(true);

        await WebViewPrinting.ExportPdfAsync(core, path, setup).ConfigureAwait(true);
    }

    /// <summary>
    /// The classic engine: the live preview printed to the printer the user chose, with no
    /// dialog of the WebView's own.
    ///
    /// Neither dialog the WebView can raise is any use here. Its print preview is a browser
    /// window that prints a browser's band around the page - the date, the page title and the
    /// virtual-host URL - behind a "Headers and footers" checkbox no API can preset. The
    /// system dialog it claims to offer never appears from a WinUI window: the call returns,
    /// the renderer blocks, and there is nothing on screen. The caller therefore puts up the
    /// Windows print dialog itself and hands the answer here, where the settings the print
    /// goes out on are ours to set - and only on this route can that band be switched off.
    ///
    /// The same print stylesheet an exported PDF goes through applies, so the editor pane
    /// stays out of it and the window does not visibly change while the job runs.
    /// </summary>
    private async Task PrintClassicAsync(CoreWebView2 core, PrintJob job, string title)
    {
        _logger.LogInformation(
            "Printing to {Printer}, {Copies} copies, {Width}x{Height}in.",
            job.PrinterName,
            job.Copies,
            job.WidthInches,
            job.HeightInches);

        using var _ = ForceLightCanvas();
        await PrepareForPrintAsync(PrintArea.Ratio(
            job.WidthInches, job.HeightInches, job.HorizontalMarginInches, job.VerticalMarginInches), title)
            .ConfigureAwait(true);

        await WebViewPrinting.PrintAsync(core, job);
    }

    public Task InsertTextAsync(string text, Guid documentId) =>
        SendAsync("insertText", new { id = documentId, text });

    public Task InsertTextAtPointAsync(string text, double x, double y) =>
        SendAsync("insertTextAtPoint", new { text, x, y });

    public Task InsertReferenceAsync(string link, string slug, Guid documentId) =>
        SendAsync("insertReference", new { id = documentId, link, slug });

    public Task RequestReferenceAsync() => SendAsync("requestReference", new { });

    public Task RequestTableCopyAsync() => SendAsync("requestTableCopy", new { });

    public Task SetSplitterPositionAsync(double position) =>
        SendAsync("setSplitterPosition", new { position });

    public Task ResetSplitterAsync() => SendAsync("resetSplitter", new { });

    public Task SetSourceSplitAsync(bool even) =>
        SendAsync("setSourceSplit", new { action = even ? "even" : "toggle" });

    public Task CyclePanesAsync(bool forward)
    {
        // From the chrome the page has no keyboard to move: XAML focus goes to the WebView first,
        // as for FocusPaneAsync, or the pane the page focuses would never see a key.
        FocusWebView();

        return SendAsync("cyclePanes", new { direction = forward ? "next" : "previous" });
    }

    public Task GoToReferenceAsync() => SendAsync("goToReference", new { });

    public Task GoToNextUseAsync() => SendAsync("goToNextUse", new { });

    public Task RevealReferenceAsync(Guid documentId, int version, int line, int column, int length, int index, int count, bool inOtherHalf) =>
        SendAsync("revealReference", new { documentId, version, line, column, length, index, count, inOtherHalf });

    public Task ScrollToEdgeAsync(EditorPane pane, bool toEnd, bool bothPanes) =>
        SendAsync("scrollToEdge", new { pane = pane.ToString(), edge = toEnd ? "end" : "start", both = bothPanes });

    public Task ScrollToLineAsync(int line) => SendAsync("scrollToLine", new { line });

    public Task SelectRangeAsync(
        Guid documentId,
        int line,
        int column,
        int length,
        bool focusEditor,
        bool revealAtTop = false)
    {
        // Monaco's own focus() cannot do this half of it, for the reason FocusWebView spells
        // out: without XAML focus the page never sees a keystroke at all.
        if (focusEditor)
        {
            FocusWebView();
        }

        return SendAsync(
            "selectRange",
            new { id = documentId, line, column, length, focus = focusEditor, atTop = revealAtTop });
    }

    public Task SelectSpanAsync(Guid documentId, int line, int column, int endLine, int endColumn)
    {
        FocusWebView();

        return SendAsync(
            "selectRange",
            new { id = documentId, line, column, endLine, endColumn, focus = true, atTop = false });
    }

    public Task FocusEditorAsync() => FocusPaneAsync(EditorPane.Source);

    public Task FocusPaneAsync(EditorPane pane, bool keepPreviewSelection = false)
    {
        // The result is worth knowing when focus does not stick: the page below will move
        // its own caret either way, so a refusal here is invisible on screen and looks like
        // the shell ignoring the request. XAML declines while the element is not yet
        // loaded, or while something else is holding focus down.
        if (!FocusWebView())
        {
            _logger.LogWarning("The WebView refused XAML focus; the keyboard stays on the chrome.");
        }

        return SendAsync("focusPane", new { pane = pane.ToString(), keepPreviewSelection });
    }

    /// <summary>
    /// Gives the WebView the keyboard back.
    ///
    /// This is the half the page cannot do for itself. Monaco's own focus() moves the caret
    /// inside the document, but that is focus within the page: if the WebView2 element does
    /// not hold XAML focus, Windows never routes a keystroke to the page at all and the keys
    /// go to whatever chrome was last clicked. After a toolbar button that is the button, so
    /// the arrow keys quietly do nothing until the user clicks back into the text.
    ///
    /// Asked from another window, such as Find All, there is one more way to end up with nothing.
    /// XAML can still have the control down as focused from before, though Windows took the
    /// keyboard from it long since, and focusing what is already focused does nothing: the window
    /// comes forward and no key arrives. So focus goes to the panel around it first, which makes
    /// the second step a real change. Only from another window: with this one in front it would
    /// blur the page for a moment, and close whatever the editor had open.
    /// </summary>
    private bool FocusWebView()
    {
        FocusState before = _webView.FocusState;
        bool detour = before != FocusState.Unfocused && !IsWindowInFront();

        if (detour)
        {
            _surface.IsTabStop = true;
            _ = _surface.Focus(FocusState.Programmatic);
        }

        bool took = _webView.Focus(FocusState.Programmatic);

        if (detour)
        {
            // Never a stop for the Tab key.
            _surface.IsTabStop = false;
        }

        return took;
    }

    /// <summary>Whether the window this preview is in is the one the user is working in.</summary>
    private bool IsWindowInFront() =>
        _surface.XamlRoot?.ContentIslandEnvironment is { } environment
        && Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId) == GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    public void WatchDiagrams(IReadOnlyCollection<DiagramWatch> diagrams) =>
        _ = SendAsync("watchDiagrams", new
        {
            items = diagrams
                .Select(diagram => new { id = diagram.Id, documentId = diagram.DocumentId, hash = diagram.Hash })
                .ToArray(),
        });

    private Task SendAsync(string type, object payload)
    {
        string json = JsonSerializer.Serialize(new { type, payload }, JsonOptions);

        // Nothing is ever going to read this one. Queueing past the point where the preview
        // has been given up on would rebuild the very backlog this class now takes care not
        // to keep - a window that goes on filing commands behind a page that is not coming
        // back. See BeginRecovery.
        if (_abandoned)
        {
            return Task.CompletedTask;
        }

        if (!IsReady || _webView.CoreWebView2 is null)
        {
            _pending.Add(json);
            return Task.CompletedTask;
        }

        Post(json);
        return Task.CompletedTask;
    }

    private void Post(string json)
    {
        try
        {
            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not post a message to the preview shell.");
        }
    }

    // ------------------------------------------------------------------- inbound

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw;

        try
        {
            raw = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            // Not a string message; nothing the shell sends should reach here.
            return;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);
            JsonElement root = document.RootElement;

            if (!root.TryGetProperty("type", out JsonElement typeElement))
            {
                return;
            }

            string type = typeElement.GetString() ?? string.Empty;
            JsonElement payload = root.TryGetProperty("payload", out JsonElement p) ? p : default;

            // An answer to one of the bridge's requests is the bridge's, and nothing else reads it.
            if (_bridge.Accept(type, payload))
            {
                return;
            }

            Dispatch(type, payload);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Malformed message from the preview shell.");
        }
    }

    private void Dispatch(string type, JsonElement payload)
    {
        switch (type)
        {
            case "ready":
                OnShellReady(payload);
                break;

            case "firstDocumentShown":
                FirstDocumentShown?.Invoke(this, EventArgs.Empty);
                break;

            case "fontsResolved":
                ResolvedSourceFont = ReadString(payload, "sourceFont");
                ResolvedPreviewFont = ReadString(payload, "previewFont");
                FontsResolved?.Invoke(this, EventArgs.Empty);
                break;

            case "editorTextChanged":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid editedId))
                {
                    EditorTextChanged?.Invoke(
                        this,
                        new EditorTextChangedEventArgs(editedId, ReadString(payload, "text")));
                }
                break;

            case "zoomChanged":
                if (Enum.TryParse(ReadString(payload, "pane"), out EditorPane pane))
                {
                    ZoomChanged?.Invoke(this, new ZoomChangedEventArgs(pane, ReadInt(payload, "percent", ZoomLevel.Default)));
                }
                break;

            case "splitterMoved":
                SplitterMoved?.Invoke(this, ReadDouble(payload, "position", 0.5));
                break;

            case "linkActivated":
                RaiseLinkActivated(ReadString(payload, "url"), clicked: true);
                break;

            case "command":
                CommandInvoked?.Invoke(this, ReadString(payload, "name"));
                break;

            case "selectionCopied":
                SelectionCopied?.Invoke(this, ReadString(payload, "text"));
                break;

            case "diagramActivated":
            {
                // A diagram that failed to render has no SVG to show, and the shell should
                // not have sent one; dropping it here keeps an empty window off the screen.
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid documentId)
                    && ReadString(payload, "hash") is { Length: > 0 } hash
                    && ReadString(payload, "svg") is { Length: > 0 } svg)
                {
                    DiagramActivated?.Invoke(
                        this,
                        new DiagramActivatedEventArgs(
                            documentId,
                            ReadInt(payload, "index", 0),
                            hash,
                            svg,
                            NonEmpty(ReadString(payload, "outputSvg"), svg),
                            ReadBool(payload, "shift", false)));
                }

                break;
            }

            case "imageActivated":
            {
                // The address alone: what it names is decided by whoever holds the tab's folder,
                // never by the page.
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid documentId)
                    && ReadString(payload, "src") is { Length: > 0 } source)
                {
                    ImageActivated?.Invoke(
                        this,
                        new ImageActivatedEventArgs(documentId, source, ReadBool(payload, "shift", false)));
                }

                break;
            }

            case "diagramUpdated":
            {
                if (Guid.TryParse(ReadString(payload, "id"), out Guid updated)
                    && ReadString(payload, "svg") is { Length: > 0 } redrawn)
                {
                    DiagramUpdated?.Invoke(
                        this,
                        new DiagramUpdatedEventArgs(
                            updated,
                            ReadString(payload, "hash"),
                            ReadInt(payload, "index", 0),
                            redrawn,
                            NonEmpty(ReadString(payload, "outputSvg"), redrawn)));
                }

                break;
            }

            case "diagramRemoved":
            {
                if (Guid.TryParse(ReadString(payload, "id"), out Guid removed))
                {
                    DiagramRemoved?.Invoke(this, removed);
                }

                break;
            }

            case "diagramInvalid":
            {
                if (Guid.TryParse(ReadString(payload, "id"), out Guid invalid))
                {
                    DiagramInvalid?.Invoke(
                        this,
                        new DiagramInvalidEventArgs(invalid, ReadString(payload, "message")));
                }

                break;
            }

            case "reviewHtml":
                if (Guid.TryParse(ReadString(payload, "requestId"), out Guid reviewId)
                    && _reviewRequests.TryGetValue(reviewId, out TaskCompletionSource<ReviewPageBody>? reviewPending))
                {
                    HashSet<Guid> placed = [];

                    if (payload.TryGetProperty("placed", out JsonElement placedIds) && placedIds.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement each in placedIds.EnumerateArray())
                        {
                            if (each.ValueKind == JsonValueKind.String && Guid.TryParse(each.GetString(), out Guid placedId))
                            {
                                placed.Add(placedId);
                            }
                        }
                    }

                    reviewPending.TrySetResult(new ReviewPageBody(ReadString(payload, "html"), placed));
                }
                break;

            case "commentRequested":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid commentDocument))
                {
                    string problem = ReadString(payload, "problem");

                    // A diagram's type is not in the preview any more - mermaid drew over its
                    // definition - so its quote stays empty here and the view model reads the
                    // type from the reviewed source.
                    ReviewAnchor? anchor = problem.Length > 0
                        ? null
                        : ReadString(payload, "kind") == "diagram"
                        ? ReviewAnchor.ForDiagram(
                            ReadInt(payload, "line", 0),
                            ReadInt(payload, "index", 0),
                            string.Empty)
                        : new ReviewAnchor(
                            ReadInt(payload, "line", 0),
                            ReadInt(payload, "index", 0),
                            ReadInt(payload, "start", 0),
                            ReadInt(payload, "end", 0),
                            ReadString(payload, "quote"));

                    CommentRequested?.Invoke(
                        this,
                        new CommentRequestedEventArgs(commentDocument, anchor, problem.Length > 0 ? problem : null));
                }
                break;

            case "commentActivated":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid activatedDocument)
                    && Guid.TryParse(ReadString(payload, "id"), out Guid activatedComment))
                {
                    CommentActivated?.Invoke(this, new CommentActivatedEventArgs(activatedDocument, activatedComment));
                }
                break;

            case "commentEditRequested":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid editDocument)
                    && Guid.TryParse(ReadString(payload, "id"), out Guid editComment))
                {
                    CommentEditRequested?.Invoke(this, new CommentActivatedEventArgs(editDocument, editComment));
                }
                break;

            case "commentHovered":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid hoveredDocument))
                {
                    Guid? hovered = Guid.TryParse(ReadString(payload, "id"), out Guid hoveredComment) ? hoveredComment : null;

                    CommentHovered?.Invoke(this, new CommentHoveredEventArgs(hoveredDocument, hovered));
                }
                break;

            case "commentsPlaced":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid placedDocument))
                {
                    List<Guid> missing = [];

                    if (payload.ValueKind == JsonValueKind.Object
                        && payload.TryGetProperty("missing", out JsonElement ids)
                        && ids.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement each in ids.EnumerateArray())
                        {
                            if (each.ValueKind == JsonValueKind.String && Guid.TryParse(each.GetString(), out Guid id))
                            {
                                missing.Add(id);
                            }
                        }
                    }

                    CommentsPlaced?.Invoke(this, new CommentsPlacedEventArgs(placedDocument, missing));
                }
                break;

            // Bookmarks. See the bookmarks section of app.js.
            case "bookmarksChanged":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid bookmarkedDocument))
                {
                    BookmarkToggle? toggled =
                        payload.TryGetProperty("toggled", out JsonElement toggle) && toggle.ValueKind == JsonValueKind.Object
                            ? new BookmarkToggle(ReadBool(toggle, "added", false), ReadInt(toggle, "line", 0))
                            : null;

                    BookmarksChanged?.Invoke(this, new BookmarksReportedEventArgs(
                        bookmarkedDocument, ReadInt(payload, "generation", 0), ReadBookmarks(payload), toggled));
                }
                break;

            case "bookmarksDisplaced":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid displacedDocument))
                {
                    BookmarksDisplaced?.Invoke(this, new BookmarksDisplacedEventArgs(
                        displacedDocument,
                        ReadInt(payload, "generation", 0),
                        ReadBookmarks(payload),
                        ReadString(payload, "textBefore"),
                        ReadString(payload, "textAfter")));
                }
                break;

            case "bookmarkStatus":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid statusDocument))
                {
                    BookmarkStatus? status = ReadString(payload, "status") switch
                    {
                        "none" => BookmarkStatus.None,
                        "wrapped" => BookmarkStatus.Wrapped,
                        "toggleInPreview" => BookmarkStatus.ToggleInPreview,
                        _ => null,
                    };

                    if (status is { } known)
                    {
                        BookmarkStatusReported?.Invoke(this, new BookmarkStatusEventArgs(
                            statusDocument, known, ReadString(payload, "direction") != "previous"));
                    }
                }
                break;

            case "sourceSplitChanged":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid splitDocument))
                {
                    SourceSplitChanged?.Invoke(this, new SourceSplitChangedEventArgs(
                        splitDocument, ReadBool(payload, "open", false), ReadBool(payload, "canSplit", true)));
                }
                break;

            case "goToReference":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid referenceDocument))
                {
                    ReferenceLookupRequested?.Invoke(this, new ReferenceLookupEventArgs(
                        referenceDocument,
                        ReadInt(payload, "version", 0),
                        ReadString(payload, "text"),
                        ReadInt(payload, "line", 0),
                        ReadInt(payload, "column", 0),
                        ReadBool(payload, "nextUse", false),
                        ReadInt(payload, "afterLine", -1),
                        ReadInt(payload, "afterColumn", 0)));
                }
                break;

            case "bookmarkBoundary":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid boundaryDocument))
                {
                    BookmarkBoundaryReached?.Invoke(this, new BookmarkBoundaryEventArgs(
                        boundaryDocument, ReadString(payload, "direction") != "previous"));
                }
                break;

            case "bookmarkArrived":
                if (Guid.TryParse(ReadString(payload, "documentId"), out Guid arrivedDocument)
                    && ReadString(payload, "id") is { Length: > 0 } arrivedId)
                {
                    BookmarkArrived?.Invoke(this, new BookmarkArrivedEventArgs(arrivedDocument, arrivedId));
                }
                break;


            case "selectionRange":
                if (Guid.TryParse(ReadString(payload, "requestId"), out Guid selectionId)
                    && _selectionRequests.TryGetValue(selectionId, out TaskCompletionSource<LineRange?>? waiting))
                {
                    int start = ReadInt(payload, "startLine", -1);
                    int end = ReadInt(payload, "endLine", -1);

                    waiting.TrySetResult(start < 0 || end < start ? null : new LineRange(start, end));
                }
                break;

            case "caretState":
                // Read before the size check below, and deliberately: how much text is
                // selected has no bearing on whether there is anything to undo, so a
                // selection too large to describe still reports its history honestly.
                HistoryStateChanged?.Invoke(this, new HistoryState(
                    ReadBool(payload, "canUndo", true),
                    ReadBool(payload, "canRedo", true)));

                // Null when the selection was too large to be worth shipping. The toolbar
                // reads that as "nothing active" rather than guessing.
                CaretStateChanged?.Invoke(
                    this,
                    ReadBool(payload, "truncated", false) ? null : ReadEditContext(payload));
                break;

            case "previewHtml":
                if (Guid.TryParse(ReadString(payload, "requestId"), out Guid previewId)
                    && _previewHtmlRequests.TryGetValue(previewId, out TaskCompletionSource<PreviewSelection?>? preview))
                {
                    preview.TrySetResult(new PreviewSelection(
                        ReadString(payload, "html"), ReadString(payload, "text")));
                }
                break;

            case "editContext":
                if (Guid.TryParse(ReadString(payload, "requestId"), out Guid contextId)
                    && _editContextRequests.TryGetValue(contextId, out TaskCompletionSource<EditContext?>? context))
                {
                    context.TrySetResult(ReadEditContext(payload));
                }
                break;

            case "editsApplied":
                if (Guid.TryParse(ReadString(payload, "requestId"), out Guid appliedId)
                    && _applyEditsRequests.TryGetValue(appliedId, out TaskCompletionSource<bool>? applied))
                {
                    applied.TrySetResult(ReadBool(payload, "applied", true));
                }
                break;

            case "contextMenu":
                if (Enum.TryParse(ReadString(payload, "pane"), out EditorPane clicked))
                {
                    // An empty word means the pointer was not over a misspelling, which is how
                    // the menu decides whether to offer suggestions at all.
                    string misspelled = ReadString(payload, "word") ?? string.Empty;

                    SpellingHit? spelling = misspelled.Length == 0
                        ? null
                        : new SpellingHit(
                            misspelled,
                            ReadInt(payload, "wordLine", -1),
                            ReadInt(payload, "wordStart", -1),
                            ReadInt(payload, "wordEnd", -1),
                            ReadBool(payload, "wordRepeated", false));

                    // Same convention as the misspelling above: an empty kind means the pointer
                    // was not on a dead link, which is how the menu decides whether to offer
                    // anything about one.
                    LinkFindingHit? linkFinding =
                        Enum.TryParse(ReadString(payload, "linkKind"), out LinkFindingKind linkKind)
                            ? new LinkFindingHit(
                                ReadString(payload, "linkTarget") ?? string.Empty,
                                linkKind,
                                ReadInt(payload, "linkLine", -1),
                                ReadInt(payload, "linkStart", -1),
                                ReadInt(payload, "linkEnd", -1))
                            : null;

                    // Same convention again: an empty hash means the pointer was not on a
                    // diagram, or was on one that never rendered.
                    string diagramHash = ReadString(payload, "diagramHash") ?? string.Empty;

                    string diagramSvg = ReadString(payload, "diagramSvg");

                    DiagramHit? diagram = diagramHash.Length == 0
                        ? null
                        : new DiagramHit(
                            diagramHash,
                            diagramSvg,
                            ReadInt(payload, "diagramIndex", 0),
                            NonEmpty(ReadString(payload, "diagramOutputSvg"), diagramSvg));

                    ContextMenuRequested?.Invoke(this, new PaneContextMenuEventArgs(
                        clicked,
                        ReadDouble(payload, "x", 0),
                        ReadDouble(payload, "y", 0),
                        ReadBool(payload, "hasSelection", false),
                        Localize(ReadString(payload, "linkUrl")),
                        Localize(ReadString(payload, "imageUrl")),
                        spelling,
                        linkFinding,
                        diagram,
                        ReadInt(payload, "sourceLine", -1),
                        ReadString(payload, "openableImage") is { Length: > 0 } openable ? openable : null,
                        ReadInt(payload, "tableLine", -1),
                        ReadPlace(payload)));
                }
                break;

            // The shell saw a paste it decided was an image and stood down so the host could
            // take it. No payload: the bytes are read from the Windows clipboard on this side,
            // which is the whole reason the message carries nothing.
            // The Copy button over a code block in the preview. The page sends the block's text;
            // the host owns the clipboard, as it does for every other copy.
            case "copyCodeBlock":
                ClipboardText.Set(ReadString(payload, "text"), _logger);
                break;

            case "imagePaste":
                ImagePasteRequested?.Invoke(this, EventArgs.Empty);
                break;

            case "tableCopyRequested":
                TableCopyRequested?.Invoke(this, new TableCopyRequestedEventArgs(
                    ReadDouble(payload, "x", 0),
                    ReadDouble(payload, "y", 0)));
                break;

            case "referenceRequested":
                ReferenceRequested?.Invoke(this, new ReferenceRequestedEventArgs(
                    ReadDouble(payload, "x", 0),
                    ReadDouble(payload, "y", 0),
                    ReadBool(payload, "hasSelection", false)));
                break;

            case "paneFocused":
                if (Enum.TryParse(ReadString(payload, "pane"), out EditorPane focused))
                {
                    PaneFocused?.Invoke(this, focused);
                }
                break;

            case "viewportLine":
                ViewportLineChanged?.Invoke(this, ReadInt(payload, "line", 0));
                break;

            case "stats":
                StatsChanged?.Invoke(this, new EditorStats(
                    ReadInt(payload, "line", 1),
                    ReadInt(payload, "column", 1),
                    ReadInt(payload, "lineCount", 0),
                    ReadInt(payload, "words", 0),
                    ReadInt(payload, "characters", 0),
                    ReadString(payload, "half")));
                break;

            case "log":
                LogFromShell(payload);
                break;

            default:
                _logger.LogDebug("Ignoring unknown shell message {Type}.", type);
                break;
        }
    }

    private void OnShellReady(JsonElement payload)
    {
        IsReady = true;

        // The stylesheet's own font stacks, so the preferences dialog can say what
        // "(default)" resolves to without a second copy of them living in C#.
        DefaultSourceFont = ReadString(payload, "sourceFont");
        DefaultPreviewFont = ReadString(payload, "previewFont");

        _logger.LogInformation("Preview shell reported ready.");

        // The color themes go first, ahead of everything queued, so they are in place before
        // the first tab opens: a document drawn before its theme arrived would paint with no
        // colors at all for a frame. Sent by the host rather than pushed by the view model with
        // the rest of the app's state, because this is the one place that sees every ready -
        // the first, and each one after a crash rebuilt the page.
        Post(JsonSerializer.Serialize(
            new { type = "setColorThemes", payload = ColorThemePayloads.Catalog(_colorThemes.Current, _colorThemeId, _exportColorThemeId) },
            JsonOptions));

        // The paper spec, as the custom properties the print rules read - type and space on
        // paper, the same values Word's styles are written from. Sent with the themes and for
        // the same reason: in place before anything prints, and again after a crash rebuilt
        // the page.
        Post(JsonSerializer.Serialize(
            new { type = "setPaper", payload = new { css = PaperSpec.Css() } },
            JsonOptions));

        foreach (string message in _pending)
        {
            Post(message);
        }

        _pending.Clear();

        Ready?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Surfaces script errors from the WebView, which are otherwise invisible.</summary>
    private void LogFromShell(JsonElement payload)
    {
        string level = ReadString(payload, "level");
        string message = ReadString(payload, "message");
        string detail = ReadString(payload, "detail");

        switch (level)
        {
            case "error":
                _logger.LogError("Preview shell: {Message} {Detail}", message, detail);
                break;
            case "warning":
                _logger.LogWarning("Preview shell: {Message} {Detail}", message, detail);
                break;
            default:
                // The detail travels here too. It used to be dropped on this branch alone,
                // which made an information message the one kind that could be sent with
                // something attached and arrive without it.
                _logger.LogInformation("Preview shell: {Message} {Detail}", message, detail);
                break;
        }
    }

    /// <param name="clicked">
    /// True for a link the reader clicked, false for a navigation the page began - which for a
    /// file address is a file dropped onto the preview. Only a click opens a file that is not
    /// markdown in its own app; a drop keeps meaning "open this in Marqora".
    /// </param>
    private void RaiseLinkActivated(string url, bool clicked)
    {
        // A relative link, which the shell has put in front of the document's virtual host.
        // Nothing outside this WebView can use that address - handed on as it was, it opened a
        // browser on a page that does not exist - so it goes back to being a file here.
        if (url.StartsWith(DocumentBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            LocalLinkActivated?.Invoke(this, ResolveLocalLink(url[DocumentBaseUrl.Length..]));
            return;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            // Written in the document as an absolute file address, so there is nothing to
            // resolve, only the anchor to take off.
            if (clicked && uri.IsFile)
            {
                LocalLinkActivated?.Invoke(this, new LocalLinkActivatedEventArgs(
                    uri.LocalPath,
                    uri.LocalPath,
                    Uri.UnescapeDataString(uri.Fragment.TrimStart('#'))));
                return;
            }

            ExternalLinkActivated?.Invoke(this, uri);
        }
        else
        {
            _logger.LogDebug("Ignoring link with an unusable target: {Url}", url);
        }
    }

    /// <summary>
    /// The file a relative link names, resolved against the document's folder.
    ///
    /// Read from the string the shell sent rather than from a parsed URL. Parsing collapses
    /// "../" against the root of the virtual host, so a link to a sibling folder's document
    /// would have arrived pointing inside this one. Unlike a picture, which
    /// <see cref="DocumentFiles.Resolve"/> serves only from inside the folder, a link may go
    /// anywhere: following it is something the reader chose.
    /// </summary>
    private LocalLinkActivatedEventArgs ResolveLocalLink(string relative)
    {
        string fragment = string.Empty;

        int hash = relative.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            fragment = Uri.UnescapeDataString(relative[(hash + 1)..]);
            relative = relative[..hash];
        }

        int query = relative.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
        {
            relative = relative[..query];
        }

        string target = Uri.UnescapeDataString(relative);

        if (_documentDirectory is not { } directory)
        {
            return new LocalLinkActivatedEventArgs(target, null, fragment);
        }

        try
        {
            string path = Path.GetFullPath(Path.Combine(
                directory,
                target.Replace('/', Path.DirectorySeparatorChar)));

            return new LocalLinkActivatedEventArgs(target, path, fragment);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            _logger.LogDebug(ex, "Could not resolve the link {Target} to a path.", target);

            return new LocalLinkActivatedEventArgs(target, null, fragment);
        }
    }

    // ------------------------------------------------------------------ guards

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // The shell is the only page this control ever shows. Anything else is either a
        // document link, which the host routes, or something unexpected.
        if (e.Uri.StartsWith(_assets.ShellUri.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _logger.LogInformation("Blocked in-place navigation to {Uri}.", e.Uri);
        e.Cancel = true;

        RaiseLinkActivated(e.Uri, clicked: false);
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        RaiseLinkActivated(e.Uri, clicked: true);
    }

    // ----------------------------------------------------------------- recovery

    /// <summary>
    /// How many times a dead WebView is rebuilt before the host stops trying.
    ///
    /// A crash that repeats straight away is not going to be cured by another attempt, and
    /// restarting for ever would hide a broken installation behind a flickering pane. Past
    /// this many, the user is told instead.
    /// </summary>
    private const int MaxRecoveryAttempts = 3;

    /// <summary>Wait before the first retry. Later ones wait a multiple of it.</summary>
    private static readonly TimeSpan RecoveryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a restarted WebView is given to finish its handshake.
    ///
    /// A control that comes back but never reports ready is, from where the user sits, the
    /// same blank pane as one that never came back, so the wait ends in another attempt
    /// rather than in silence.
    /// </summary>
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A crash this long after the previous one starts the count again. Marqora gets left
    /// open for days, so two unrelated crashes a week apart must not add up to a refusal to
    /// restart the second one.
    /// </summary>
    private static readonly TimeSpan UnrelatedAfter = TimeSpan.FromMinutes(10);

    private DateTimeOffset _lastFailure = DateTimeOffset.MinValue;
    private int _recoveryAttempts;
    private bool _recovering;
    private bool _abandoned;

    /// <summary>
    /// Raised when the preview could not be restarted and the pane is going to stay blank.
    ///
    /// The window turns this into something the user can read. It is not on
    /// <see cref="IPreviewHost"/> because there is nothing the view model could do with it:
    /// the workspace still holds every document's text, so saving still works, and what is
    /// left to do is say so.
    /// </summary>
    public event EventHandler? RecoveryFailed;

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs e)
    {
        // Repeats for as long as the page is busy rather than broken, so it gets a warning
        // and nothing else. Monaco working through a large paste looks exactly like this,
        // and reloading would throw away the keystrokes the workspace has not been told
        // about yet: a cure worse than a pane that catches up a second later.
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _logger.LogWarning("The preview is not responding ({Reason}). Waiting for it.", e.Reason);
            return;
        }

        // Everything WebView2 is willing to say about it, because it will not be asked
        // twice. There is no managed exception behind any of this - the process that died
        // was not this one, so nothing was thrown here and there is no stack to catch.
        //
        // The exit code is the part worth reading, and it is read in hex: 0xC0000005 is an
        // access violation, 0xC0000409 a corrupted stack, and 0xFFFFFFFF or 0x1 is not a
        // crash at all but something outside the app ending the process on purpose - Task
        // Manager, a Stop-Process, a killed debug run. Reason does not separate those; it
        // comes back "Unexpected" for every one of them, which is how a real crash and a
        // deliberate kill used to write the same line in this log.
        //
        // The dump folder is the rest of the answer. WebView2 runs Crashpad and has already
        // written the native stack there by the time this line is logged.
        _logger.LogError(
            "WebView process failed: {Kind} ({Reason}), exit code 0x{ExitCode:X8}, process {Process}. "
            + "Crash dumps: {FailureReportFolder}",
            e.ProcessFailedKind,
            e.Reason,
            e.ExitCode,
            string.IsNullOrWhiteSpace(e.ProcessDescription) ? "browser" : e.ProcessDescription,
            _failureReportFolder ?? "(unknown)");

        switch (e.ProcessFailedKind)
        {
            // The whole WebView went with it, this control included. Every message sent
            // from here on lands nowhere, and only a new control brings the panes back.
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                BeginRecovery(rebuild: true);
                break;

            // The control outlived the page. Reloading it is enough.
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                BeginRecovery(rebuild: false);
                break;

            // GPU, utility, sandbox helper, plugin and iframe renderer processes. WebView2
            // restarts these itself and the panes carry on drawing, so IsReady is left
            // alone on purpose: clearing it would queue every message from that moment on
            // and leave the window ignoring the user over something already fixed.
            default:
                break;
        }
    }

    /// <summary>Starts one attempt at getting the preview back, unless one is already running.</summary>
    private void BeginRecovery(bool rebuild)
    {
        IsReady = false;

        // Whatever was queued for the dead page is stale. Coming back ends in the view
        // model pushing the whole of the app's state at the new page, so replaying the
        // backlog would only duplicate it - and keeping it would grow without limit if the
        // preview never came back at all. That unbounded queue is what a blank pane was
        // made of: the window went on accepting Select All and Find for hours and filed
        // every one of them behind a page that no longer existed.
        _pending.Clear();

        // Everything sent before this point is gone with the page, and the next one starts
        // with nothing. See PageGeneration.
        PageGeneration++;

        if (_disposed || _recovering || _abandoned)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (now - _lastFailure > UnrelatedAfter)
        {
            _recoveryAttempts = 0;
        }

        _lastFailure = now;

        if (_recoveryAttempts >= MaxRecoveryAttempts)
        {
            _abandoned = true;

            _logger.LogError(
                "Giving up on the preview after {Attempts} attempts to restart it.",
                _recoveryAttempts);

            RecoveryFailed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _recoveryAttempts++;
        _recovering = true;

        // Off the failure callback rather than inside it: closing a control from its own
        // event asks the WebView to tear itself down while it is still talking.
        if (!_surface.DispatcherQueue.TryEnqueue(() => _ = RecoverAsync(rebuild)))
        {
            _recovering = false;
            _logger.LogError("Could not schedule the preview restart; the window has gone.");
        }
    }

    private async Task RecoverAsync(bool rebuild)
    {
        bool failed = false;

        try
        {
            // A moment before trying, and longer each time. A browser process that has just
            // died is usually still busy taking its children down with it.
            await Task.Delay(RecoveryDelay * _recoveryAttempts).ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            _logger.LogInformation(
                "Restarting the preview, attempt {Attempt} of {Max}.",
                _recoveryAttempts,
                MaxRecoveryAttempts);

            if (rebuild)
            {
                ReplaceWebView();
                await AttachAsync().ConfigureAwait(true);
            }
            else
            {
                _webView.Reload();
            }

            // Nothing is restored from here. The shell reports ready on its own, which
            // raises Ready, and the view model answers that by pushing the theme, the view
            // mode, the zoom and every open tab back into the new page - the same path a
            // cold start takes.
            await WaitForReadyAsync().ConfigureAwait(true);

            if (_disposed)
            {
                return;
            }

            if (IsReady)
            {
                _logger.LogInformation("The preview is back.");
            }
            else
            {
                _logger.LogError(
                    "The preview did not report ready within {Seconds} seconds.",
                    ReadyTimeout.TotalSeconds);

                failed = true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not restart the preview.");
            failed = true;
        }
        finally
        {
            _recovering = false;
        }

        // A control that would not come up is worth replacing outright next time, whichever
        // kind of failure started this.
        if (failed && !_disposed)
        {
            BeginRecovery(rebuild: true);
        }
    }

    /// <summary>Waits for the shell's handshake, or for <see cref="ReadyTimeout"/>.</summary>
    private async Task WaitForReadyAsync()
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + ReadyTimeout;

        while (!IsReady && !_disposed && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(true);
        }
    }

    /// <summary>Throws the dead control away and puts a fresh one in the surface panel.</summary>
    private void ReplaceWebView()
    {
        WebView2 dead = _webView;

        DetachCore(dead);
        _surface.Children.Remove(dead);

        try
        {
            dead.Close();
        }
        catch (Exception ex)
        {
            // It is being discarded either way, and a complaint from a control whose process
            // has already gone is worth no more than a line in the log.
            _logger.LogDebug(ex, "Closing the failed WebView complained.");
        }

        // The document folder is kept: it is state of this class, not of the control that
        // died, and AttachAsync subscribes the resource handler on the replacement.
        _webView = _createWebView();
        _surface.Children.Add(_webView);
    }

    private void DetachCore(WebView2 view)
    {
        if (view.CoreWebView2 is { } core)
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            core.NavigationStarting -= OnNavigationStarting;
            core.NewWindowRequested -= OnNewWindowRequested;
            core.ProcessFailed -= OnProcessFailed;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _pictureWatch.PictureChanged -= OnPictureFileChanged;
        _pictureWatch.Dispose();

        DetachCore(_webView);

        // A print stuck inside Chromium does not end with the window; see PagedPrintHost.
        PagedPrintHost.EndBrowser(_logger);
    }

    // --------------------------------------------------------------- json helpers

    private static string ReadString(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

    /// <summary>
    /// The value, or the fallback when it is empty. For a diagram's light drawing, so a
    /// message without one still opens a window - on the screen's drawing, as it always did.
    /// </summary>
    private static string NonEmpty(string value, string fallback) =>
        value.Length > 0 ? value : fallback;

    private static int ReadInt(JsonElement payload, string name, int fallback) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int result)
                ? result
                : fallback;

    private static bool ReadBool(JsonElement payload, string name, bool fallback) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : fallback;

    /// <summary>A right-click's <c>place</c>, or null when it carries none.</summary>
    private static PreviewPlace? ReadPlace(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("place", out JsonElement place)
            || place.ValueKind != JsonValueKind.Object
            || !place.TryGetProperty("first", out JsonElement first)
            || !place.TryGetProperty("last", out JsonElement last))
        {
            return null;
        }

        return new PreviewPlace(ReadBool(place, "selection", false), Spot(first), Spot(last));

        static PreviewSpot Spot(JsonElement spot) => new(
            ReadInt(spot, "line", 0),
            ReadInt(spot, "nextLine", -1),
            ReadInt(spot, "cell", -1),
            ReadBool(spot, "code", false),
            ReadString(spot, "before"),
            ReadString(spot, "quote"),
            ReadString(spot, "after"));
    }

    /// <summary>A bookmark report's <c>marks</c>: one per entry with an id and a line, the rest skipped.</summary>
    private static List<Bookmark> ReadBookmarks(JsonElement payload)
    {
        List<Bookmark> marks = [];

        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("marks", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return marks;
        }

        foreach (JsonElement item in items.EnumerateArray())
        {
            string id = ReadString(item, "id");
            int line = ReadInt(item, "line", 0);

            if (id.Length > 0 && line > 0)
            {
                marks.Add(new Bookmark(id, line, ReadString(item, "text"), ReadBool(item, "moved", false)));
            }
        }

        return marks;
    }

    /// <summary>
    /// Rebuilds an editing context from the shell's reply. Null when the editor had no
    /// model to report on, which the caller treats as nothing to do.
    /// </summary>
    private static EditContext? ReadEditContext(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("lines", out JsonElement lines)
            || lines.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<string> text = [];
        foreach (JsonElement line in lines.EnumerateArray())
        {
            text.Add(line.GetString() ?? string.Empty);
        }

        var selection = new TextRange(
            new TextPosition(ReadInt(payload, "startLine", 0), ReadInt(payload, "startColumn", 0)),
            new TextPosition(ReadInt(payload, "endLine", 0), ReadInt(payload, "endColumn", 0)));

        return new EditContext(
            text,
            ReadInt(payload, "firstLine", 0),
            selection,
            ReadInt(payload, "version", 0),
            Guid.TryParse(ReadString(payload, "documentId"), out Guid documentId) ? documentId : Guid.Empty);
    }

    /// <summary>
    /// Turns a URL from the preview into something worth putting on the clipboard.
    ///
    /// Relative links and images in a document resolve against the marqora.document virtual
    /// host, so what the page reports for the picture next to a paragraph is
    /// https://marqora.document/diagrams/flow.png - an address that means nothing outside
    /// this WebView. Mapping it back to the file it actually is gives the user a path they
    /// can paste. Anything else, http and mailto included, is already what they asked for.
    /// </summary>
    private string? Localize(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (_documentDirectory is null
            || !value.StartsWith(DocumentBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        string relative = value[DocumentBaseUrl.Length..];

        // A query or fragment on a local file is not part of its path.
        int cut = relative.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            relative = relative[..cut];
        }

        try
        {
            return Path.GetFullPath(Path.Combine(
                _documentDirectory,
                Uri.UnescapeDataString(relative).Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            // Not a path this machine can express; the URL is still better than nothing.
            _logger.LogDebug(ex, "Could not map {Url} back to a file path.", value);
            return value;
        }
    }

    private static double ReadDouble(JsonElement payload, string name, double fallback) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double result)
                ? result
                : fallback;
}

/// <summary>
/// Cursor position and document counts reported by the editor. <see cref="Half"/> is "top" or
/// "bottom" while the source is split - which half the line and column are from - and empty
/// otherwise.
/// </summary>
public readonly record struct EditorStats(int Line, int Column, int LineCount, int Words, int Characters, string Half);

/// <summary>Whether the active document has anything left to undo or to redo.</summary>
public readonly record struct HistoryState(bool CanUndo, bool CanRedo);
