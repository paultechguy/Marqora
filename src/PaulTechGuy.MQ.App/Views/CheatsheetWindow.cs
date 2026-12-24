// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Abstractions.Rendering;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Exporting;
using PaulTechGuy.MQ.Themes;
using PaulTechGuy.MQ.WebRender;
using Windows.Graphics;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The floating markdown cheatsheet.
///
/// Built in code rather than XAML because there is nothing to lay out: the window is a
/// WebView showing one page. It is presented as a tool window, which is what a reference
/// palette should be — thin caption, no maximize, and out of the taskbar so it never looks
/// like a second document.
///
/// Closing it hides it instead. Rebuilding a WebView costs the better part of a second and
/// would throw away the scroll position, and the user is expected to dismiss and recall this
/// window often. <see cref="Shutdown"/> is the only path that truly closes it.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A Window's lifetime belongs to the framework; the WebView is released in "
        + "Shutdown, which the application calls as it exits.")]
public sealed partial class CheatsheetWindow : PaletteWindow
{
    /// <summary>Small enough to tuck beside an editor, large enough for a table to fit.</summary>
    private const int DefaultMinimumWidth = 360;

    private const int DefaultMinimumHeight = 320;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IWebAssetProvider _assets;
    private readonly IMarkdownRenderer _renderer;
    private readonly ISettingsService _settings;
    private readonly IThemeService _theme;
    private readonly ThemeLibrary _colorThemes;
    private readonly ILogger<CheatsheetWindow> _logger;

    /// <summary>The color theme and export theme last sent, so a settings change that touches neither sends nothing.</summary>
    private (string Screen, string Export, int Revision) _sentColorThemes;

    private readonly WebView2 _webView = new();

    /// <summary>The right-click menu, built the first time it is needed.</summary>
    private MenuFlyout? _menu;
    private MenuFlyoutItem? _copyItem;

    /// <summary>Messages raised before the page announced itself, replayed once it does.</summary>
    private readonly List<string> _pending = [];

    private bool _isReady;

    /// <summary>The print markup a print is waiting for, while one is; see RequestPrintMarkupAsync.</summary>
    private TaskCompletionSource<string?>? _printMarkup;
    private bool _isShuttingDown;

    public CheatsheetWindow(
        IWebAssetProvider assets,
        IMarkdownRenderer renderer,
        ISettingsService settings,
        IThemeService theme,
        ThemeLibrary colorThemes,
        IntPtr ownerHandle,
        ILogger<CheatsheetWindow> logger)
        : base("Cheatsheet", DefaultMinimumWidth, DefaultMinimumHeight, settings, theme, ownerHandle, logger)
    {
        _assets = assets;
        _renderer = renderer;
        _settings = settings;
        _theme = theme;
        _colorThemes = colorThemes;
        _logger = logger;

        Title = "Markdown Cheatsheet";

        // A themed background behind the WebView, so the window does not flash white on a
        // dark desktop during the moment before the page paints.
        var root = new Grid
        {
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"],
            RequestedTheme = theme.Effective == AppTheme.Dark ? ElementTheme.Dark : ElementTheme.Light,
        };

        root.Children.Add(_webView);
        Content = root;

        ConfigurePresenter();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnClosing;

        _theme.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _settings.SettingsChanged += OnSettingsChanged;
        _colorThemes.Changed += OnColorThemesChanged;
    }

    /// <summary>Where the cheatsheet was last left. See <see cref="AppSettings.CheatsheetPlacement"/>.</summary>
    protected override WindowPlacement SavedPlacement => _settings.Current.CheatsheetPlacement;

    protected override AppSettings StorePlacement(AppSettings settings, WindowPlacement placement) =>
        settings with { CheatsheetWindow = placement };

    /// <summary>
    /// Raised when the window is shown or hidden. Sourced from AppWindow rather than from
    /// the call sites, so dismissing with the close button reports itself the same way the
    /// menu command does.
    ///
    /// Named apart from Window.VisibilityChanged deliberately: that one carries WinRT event
    /// args and reports minimize and restore as well, and shadowing it would leave callers
    /// unsure which of the two they had subscribed to.
    /// </summary>
    public event EventHandler<bool>? ShownOrHidden;

    // ------------------------------------------------------------------ startup

    /// <summary>
    /// Brings the WebView up and loads the cheatsheet. Safe to call more than once; the
    /// second and later calls do nothing, so showing the window is always cheap.
    /// </summary>
    public async Task InitializeAsync(RectInt32 nearby)
    {
        RestorePlacement(nearby);

        if (_webView.CoreWebView2 is not null)
        {
            return;
        }

        if (!_assets.IsAvailable)
        {
            _logger.LogError(
                "Refusing to open the cheatsheet: missing web assets {Missing}.",
                string.Join(", ", _assets.MissingAssets));
            return;
        }

        await _webView.EnsureCoreWebView2Async();

        if (_webView.CoreWebView2 is not { } core)
        {
            // EnsureCoreWebView2Async returning without a core means the runtime failed to
            // start. The main window reports that case already, so this stays quiet.
            _logger.LogError("The cheatsheet WebView did not initialize.");
            return;
        }

        // Off, and replaced by a WinUI flyout this window shows. Chromium's own was drawn
        // by Edge, so it followed Edge's dark mode rather than the app's theme, and it
        // offered browser commands a reference page has no use for. See ShowContextMenu.
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;

        // The page is a reference document, so the browser's own find bar and reload are
        // welcome here in a way they are not over the editor.
        core.Settings.AreBrowserAcceleratorKeysEnabled = true;

#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = false;
#endif

        core.SetVirtualHostNameToFolderMapping(
            _assets.VirtualHostName,
            _assets.RootDirectory,
            CoreWebView2HostResourceAccessKind.Allow);

        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.ProcessFailed += OnProcessFailed;

        _logger.LogInformation("Opening the cheatsheet at {Uri}.", _assets.CheatsheetUri);
        _webView.Source = _assets.CheatsheetUri;
    }

    /// <summary>Reads the cheatsheet from disk and renders it through the usual pipeline.</summary>
    private async Task SendContentAsync()
    {
        string path = _assets.CheatsheetSourcePath;

        try
        {
            string markdown = await File.ReadAllTextAsync(path).ConfigureAwait(true);
            RenderedMarkdown rendered = _renderer.Render(markdown);

            Send("setContent", new { html = rendered.Html });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not read the cheatsheet at {Path}.", path);

            Send("setContent", new
            {
                html = "<div class=\"mq-render-error\" role=\"alert\"><strong>The cheatsheet could not be "
                    + "loaded.</strong><p>Run build/Get-WebAssets.ps1 and restart Marqora.</p></div>",
            });
        }
    }

    // ------------------------------------------------------------------- bridge

    private void Send(string type, object payload)
    {
        string json = JsonSerializer.Serialize(new { type, payload }, JsonOptions);

        if (!_isReady || _webView.CoreWebView2 is null)
        {
            _pending.Add(json);
            return;
        }

        Post(json);
    }

    private void Post(string json)
    {
        try
        {
            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not post a message to the cheatsheet page.");
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw;

        try
        {
            raw = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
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

            JsonElement payload = root.TryGetProperty("payload", out JsonElement p) ? p : default;

            switch (typeElement.GetString())
            {
                case "ready":
                    OnPageReady();
                    break;

                case "scrolled":
                    RememberScroll(ReadInt(payload, "top"));
                    break;

                case "linkActivated":
                    OpenExternally(ReadString(payload, "url"));
                    break;

                case "contextMenu":
                    ShowContextMenu(
                        ReadInt(payload, "x"),
                        ReadInt(payload, "y"),
                        payload.ValueKind == JsonValueKind.Object
                            && payload.TryGetProperty("hasSelection", out JsonElement selected)
                            && selected.ValueKind == JsonValueKind.True);
                    break;

                case "print":
                    Print();
                    break;

                case "printHtml":
                    _printMarkup?.TrySetResult(ReadString(payload, "data"));
                    break;

                case "selectionCopied":
                    ClipboardText.Set(ReadString(payload, "text"), _logger);
                    break;

                case "log":
                    LogFromPage(payload);
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Malformed message from the cheatsheet page.");
        }
    }

    /// <summary>
    /// The page's right-click menu: reading and printing, which is all a reference page
    /// offers. A WinUI flyout rather than the browser's own, so it is the same menu as
    /// everywhere else in Marqora and takes its appearance from Themes/Menus.xaml.
    ///
    /// Built once and kept; only the Copy item changes, and only with the selection.
    /// </summary>
    private void ShowContextMenu(int x, int y, bool hasSelection)
    {
        if (_menu is null)
        {
            _menu = new MenuFlyout();

            _copyItem = new MenuFlyoutItem { Text = "Copy", KeyboardAcceleratorTextOverride = "Ctrl+C" };
            _copyItem.Click += (_, _) => Send("requestSelection", new { });

            var selectAll = new MenuFlyoutItem { Text = "Select All", KeyboardAcceleratorTextOverride = "Ctrl+A" };
            selectAll.Click += (_, _) => Send("selectAll", new { });

            var print = new MenuFlyoutItem { Text = "Print...", KeyboardAcceleratorTextOverride = "Ctrl+P" };
            print.Click += (_, _) => Print();

            _menu.Items.Add(_copyItem);
            _menu.Items.Add(selectAll);
            _menu.Items.Add(new MenuFlyoutSeparator());
            _menu.Items.Add(print);
        }

        if (_copyItem is not null)
        {
            _copyItem.IsEnabled = hasSelection;
        }

        _menu.ShowAt(_webView, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(x, y),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            ShowMode = FlyoutShowMode.Standard,
        });
    }

    /// <summary>
    /// Prints the cheatsheet: the print dialog, then the pages.
    ///
    /// The same two steps the preview takes, through the same dialog - see
    /// <see cref="PrintDialog"/>. Neither dialog the WebView can raise will do.
    ///
    /// Anchored to this window's own content rather than the main window's, so it opens over
    /// the cheatsheet and in the theme the cheatsheet is wearing. The page setup is the one
    /// held in preferences, so a cheatsheet prints on the paper everything else does.
    /// </summary>
    private async void Print()
    {
        try
        {
            if (_webView.CoreWebView2 is not { } core)
            {
                return;
            }

            PrintJob? job = await PrintDialog.ShowAsync(
                Content as FrameworkElement,
                _settings.Current.PdfDefaults);

            if (job is null)
            {
                return;
            }

            // The shading box is the same setting Export to PDF uses; answered here, it is
            // the answer there too.
            _settings.Update(s => s with { PdfSetup = s.PdfDefaults with { IncludeBackgrounds = job.IncludeBackgrounds } });

            // Through the paged engine, as the document's printout is (docs/Export-Alignment-
            // Plan.md, §6.6): the paper spec's type, true size, and page numbers. No cover or
            // contents - the cheatsheet has its own jump list - but the header names it.
            await PagedJobs.PrintAsync(
                WinRT.Interop.WindowNative.GetWindowHandle(this),
                _assets,
                RequestPrintMarkupAsync,
                job,
                Title,
                new PaperFurniture(null, null, HeaderAndFooter: true),
                documentAssets: null,
                _logger,
                () => WebViewPrinting.PrintAsync(core, job)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not print the cheatsheet.");
        }
    }

    /// <summary>
    /// The cheatsheet's print markup - its content with the light drawings, once every drawing
    /// is done - or null when the page does not answer in time, and the print falls back.
    /// </summary>
    private async Task<string?> RequestPrintMarkupAsync()
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _printMarkup = pending;

        try
        {
            Send("requestPrintHtml", new { });

            // Past the page's own ten-second wait for its drawings.
            Task done = await Task.WhenAny(pending.Task, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(true);

            return done == pending.Task && pending.Task.Result is { Length: > 0 } markup ? markup : null;
        }
        finally
        {
            _printMarkup = null;
        }
    }

    private void OnPageReady()
    {
        _isReady = true;

        SendTheme(_theme.Effective);
        Send("restoreScroll", new { top = _settings.Current.CheatsheetScrollTop });

        foreach (string message in _pending)
        {
            Post(message);
        }

        _pending.Clear();

        _ = SendContentAsync();
    }

    private void OnEffectiveThemeChanged(object? sender, AppTheme theme)
    {
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = theme == AppTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
        }

        ApplyTitleBarTheme(theme);

        SendTheme(theme);
    }

    /// <summary>
    /// The theme, and the teal the page is to draw with.
    ///
    /// The cheatsheet loads app.css, which names no accent of its own: the color is chosen in
    /// <see cref="AccentColors"/>, because the preview, this window and the outline row in the
    /// main window all wear it and one of them is WinUI. See WebViewPreviewHost.SetThemeAsync,
    /// which sends the same pair for the same reason - and the print shade with it, since
    /// this window prints too.
    ///
    /// The color themes ride along for the same reason again: app.css names no document colors
    /// either. The screen's theme, so the examples look the way the reader's own documents do,
    /// and the export theme for the cheatsheet's print, which is an output like any other.
    /// </summary>
    private void SendTheme(AppTheme theme)
    {
        (ColorTheme screen, ColorTheme export) = ChosenColorThemes(_settings.Current);

        _sentColorThemes = (screen.Id, export.Id, _colorThemes.Revision);

        Send(
            "setTheme",
            new
            {
                theme = theme.ToString(),
                accent = AccentColors.HexFor(theme),
                accentPrint = AccentColors.LightHex,
                colorThemeId = screen.Id,
                colorTheme = ColorThemePayloads.Palettes(screen),
                exportColorThemeId = export.Id,
                exportColorTheme = ColorThemePayloads.Palettes(export),
                colorThemeRevision = _colorThemes.Revision,
            });
    }

    /// <summary>The theme on screen and the one exports are drawn in.</summary>
    private ThemeChoice ChosenColorThemes(AppSettings settings) =>
        ThemeChoice.Resolve(_colorThemes.Current, settings.ColorTheme, settings.ExportColorTheme);

    /// <summary>One of the user's own themes was added, edited or removed.</summary>
    private void OnColorThemesChanged(object? sender, EventArgs e) => OnSettingsChanged(sender, _settings.Current);

    /// <summary>
    /// Follows a color theme or export theme the user chose, from the gallery, the View menu or
    /// Preferences. Settings rather than the preview host, because only a choice is saved: the
    /// gallery's hover previews the main window and leaves this one alone.
    /// </summary>
    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        (ColorTheme screen, ColorTheme export) = ChosenColorThemes(settings);

        if ((screen.Id, export.Id, _colorThemes.Revision) == _sentColorThemes)
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            SendTheme(_theme.Effective);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => SendTheme(_theme.Effective));
        }
    }

    private void RememberScroll(int top) =>
        _settings.Update(s => s with { CheatsheetScrollTop = top });

    private void OpenExternally(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        if (uri.Scheme is not ("http" or "https" or "mailto"))
        {
            _logger.LogInformation("Ignoring a cheatsheet link with scheme {Scheme}.", uri.Scheme);
            return;
        }

        _ = Launcher.LaunchUriAsync(uri);
    }

    private void LogFromPage(JsonElement payload)
    {
        string message = ReadString(payload, "message");
        string detail = ReadString(payload, "detail");

        switch (ReadString(payload, "level"))
        {
            case "error":
                _logger.LogError("Cheatsheet page: {Message} {Detail}", message, detail);
                break;
            case "warning":
                _logger.LogWarning("Cheatsheet page: {Message} {Detail}", message, detail);
                break;
            default:
                _logger.LogInformation("Cheatsheet page: {Message}", message);
                break;
        }
    }

    // ------------------------------------------------------------------- guards

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.Uri.StartsWith(_assets.CheatsheetUri.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _logger.LogInformation("Blocked cheatsheet navigation to {Uri}.", e.Uri);
        e.Cancel = true;

        OpenExternally(e.Uri);
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenExternally(e.Uri);
    }

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs e)
    {
        _isReady = false;
        _logger.LogError("The cheatsheet WebView failed: {Kind} ({Reason}).", e.ProcessFailedKind, e.Reason);
    }

    // ----------------------------------------------------------------- lifetime

    /// <summary>
    /// The close button hides the window rather than destroying it, so the page and its
    /// scroll position are still there the next time the user asks for the cheatsheet.
    /// </summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        args.Cancel = true;
        CapturePlacement();
        AppWindow.Hide();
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

        _theme.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _settings.SettingsChanged -= OnSettingsChanged;
        _colorThemes.Changed -= OnColorThemesChanged;
        AppWindow.Changed -= OnAppWindowChanged;

        if (_webView.CoreWebView2 is { } core)
        {
            core.WebMessageReceived -= OnWebMessageReceived;
            core.NavigationStarting -= OnNavigationStarting;
            core.NewWindowRequested -= OnNewWindowRequested;
            core.ProcessFailed -= OnProcessFailed;
        }

        _webView.Close();
        Close();
    }

    // ---------------------------------------------------------------- placement

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (args.DidVisibilityChange)
        {
            ShownOrHidden?.Invoke(this, sender.IsVisible);

            if (sender.IsVisible)
            {
                EnsureOwned();

                // The window is placed before it is shown, and CapturePlacement ignores an
                // invisible window because its bounds are not yet meaningful. Without this,
                // a cheatsheet the user never moved would have no remembered geometry.
                CapturePlacement();
            }
        }

        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        CapturePlacement();
    }

    // -------------------------------------------------------------- json helpers

    private static string ReadString(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

    private static int ReadInt(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int result)
                ? result
                : 0;
}
