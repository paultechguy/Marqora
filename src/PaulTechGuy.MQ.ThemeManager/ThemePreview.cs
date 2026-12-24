// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PaulTechGuy.MQ.Abstractions.Rendering;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Exporting;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>
/// A document that uses every color a theme has, drawn in the theme being looked at.
///
/// The cheatsheet window's page with other text in it: it already draws a document in whatever
/// palettes it is sent, with diagrams, math and code, and has no editor to load. Colors go to it
/// at most ten times a second while one is dragged, and the diagrams, which have to be drawn
/// again to change, wait until it stops.
/// </summary>
public sealed class ThemePreview
{
    private const string SampleFile = "theme-sample.md";

    private static readonly TimeSpan BetweenColors = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan BeforeDiagrams = TimeSpan.FromMilliseconds(400);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IWebAssetProvider _assets;
    private readonly IMarkdownRenderer _renderer;
    private readonly ILogger _logger;
    private readonly WebView2 _webView = new();
    private readonly TextBlock _notice = new()
    {
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24),
        Visibility = Visibility.Collapsed,
    };

    private readonly DispatcherQueueTimer _colors;
    private readonly DispatcherQueueTimer _diagrams;

    private (ColorTheme Theme, PaletteMode Mode)? _wanted;
    private bool _ready;
    private int _revision;

    public ThemePreview(IWebAssetProvider assets, IMarkdownRenderer renderer, ILogger<ThemePreview> logger)
    {
        _assets = assets;
        _renderer = renderer;
        _logger = logger;

        AutomationProperties.SetName(_webView, "Sample document");

        DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();

        _colors = ui.CreateTimer();
        _colors.Interval = BetweenColors;
        _colors.IsRepeating = false;
        _colors.Tick += (_, _) => Send(drawDiagrams: false);

        _diagrams = ui.CreateTimer();
        _diagrams.Interval = BeforeDiagrams;
        _diagrams.IsRepeating = false;
        _diagrams.Tick += (_, _) => Send(drawDiagrams: true);

        var root = new Grid();
        root.Children.Add(_webView);
        root.Children.Add(_notice);
        View = root;
    }

    public FrameworkElement View { get; }

    /// <summary>Starts the browser and loads the sample. Failing leaves a sentence where the preview would be.</summary>
    public async Task StartAsync()
    {
        try
        {
            if (!_assets.IsAvailable)
            {
                throw new FileNotFoundException("Missing: " + string.Join(", ", _assets.MissingAssets));
            }

            await _webView.EnsureCoreWebView2Async();

            CoreWebView2 core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping(_assets.VirtualHostName, _assets.RootDirectory, CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnMessage;
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.Equals(_assets.CheatsheetUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, e) =>
            {
                _logger.LogWarning("The preview's browser stopped: {Kind}.", e.ProcessFailedKind);

                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    _ready = false;
                    core.Reload();
                }
            };

            _webView.Source = _assets.CheatsheetUri;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The preview could not start.");
            _webView.Visibility = Visibility.Collapsed;
            _notice.Text = "The preview could not start. Themes can still be edited, checked and installed.";
            _notice.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Shows a theme. Cheap to call for every step of a drag.</summary>
    public void Show(ColorTheme theme, PaletteMode mode)
    {
        if (_wanted is { } now && ReferenceEquals(now.Theme, theme) && now.Mode == mode)
        {
            return;
        }

        _wanted = (theme, mode);

        if (!_colors.IsRunning)
        {
            _colors.Start();
        }

        // Started again each time, so it only fires once the changes stop.
        _diagrams.Stop();
        _diagrams.Start();
    }

    private void Send(bool drawDiagrams)
    {
        if (!_ready || _wanted is not { } wanted)
        {
            return;
        }

        object palettes = ColorThemePayloads.Palettes(wanted.Theme);

        Post("setTheme", new
        {
            theme = wanted.Mode.ToString(),
            accent = wanted.Mode == PaletteMode.Dark ? DocumentAccent.DarkHex : DocumentAccent.LightHex,
            accentPrint = DocumentAccent.LightHex,
            colorThemeId = "manager",
            colorTheme = palettes,
            colorThemeRevision = ++_revision,
            holdDiagrams = !drawDiagrams,
        });
    }

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(e.TryGetWebMessageAsString());

            switch (message.RootElement.GetProperty("type").GetString())
            {
                case "ready":
                    string sample = await File.ReadAllTextAsync(Path.Combine(_assets.RootDirectory, SampleFile));
                    _ready = true;
                    Send(drawDiagrams: true);
                    Post("setContent", new { html = _renderer.Render(sample).Html });
                    break;

                case "log":
                    _logger.LogWarning("From the preview: {Message}", message.RootElement.GetProperty("payload").ToString());
                    break;

                // Links, right-clicks and scrolling have nowhere to go: this is a sample.
                default:
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A message from the preview could not be handled.");
        }
    }

    private void Post(string type, object payload) =>
        _webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, payload }, Json));

    public void Close()
    {
        _ready = false;
        _colors.Stop();
        _diagrams.Stop();
        _webView.Close();
    }
}
