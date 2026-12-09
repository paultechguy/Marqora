// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// Draws an SVG to PNG pixels with the same engine as the preview, for an image window.
///
/// Windows' own SVG drawing (<c>SvgImageSource</c>) leaves out every text element and every
/// arrowhead, which is most of a labeled diagram. Edge draws them all, and drawing with it
/// means the window shows what the preview shows. Only the drawing is done here: the window
/// still shows plain pixels in its own <see cref="Image"/>, so zooming, panning, the keys, the
/// menu and Copy Image are the same for a drawing as for a photo, and the web view never takes
/// the pointer or the keys.
///
/// Fenced from the network three times over (docs/ImagePopout-Plan.md, section 10):
/// <list type="number">
///   <item>The drawing has already had every outside reference taken out
///   (<see cref="Domain.SvgExternalReferences"/>).</item>
///   <item>It is shown as an image, not a document, and a browser lets an SVG shown as an image
///   run no script and load nothing.</item>
///   <item>Every request the web view makes is answered here: the page, its script and the
///   drawing are served from memory, and anything else is refused with a 403 before it leaves
///   the machine. The page's content policy names nothing outside its own made-up host, and
///   navigating away or opening a window is cancelled.</item>
/// </list>
/// </summary>
internal sealed class SvgRasterizer
{
    /// <summary>A host name that exists only inside this web view; nothing on it is ever fetched.</summary>
    private const string Host = "marqora.picture";

    private const string Origin = "https://" + Host + "/";

    /// <summary>How long the page has to load the drawing before the window gives up on it.</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    private const string Page =
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\">"
        + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src "
        + Origin + "picture.svg; script-src " + Origin + "raster.js\">"
        + "</head><body><script src=\"raster.js\"></script></body></html>";

    // Loads the drawing as an image, says when it is ready, and draws it at whatever size is
    // asked for. Same origin as the page, so the canvas is not tainted and can be read back.
    private const string Script = """
        'use strict';
        const picture = new Image();
        const post = (message) => chrome.webview.postMessage(message);
        picture.onload = () => post({ type: 'ready' });
        picture.onerror = () => post({ type: 'failed' });
        picture.src = 'picture.svg';
        chrome.webview.addEventListener('message', (event) => {
          const { id, width, height } = event.data;
          try {
            const canvas = document.createElement('canvas');
            canvas.width = width;
            canvas.height = height;
            canvas.getContext('2d').drawImage(picture, 0, 0, width, height);
            post({ type: 'png', id, data: canvas.toDataURL('image/png') });
          } catch (error) {
            post({ type: 'png', id, data: null });
          }
        });
        """;

    private readonly ILogger _logger;
    private readonly Dictionary<int, TaskCompletionSource<byte[]?>> _renders = [];

    private WebView2? _webView;
    private byte[] _svg = [];
    private TaskCompletionSource<bool>? _loading;
    private int _nextId;

    public SvgRasterizer(ILogger logger) => _logger = logger;

    /// <summary>
    /// The web view, to be put in the window's tree: it has to be there to start, though it
    /// is one pixel, invisible, and takes neither the pointer nor focus.
    /// </summary>
    public FrameworkElement Element => _webView ??= new WebView2
    {
        Width = 1,
        Height = 1,
        Opacity = 0,
        IsHitTestVisible = false,
        IsTabStop = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    /// <summary>
    /// Loads a drawing, already stripped of outside references. False when the engine could
    /// not start or the drawing would not load, which the window treats as "cannot show".
    /// </summary>
    public async Task<bool> LoadAsync(string svg)
    {
        _svg = Encoding.UTF8.GetBytes(svg);

        CoreWebView2? core = await StartAsync().ConfigureAwait(true);

        if (core is null)
        {
            return false;
        }

        _loading?.TrySetResult(false);
        _loading = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // The same address every time, so a reload is a fresh navigation rather than a no-op.
        core.Navigate(Origin + "index.html?v=" + (++_nextId).ToString(CultureInfo.InvariantCulture));

        Task finished = await Task.WhenAny(_loading.Task, Task.Delay(LoadTimeout)).ConfigureAwait(true);

        if (finished != _loading.Task)
        {
            _logger.LogInformation("The drawing did not load within {Timeout}.", LoadTimeout);
            return false;
        }

        return await _loading.Task.ConfigureAwait(true);
    }

    /// <summary>The loaded drawing at exactly this many pixels, as PNG; null when it could not be drawn.</summary>
    public async Task<byte[]?> RenderAsync(int pixelWidth, int pixelHeight)
    {
        if (_webView?.CoreWebView2 is not { } core)
        {
            return null;
        }

        int id = ++_nextId;
        var done = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _renders[id] = done;

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, width = pixelWidth, height = pixelHeight }));

        return await done.Task.ConfigureAwait(true);
    }

    /// <summary>Releases the web view; anything still waiting is answered with nothing.</summary>
    public void Close()
    {
        _loading?.TrySetResult(false);

        foreach (TaskCompletionSource<byte[]?> waiting in _renders.Values)
        {
            waiting.TrySetResult(null);
        }

        _renders.Clear();

        if (_webView?.CoreWebView2 is { } core)
        {
            core.WebResourceRequested -= OnWebResourceRequested;
            core.WebMessageReceived -= OnWebMessageReceived;
            core.NavigationStarting -= OnNavigationStarting;
            core.NewWindowRequested -= OnNewWindowRequested;
        }

        _webView?.Close();
    }

    private async Task<CoreWebView2?> StartAsync()
    {
        var view = (WebView2)Element;

        if (view.CoreWebView2 is { } started)
        {
            return started;
        }

        try
        {
            await view.EnsureCoreWebView2Async();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "The drawing engine for a picture window could not start.");
            return null;
        }

        if (view.CoreWebView2 is not { } core)
        {
            return null;
        }

        view.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;

        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreDevToolsEnabled = false;

        // Every request, from any context: the three files are answered from memory and the
        // rest are refused here, so nothing this web view asks for reaches the network.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;

        return core;
    }

    private void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        string path = Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out Uri? uri)
            && string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)
            ? uri.AbsolutePath
            : string.Empty;

        (byte[]? body, string type) = path switch
        {
            "/index.html" => (Encoding.UTF8.GetBytes(Page), "text/html; charset=utf-8"),
            "/raster.js" => (Encoding.UTF8.GetBytes(Script), "text/javascript; charset=utf-8"),
            "/picture.svg" => (_svg, "image/svg+xml"),
            _ => ((byte[]?)null, string.Empty),
        };

        if (body is null)
        {
            _logger.LogDebug("Refused a request from a picture window's drawing engine: {Uri}.", args.Request.Uri);
            args.Response = sender.Environment.CreateWebResourceResponse(null, 403, "Forbidden", string.Empty);
            return;
        }

        var stream = new InMemoryRandomAccessStream();

        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(body);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }

        stream.Seek(0);

        args.Response = sender.Environment.CreateWebResourceResponse(
            stream,
            200,
            "OK",
            $"Content-Type: {type}\r\nCache-Control: no-store");
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(args.WebMessageAsJson);
            JsonElement root = message.RootElement;

            switch (root.GetProperty("type").GetString())
            {
                case "ready":
                    _loading?.TrySetResult(true);
                    break;

                case "failed":
                    _loading?.TrySetResult(false);
                    break;

                case "png":
                    int id = root.GetProperty("id").GetInt32();

                    if (_renders.Remove(id, out TaskCompletionSource<byte[]?>? done))
                    {
                        done.TrySetResult(PngOf(root.GetProperty("data")));
                    }

                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException)
        {
            _logger.LogWarning(ex, "A picture window's drawing engine sent a message that could not be read.");
        }
    }

    private static byte[]? PngOf(JsonElement data)
    {
        const string Prefix = "data:image/png;base64,";

        return data.ValueKind == JsonValueKind.String
            && data.GetString() is { } url
            && url.StartsWith(Prefix, StringComparison.Ordinal)
            ? Convert.FromBase64String(url[Prefix.Length..])
            : null;
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!args.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
        {
            args.Cancel = true;
        }
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args) =>
        args.Handled = true;
}
