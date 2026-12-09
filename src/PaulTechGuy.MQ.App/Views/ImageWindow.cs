// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Controls;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// One picture from the preview, in a window of its own (docs/ImagePopout-Plan.md).
///
/// Built in code, like the diagram window, and like it an ordinary unowned top-level window -
/// in the taskbar and Alt+Tab, free to go behind the editor - so it derives from
/// <see cref="Window"/> rather than <see cref="PaletteWindow"/> (D2). Unlike it the view is
/// native: a picture needs an image and a little arithmetic, which opens at once and costs far
/// less per window when many are open (D1). An SVG is the one picture drawn by a web view, and
/// only drawn there - see <see cref="SvgRasterizer"/> - then shown here like any other.
///
/// The view is a scale and an offset applied to one <see cref="Image"/>. Fitting is shrink
/// only: a picture larger than the window is scaled down to fit, a smaller one is shown at its
/// real size, centered (D5). Real size is one picture pixel to one screen pixel (D17).
/// </summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "A Window's lifetime belongs to the framework; its timer stops when it closes.")]
public sealed partial class ImageWindow : Window
{
    /// <summary>The smallest the window may be, in view pixels; matches the diagram window.</summary>
    public const int MinimumWidth = 320;
    public const int MinimumHeight = 240;

    /// <summary>The info panel's width when the window has room for it beside the picture.</summary>
    private const double InfoPanelWidth = 300;

    /// <summary>Narrower than this the panel's rows wrap word by word; it covers the window instead.</summary>
    private const double InfoPanelMinimumWidth = 200;

    /// <summary>How far past real size the zoom may go.</summary>
    private const double MaximumZoom = 8;

    /// <summary>One wheel notch, as a factor.</summary>
    private const double WheelStep = 1.2;

    /// <summary>One button or key press, as a factor.</summary>
    private const double ButtonStep = 1.25;

    /// <summary>How far an arrow key pans, in view pixels.</summary>
    private const double ArrowStep = 48;

    /// <summary>
    /// Above this many pixels a picture is first decoded at screen size rather than in full:
    /// a 100-megapixel photo is hundreds of megabytes decoded, and most of it is never seen at
    /// full size. Zooming past what was decoded decodes it again in full (R3).
    /// </summary>
    private const long LargePictureArea = 24_000_000;

    private const int ScreenDecodeEdge = 4096;

    /// <summary>The longest edge an SVG is drawn at, however far it is zoomed.</summary>
    private const int MaximumSvgEdge = 8192;

    private readonly PreviewPicture _picture;
    private readonly IThemeService _theme;
    private readonly ILogger<ImageWindow> _logger;
    private readonly IFileWatcherFactory _watchers;

    /// <summary>Draws an SVG with the preview's engine; null for every other picture.</summary>
    private readonly SvgRasterizer? _rasterizer;

    /// <summary>The latest drawing asked for; an earlier one that finishes after it is dropped.</summary>
    private int _rasterRequest;

    private readonly Grid _root = new();
    private readonly PictureSurface _surface = new();
    private readonly Canvas _canvas = new();
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly CompositeTransform _transform = new();
    private readonly RectangleGeometry _clip = new();

    private readonly Border _zoomBar = new();
    private readonly TextBlock _zoomLevel = new();
    private readonly TextBlock _message = new();

    /// <summary>The message and its two file buttons, shown in place of a picture that will not decode (D18).</summary>
    private readonly StackPanel _cannotShow = new() { Spacing = 16 };
    private readonly Button _openInAppButton = new() { Content = "Open in Default App" };
    private readonly Button _showInFolderButton = new() { Content = "Show in Folder" };

    private readonly MenuFlyoutItem _copyItem = new() { Text = "Copy Image" };
    private readonly MenuFlyoutItem _openInAppItem = new() { Text = "Open in Default App" };
    private readonly MenuFlyoutItem _showInFolderItem = new() { Text = "Show in Folder" };
    private readonly MenuFlyoutItem _fitItem = new() { Text = "Fit" };
    private readonly MenuFlyoutItem _actualSizeItem = new() { Text = "Actual Size" };
    private readonly ToggleMenuFlyoutItem _infoItem = new() { Text = "Image Info" };

    /// <summary>Null for an embedded picture, which has no file to follow.</summary>
    private IFileWatcher? _watcher;

    /// <summary>The file was removed while the window was open; the last picture stays on screen.</summary>
    private bool _isDeleted;

    private bool _isClosed;
    private bool _isReloading;
    private bool _reloadAgain;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _settle;

    /// <summary>The bytes as last read: kept for a later full decode and for copying.</summary>
    private byte[]? _bytes;

    /// <summary>The picture's size in its own units: pixels, or an SVG's CSS pixels.</summary>
    private double _width;
    private double _height;

    private bool _isLoaded;

    /// <summary>What the file records about itself; see <see cref="ImageFacts"/>.</summary>
    private ImageFacts _facts = ImageFacts.Unknown;

    private DateTime? _modified;

    /// <summary>The info panel (section 4.5): a column on the right, toggled by I.</summary>
    private readonly Border _infoPanel = new();
    private readonly StackPanel _infoRows = new() { Spacing = 2 };

    /// <summary>Set for a large picture decoded at screen size; cleared once it is decoded in full.</summary>
    private bool _isReduced;

    private int _svgRasterEdge;

    /// <summary>View pixels per picture unit.</summary>
    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;

    /// <summary>True while the picture follows the window's size; any zoom clears it.</summary>
    private bool _isFitted = true;

    private bool _isPanning;
    private Point _panStart;
    private double _panFromX;
    private double _panFromY;

    public ImageWindow(
        PreviewPicture picture,
        IThemeService theme,
        IFileWatcherFactory watchers,
        ILogger<ImageWindow> logger)
    {
        _picture = picture;
        _theme = theme;
        _watchers = watchers;
        _rasterizer = picture.IsSvg ? new SvgRasterizer(logger) : null;
        _logger = logger;

        Title = picture.DisplayName;

        BuildContent();
        ConfigurePresenter();
        ApplyTheme(theme.Effective);

        _settle = DispatcherQueue.CreateTimer();
        _settle.Interval = TimeSpan.FromMilliseconds(160);
        _settle.IsRepeating = false;
        _settle.Tick += (_, _) => OnViewSettled();

        Activated += OnActivated;
        AppWindow.Closing += OnClosing;
        _theme.EffectiveThemeChanged += OnEffectiveThemeChanged;
    }

    /// <summary>What makes two double-clicks the same picture; see <see cref="PreviewPicture.Key"/>.</summary>
    public string Key => _picture.Key;

    /// <summary>Raised once the user has closed the window, so the service can forget it.</summary>
    public event EventHandler? Dismissed;

    // ------------------------------------------------------------------ loading

    /// <summary>
    /// Reads and decodes the picture. Never throws for a picture that will not decode: the
    /// window opens anyway and says so, with the file's details (D18).
    /// </summary>
    public async Task LoadAsync()
    {
        await DecodeAsync(await ReadBytesAsync().ConfigureAwait(true)).ConfigureAwait(true);

        ShowState();
        StartWatching();
    }

    /// <summary>The picture's bytes: in hand for an embedded one, read from disk for a file. Null when the file cannot be read.</summary>
    private async Task<byte[]?> ReadBytesAsync()
    {
        if (_picture.Bytes is { } bytes)
        {
            return bytes;
        }

        try
        {
            return await File.ReadAllBytesAsync(_picture.FilePath!).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogInformation(ex, "{Picture} could not be read.", _picture.DisplayName);
            return null;
        }
    }

    private async Task DecodeAsync(byte[]? bytes)
    {
        _bytes = bytes;
        _isLoaded = false;

        if (bytes is not null)
        {
            try
            {
                _isLoaded = _picture.IsSvg
                    ? await LoadSvgAsync(bytes).ConfigureAwait(true)
                    : await LoadBitmapAsync(bytes, reduced: true).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException
                or System.Runtime.InteropServices.COMException)
            {
                _logger.LogInformation(ex, "{Picture} could not be decoded.", _picture.DisplayName);
            }
        }

        ReadFacts();
    }

    /// <summary>Puts the picture, or the message saying why there is none, on screen, with its title and info.</summary>
    private void ShowState()
    {
        _image.Visibility = _isLoaded ? Visibility.Visible : Visibility.Collapsed;
        _cannotShow.Visibility = _isLoaded ? Visibility.Collapsed : Visibility.Visible;

        if (_isLoaded)
        {
            _image.Width = _width;
            _image.Height = _height;
        }
        else
        {
            _message.Text = $"Windows can't show this picture here.\n\n{_picture.DisplayName}";
            _openInAppButton.Visibility = _picture.FilePath is null ? Visibility.Collapsed : Visibility.Visible;
            _showInFolderButton.Visibility = _picture.FilePath is null ? Visibility.Collapsed : Visibility.Visible;
            _openInAppButton.IsEnabled = !_isDeleted;
        }

        Retitle();
        FillInfo();
        ArrangeInfoPanel();
    }

    private void Retitle() => Title = _isDeleted ? $"{TitleText()} (deleted)" : TitleText();

    // ------------------------------------------------------------------ following the file

    /// <summary>
    /// Watches the picture's file, so an edit saved in another program shows here (section 4.6).
    /// An embedded picture has no file and nothing is watched.
    /// </summary>
    private void StartWatching()
    {
        if (_picture.FilePath is not { } path || _watcher is not null)
        {
            return;
        }

        _watcher = _watchers.Create();
        _watcher.FileChanged += OnFileChanged;
        _watcher.FileRemoved += OnFileRemoved;
        _watcher.Watch(path);
    }

    private void StopWatching()
    {
        if (_watcher is null)
        {
            return;
        }

        _watcher.FileChanged -= OnFileChanged;
        _watcher.FileRemoved -= OnFileRemoved;
        _watcher.Dispose();
        _watcher = null;
    }

    // The watcher reports on a pool thread; everything it changes belongs to this window's.
    private void OnFileChanged(object? sender, string path) =>
        DispatcherQueue.TryEnqueue(() => _ = ReloadAsync());

    private void OnFileRemoved(object? sender, string path) =>
        DispatcherQueue.TryEnqueue(MarkDeleted);

    /// <summary>
    /// The file is gone. The window keeps the last picture it had, says so in its title, and
    /// grays Open in Default App; the folder link still opens the folder, if that is still there.
    /// </summary>
    private void MarkDeleted()
    {
        if (_isClosed || _isDeleted)
        {
            return;
        }

        _logger.LogInformation("{Picture} was deleted while its window was open.", _picture.DisplayName);

        _isDeleted = true;
        _openInAppButton.IsEnabled = false;
        Retitle();
    }

    /// <summary>
    /// The file changed on disk. The new picture replaces the old one; the zoom and position are
    /// kept when it is the same size, and it is fitted afresh when it is not. A change arriving
    /// while one is still being read is picked up when that one finishes.
    /// </summary>
    private async Task ReloadAsync()
    {
        if (_isClosed)
        {
            return;
        }

        if (_isReloading)
        {
            _reloadAgain = true;
            return;
        }

        _isReloading = true;

        try
        {
            do
            {
                _reloadAgain = false;

                byte[]? bytes = await ReadBytesAsync().ConfigureAwait(true);

                // Still being written by whatever saved it: the watcher reports again when it settles.
                if (bytes is null || _isClosed)
                {
                    continue;
                }

                bool same = !_isDeleted && _bytes is { } current && current.AsSpan().SequenceEqual(bytes);

                _isDeleted = false;
                _openInAppButton.IsEnabled = true;

                if (same)
                {
                    Retitle();
                    continue;
                }

                double oldWidth = _width;
                double oldHeight = _height;
                bool wasLoaded = _isLoaded;

                await DecodeAsync(bytes).ConfigureAwait(true);

                if (!wasLoaded || oldWidth != _width || oldHeight != _height)
                {
                    _isFitted = true;
                }

                ShowState();

                if (_isLoaded)
                {
                    if (_isFitted)
                    {
                        _scale = FitScale;
                    }

                    ApplyView();
                }

                _logger.LogInformation("{Picture} changed on disk and was shown again.", _picture.DisplayName);
            }
            while (_reloadAgain && !_isClosed);
        }
        finally
        {
            _isReloading = false;
        }
    }

    /// <summary>
    /// What the bytes and the file say, for the title and the info panel. Read even when the
    /// picture would not decode: a window that cannot show a picture can still say what it is.
    /// </summary>
    private void ReadFacts()
    {
        _facts = _bytes is { } bytes ? ImageFactsReader.Read(bytes) : ImageFacts.Unknown;
        _modified = null;

        if (_picture.FilePath is { } path)
        {
            try
            {
                _modified = File.GetLastWriteTime(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not read when {Picture} was last changed.", _picture.DisplayName);
            }
        }
    }

    /// <summary>
    /// The page size that shows the picture at real size, in physical pixels; null when it did
    /// not load, so the window takes a default.
    /// </summary>
    /// <param name="scale">Physical pixels per view pixel on the display it opens on.</param>
    public (int Width, int Height)? PreferredClientSize(double scale)
    {
        if (!_isLoaded)
        {
            return null;
        }

        // A drawing's real size is its CSS size, which is view pixels; a picture's is its pixels.
        double factor = _picture.IsSvg ? scale : 1;

        return ((int)Math.Ceiling(_width * factor), (int)Math.Ceiling(_height * factor));
    }

    private async Task<bool> LoadBitmapAsync(byte[] bytes, bool reduced)
    {
        using var stream = await StreamOf(bytes).ConfigureAwait(true);

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

        _width = decoder.OrientedPixelWidth;
        _height = decoder.OrientedPixelHeight;

        if (_width <= 0 || _height <= 0)
        {
            return false;
        }

        var bitmap = new BitmapImage();

        _isReduced = reduced && (long)decoder.PixelWidth * decoder.PixelHeight > LargePictureArea;

        if (_isReduced)
        {
            bitmap.DecodePixelType = DecodePixelType.Physical;

            if (_width >= _height)
            {
                bitmap.DecodePixelWidth = ScreenDecodeEdge;
            }
            else
            {
                bitmap.DecodePixelHeight = ScreenDecodeEdge;
            }
        }

        stream.Seek(0);
        await bitmap.SetSourceAsync(stream);

        _image.Source = bitmap;

        return true;
    }

    /// <summary>
    /// An SVG is drawn by the preview's engine (<see cref="SvgRasterizer"/>), after every outside
    /// reference has been taken out of it, so nothing it names can be fetched (R5). Its real size
    /// is the size it declares. It is drawn first at that size on this display, and again at the
    /// size it is shown whenever the zoom settles.
    /// </summary>
    private async Task<bool> LoadSvgAsync(byte[] bytes)
    {
        string text = SvgExternalReferences.Strip(Encoding.UTF8.GetString(bytes));

        (_width, _height) = SvgDeclaredSize.Read(text);
        _svgRasterEdge = 0;

        if (_rasterizer is null || !await _rasterizer.LoadAsync(text).ConfigureAwait(true))
        {
            _logger.LogInformation("{Picture} did not load as an SVG.", _picture.DisplayName);
            return false;
        }

        double physical = _surface.XamlRoot?.RasterizationScale ?? 1;

        return await RasterizeAsync((int)Math.Ceiling(Math.Max(_width, _height) * physical)).ConfigureAwait(true);
    }

    /// <summary>
    /// Draws the SVG with its long edge at <paramref name="edge"/> pixels and shows it. The image
    /// keeps its size in view pixels, so more pixels only make it sharper. False when nothing came
    /// back; a drawing overtaken by a later one is dropped and counts as done.
    /// </summary>
    private async Task<bool> RasterizeAsync(int edge)
    {
        if (_rasterizer is null)
        {
            return false;
        }

        edge = Math.Clamp(edge, 1, MaximumSvgEdge);

        double ratio = edge / Math.Max(_width, _height);
        int request = ++_rasterRequest;

        byte[]? png = await _rasterizer.RenderAsync(
            Math.Max(1, (int)Math.Round(_width * ratio)),
            Math.Max(1, (int)Math.Round(_height * ratio))).ConfigureAwait(true);

        if (request != _rasterRequest || _isClosed)
        {
            return true;
        }

        if (png is null)
        {
            return false;
        }

        var bitmap = new BitmapImage();

        using (var stream = await StreamOf(png).ConfigureAwait(true))
        {
            await bitmap.SetSourceAsync(stream);
        }

        _image.Source = bitmap;
        _svgRasterEdge = edge;

        return true;
    }

    private static async Task<InMemoryRandomAccessStream> StreamOf(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();

        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        stream.Seek(0);

        return stream;
    }

    /// <summary>
    /// The file name, then the size and the DPI as a suffix: "shot.png - 1920 × 1080, 144 DPI".
    /// The DPI only when the file records one (R1); nothing after the name for a drawing, which
    /// has no pixel size, or for a picture whose size could not be read.
    /// </summary>
    private string TitleText()
    {
        if (_picture.IsSvg)
        {
            return _picture.DisplayName;
        }

        // The decoder's size when it decoded, which is the picture as shown - turned, if the
        // photo says to be; otherwise what the header says.
        int? width = _isLoaded ? (int)_width : _facts.ShownWidth;
        int? height = _isLoaded ? (int)_height : _facts.ShownHeight;

        if (width is not { } w || height is not { } h)
        {
            return _picture.DisplayName;
        }

        string size = string.Create(CultureInfo.CurrentCulture, $"{w} × {h}");

        return _facts.DpiText is { } dpi
            ? $"{_picture.DisplayName} - {size}, {dpi}"
            : $"{_picture.DisplayName} - {size}";
    }

    // ------------------------------------------------------------------ placing

    /// <summary>
    /// Puts the window at the cascade position with its page the size asked for, then nudges it
    /// back onto the work area if its frame took it over an edge.
    /// </summary>
    public void Place(ImageWindowPlacement placement, bool maximize)
    {
        AppWindow.Move(placement.Position);
        AppWindow.ResizeClient(placement.Client);

        RectInt32 work = placement.WorkArea;
        PointInt32 at = AppWindow.Position;
        SizeInt32 outer = AppWindow.Size;

        int x = Math.Max(work.X, Math.Min(at.X, work.X + work.Width - outer.Width));
        int y = Math.Max(work.Y, Math.Min(at.Y, work.Y + work.Height - outer.Height));

        if (x != at.X || y != at.Y)
        {
            AppWindow.Move(new PointInt32(x, y));
        }

        if (maximize)
        {
            Maximize();
        }
    }

    /// <summary>Full size, unless it is there already. A fitted picture refits as the page grows.</summary>
    public void Maximize()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter
            && presenter.State != OverlappedPresenterState.Maximized)
        {
            presenter.Maximize();
        }
    }

    /// <summary>Brings the window forward, restoring it first if it was minimized.</summary>
    public void Raise()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter
            && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        AppWindow.Show();
        Activate();
    }

    /// <summary>Closes the window without raising <see cref="Dismissed"/>, as the app exits.</summary>
    public void Shutdown()
    {
        Detach();
        Close();
    }

    private void ConfigurePresenter()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            presenter.PreferredMinimumWidth = MinimumWidth;
            presenter.PreferredMinimumHeight = MinimumHeight;
        }

        if (AppImages.HasIcon)
        {
            try
            {
                AppWindow.SetIcon(AppImages.IconPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not apply the picture window icon.");
            }
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        // Caption colors set before a window is first shown do not always survive it, so they
        // go again here; and the keys need somewhere to land.
        WindowChrome.ApplyTitleBarTheme(AppWindow.TitleBar, _theme.Effective);
        _surface.Focus(FocusState.Programmatic);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        Detach();
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private void Detach()
    {
        _isClosed = true;
        StopWatching();
        _rasterizer?.Close();
        Activated -= OnActivated;
        AppWindow.Closing -= OnClosing;
        _theme.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _settle.Stop();
    }

    // ------------------------------------------------------------------ content

    private void BuildContent()
    {
        _image.RenderTransform = _transform;
        _image.RenderTransformOrigin = new Point(0, 0);
        _canvas.Children.Add(_image);

        // Transparent rather than null, so the empty margin around a small picture still takes
        // the wheel and a drag.
        var hit = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Clip = _clip };
        hit.Children.Add(_canvas);

        hit.Children.Add(BuildCannotShow());
        _surface.ContextFlyout = BuildMenu();

        _surface.Content = hit;
        _surface.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _surface.VerticalContentAlignment = VerticalAlignment.Stretch;
        _surface.IsTabStop = true;
        _surface.UseSystemFocusVisuals = false;

        hit.SizeChanged += (_, _) => OnSurfaceSizeChanged();
        hit.PointerWheelChanged += OnWheel;
        hit.PointerPressed += OnPointerPressed;
        hit.PointerMoved += OnPointerMoved;
        hit.PointerReleased += OnPointerReleased;
        hit.PointerCaptureLost += (_, _) => EndPan();
        hit.DoubleTapped += OnDoubleTapped;
        // On the root, so the keys still work with focus in the info panel's text.
        _root.KeyDown += OnKeyDown;

        // The picture and its zoom bar on the left; the info panel, when open, on the right. The
        // picture's area shrinks to make room and a fitted picture refits to what is left.
        var stage = new Grid();
        stage.Children.Add(_surface);
        stage.Children.Add(BuildZoomBar());

        if (_rasterizer is not null)
        {
            stage.Children.Add(_rasterizer.Element);
        }

        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border panel = BuildInfoPanel();
        Grid.SetColumn(panel, 1);

        _root.Children.Add(stage);
        _root.Children.Add(panel);

        // The bar is there to be found, not to sit on the picture: it shows while the pointer is
        // over the window and fades when it leaves.
        _zoomBar.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        _root.SizeChanged += (_, _) => ArrangeInfoPanel();

        _root.PointerEntered += (_, _) => _zoomBar.Opacity = _isLoaded ? 1 : 0;
        _root.PointerExited += (_, _) => _zoomBar.Opacity = 0;

        Content = _root;
    }

    /// <summary>−, the zoom, +, Fit and 100%, in the compact chrome tier a palette's toolbar uses.</summary>
    private Border BuildZoomBar()
    {
        Button Tool(string text, string tip, Action click)
        {
            var button = new Button { Content = text, Style = MqStyles.CompactToolButton };
            ToolTipService.SetToolTip(button, tip);
            button.Click += (_, _) =>
            {
                click();
                _surface.Focus(FocusState.Programmatic);
            };

            return button;
        }

        _zoomLevel.MinWidth = 52;
        _zoomLevel.TextAlignment = TextAlignment.Center;
        _zoomLevel.VerticalAlignment = VerticalAlignment.Center;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(Tool("−", "Zoom out (Ctrl+-)", () => ZoomBy(1 / ButtonStep)));
        row.Children.Add(_zoomLevel);
        row.Children.Add(Tool("+", "Zoom in (Ctrl+=)", () => ZoomBy(ButtonStep)));
        row.Children.Add(Tool("Fit", "Fit the picture to the window (Ctrl+9)", Fit));
        row.Children.Add(Tool("100%", "Actual size (Ctrl+0)", ShowActualSize));

        _zoomBar.Child = row;
        _zoomBar.Padding = new Thickness(4);
        _zoomBar.CornerRadius = new CornerRadius(8);
        _zoomBar.BorderThickness = new Thickness(1);
        _zoomBar.HorizontalAlignment = HorizontalAlignment.Right;
        _zoomBar.VerticalAlignment = VerticalAlignment.Bottom;
        _zoomBar.Margin = new Thickness(12);

        return _zoomBar;
    }

    /// <summary>A heading with a close button, then the rows, scrolling when a photo has many.</summary>
    private Border BuildInfoPanel()
    {
        var heading = new TextBlock
        {
            Text = "Image info",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var close = new Button
        {
            Style = MqStyles.PanelButton,
            Content = new FontIcon { Glyph = "", Style = MqStyles.PanelIcon },
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        ToolTipService.SetToolTip(close, "Close (I)");
        close.Click += (_, _) => ToggleInfo();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(heading);
        header.Children.Add(close);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var scroller = new ScrollViewer
        {
            Content = _infoRows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroller, 1);

        body.Children.Add(header);
        body.Children.Add(scroller);

        _infoPanel.Child = body;
        _infoPanel.Width = InfoPanelWidth;
        _infoPanel.Padding = new Thickness(16, 12, 12, 12);
        _infoPanel.BorderThickness = new Thickness(1, 0, 0, 0);
        _infoPanel.Visibility = Visibility.Collapsed;

        return _infoPanel;
    }

    /// <summary>
    /// Fits the open panel to the window without clipping the zoom bar.
    ///
    /// The picture's area always keeps room for the bar: the panel gives up width first, down to
    /// <see cref="InfoPanelMinimumWidth"/>. When even that does not fit, there is no picture
    /// worth showing beside it, so the panel covers the whole window and the bar - which would
    /// otherwise be cut in half under it - steps aside until the window widens or the panel
    /// closes. The window is never widened to make room: that could push it off the screen and
    /// would undo a size the user chose.
    /// </summary>
    private void ArrangeInfoPanel()
    {
        bool open = _infoPanel.Visibility == Visibility.Visible;
        double room = _root.ActualWidth - (_isLoaded ? ZoomBarRoom() : 0);

        bool beside = !open || room >= InfoPanelMinimumWidth;

        Grid.SetColumn(_infoPanel, beside ? 1 : 0);
        Grid.SetColumnSpan(_infoPanel, beside ? 1 : 2);

        _infoPanel.Width = beside ? Math.Min(InfoPanelWidth, Math.Max(InfoPanelMinimumWidth, room)) : double.NaN;
        _infoPanel.HorizontalAlignment = beside ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;

        _zoomBar.Visibility = _isLoaded && beside ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The width the bar needs, margins included, measured from its row so the answer is right
    /// even while the bar itself is collapsed.
    /// </summary>
    private double ZoomBarRoom()
    {
        if (_zoomBar.Child is not UIElement row)
        {
            return 0;
        }

        row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        return row.DesiredSize.Width
            + _zoomBar.Padding.Left + _zoomBar.Padding.Right
            + _zoomBar.BorderThickness.Left + _zoomBar.BorderThickness.Right
            + _zoomBar.Margin.Left + _zoomBar.Margin.Right;
    }

    /// <summary>Opens or closes the info panel: the I key, its close button, and the menu item.</summary>
    public void ToggleInfo()
    {
        _infoPanel.Visibility = _infoPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

        ArrangeInfoPanel();

        _surface.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Fills the panel with what is known, group by group: File, Picture, Photo. A row appears
    /// only for something the file records, and a group with no rows is left out (section 2).
    /// Rebuilt when the theme changes, because its label color is written out per theme.
    /// </summary>
    private void FillInfo()
    {
        _infoRows.Children.Clear();

        var file = new List<ImageFact> { new("Name", _picture.DisplayName) };
        ImageFact? folderRow = null;

        if (_picture.FilePath is { } path && Path.GetDirectoryName(path) is { } folder)
        {
            folderRow = new ImageFact("Folder", folder);
            file.Add(folderRow);
        }

        if (Format() is { } format)
        {
            file.Add(new ImageFact("Format", format));
        }

        if (_bytes is { } bytes)
        {
            file.Add(new ImageFact("File size", FileSize(bytes.LongLength)));
        }

        if (_modified is { } modified)
        {
            file.Add(new ImageFact("Modified", modified.ToString("f", CultureInfo.CurrentCulture)));
        }

        var picture = new List<ImageFact>();

        if (Size() is { } size)
        {
            picture.Add(new ImageFact("Size", size));
        }

        if (_facts.DpiText is { } dpi)
        {
            picture.Add(new ImageFact("Resolution", dpi));
        }

        if (_facts.ColorDepth is { } depth)
        {
            picture.Add(new ImageFact("Color", depth));
        }

        if (_facts.HasTransparency is { } transparent)
        {
            picture.Add(new ImageFact("Transparency", transparent ? "Yes" : "No"));
        }

        if (_facts.Frames is { } frames)
        {
            picture.Add(new ImageFact("Frames", string.Create(CultureInfo.CurrentCulture, $"{frames} (animated)")));
        }

        AddGroup("File", file, folderRow);
        AddGroup("Picture", picture);
        AddGroup("Photo", _facts.Photo);
    }

    private string? Format() =>
        _facts.Format ?? (Path.GetExtension(_picture.FilePath ?? string.Empty) is { Length: > 1 } extension
            ? extension[1..].ToUpperInvariant()
            : null);

    private string? Size()
    {
        if (_picture.IsSvg)
        {
            return _isLoaded
                ? string.Create(CultureInfo.CurrentCulture, $"{_width:0.#} × {_height:0.#} (declared size)")
                : null;
        }

        int? width = _isLoaded ? (int)_width : _facts.ShownWidth;
        int? height = _isLoaded ? (int)_height : _facts.ShownHeight;

        return width is { } w && height is { } h
            ? string.Create(CultureInfo.CurrentCulture, $"{w} × {h} pixels")
            : null;
    }

    private static string FileSize(long bytes)
    {
        string exact = string.Create(CultureInfo.CurrentCulture, $"{bytes:N0} bytes");

        return bytes switch
        {
            < 1024 => exact,
            < 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:0.#} KB ({exact})"),
            _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024):0.#} MB ({exact})"),
        };
    }

    /// <summary>
    /// A small heading, then each fact as a muted label over its selectable value - except the
    /// folder, which is a link that shows the picture in File Explorer.
    /// </summary>
    private void AddGroup(string title, IReadOnlyList<ImageFact> facts, ImageFact? folderRow = null)
    {
        if (facts.Count == 0)
        {
            return;
        }

        bool dark = _theme.Effective == AppTheme.Dark;
        var muted = new SolidColorBrush(dark ? WindowChrome.Rgb(0xA8, 0xA8, 0xA8) : WindowChrome.Rgb(0x5C, 0x5C, 0x5C));

        _infoRows.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, _infoRows.Children.Count == 0 ? 0 : 14, 0, 4),
        });

        foreach (ImageFact fact in facts)
        {
            _infoRows.Children.Add(new TextBlock
            {
                Text = fact.Label,
                FontSize = 12,
                Foreground = muted,
                Margin = new Thickness(0, 4, 0, 0),
            });

            if (ReferenceEquals(fact, folderRow))
            {
                _infoRows.Children.Add(FolderLink(fact.Value));
                continue;
            }

            _infoRows.Children.Add(new TextBlock
            {
                Text = fact.Value,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            });
        }
    }

    /// <summary>
    /// The folder as a link, in the Link tier the main window uses for a path. A click opens File
    /// Explorer with the picture selected, or the folder alone if the picture has since gone.
    /// </summary>
    private HandCursorButton FolderLink(string folder)
    {
        var link = new HandCursorButton
        {
            Style = MqStyles.PathLink,
            Content = new TextBlock { Text = folder, TextWrapping = TextWrapping.Wrap },
        };

        ToolTipService.SetToolTip(link, "Show in File Explorer");
        link.Click += (_, _) => ShowInFolder();

        return link;
    }

    /// <summary>Opens File Explorer on the picture. Shared with the right-click menu's Show in Folder.</summary>
    private void ShowInFolder()
    {
        if (_picture.FilePath is not { } path)
        {
            return;
        }

        try
        {
            if (!Explorer.Reveal(path))
            {
                _logger.LogInformation("The folder {Picture} was in is no longer there.", _picture.DisplayName);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open File Explorer for {Picture}.", _picture.DisplayName);
        }
    }

    /// <summary>
    /// What stands in for a picture Windows cannot decode (D18): the message, then Open in
    /// Default App and Show in Folder, so the reader can still get at it. Neither button commits
    /// anything, so neither carries the accent. Both are hidden for an embedded picture, which
    /// has no file.
    /// </summary>
    private StackPanel BuildCannotShow()
    {
        _message.TextWrapping = TextWrapping.Wrap;
        _message.TextAlignment = TextAlignment.Center;

        _openInAppButton.Style = MqStyles.CommandButton;
        _showInFolderButton.Style = MqStyles.CommandButton;
        _openInAppButton.Click += (_, _) => OpenInDefaultApp();
        _showInFolderButton.Click += (_, _) => ShowInFolder();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = MqStyles.ButtonGroupSpacing,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        buttons.Children.Add(_openInAppButton);
        buttons.Children.Add(_showInFolderButton);

        _cannotShow.HorizontalAlignment = HorizontalAlignment.Center;
        _cannotShow.VerticalAlignment = VerticalAlignment.Center;
        _cannotShow.Margin = new Thickness(24);
        _cannotShow.Visibility = Visibility.Collapsed;
        _cannotShow.Children.Add(_message);
        _cannotShow.Children.Add(buttons);

        return _cannotShow;
    }

    /// <summary>
    /// The window's right-click menu (section 2). Nothing on it writes: the picture's file is
    /// only ever read, copied or handed to another program.
    /// </summary>
    private MenuFlyout BuildMenu()
    {
        _copyItem.Click += (_, _) => _ = CopyImageAsync();
        _openInAppItem.Click += (_, _) => OpenInDefaultApp();
        _showInFolderItem.Click += (_, _) => ShowInFolder();
        _fitItem.Click += (_, _) => Fit();
        _actualSizeItem.Click += (_, _) => ShowActualSize();
        _infoItem.Click += (_, _) => ToggleInfo();

        // Text only: the keys are handled by the window's own KeyDown, and a second binding
        // here would fire them twice.
        _fitItem.KeyboardAcceleratorTextOverride = "Ctrl+9";
        _actualSizeItem.KeyboardAcceleratorTextOverride = "Ctrl+0";
        _infoItem.KeyboardAcceleratorTextOverride = "I";

        var menu = new MenuFlyout();
        menu.Items.Add(_copyItem);
        menu.Items.Add(_openInAppItem);
        menu.Items.Add(_showInFolderItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_fitItem);
        menu.Items.Add(_actualSizeItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_infoItem);

        menu.Opening += (_, _) => UpdateMenu();

        return menu;
    }

    /// <summary>
    /// Each item as it stands when the menu opens: the file items are not offered for an
    /// embedded picture, Open in Default App grays once the file is deleted, and the picture
    /// items gray when there is no picture on screen.
    /// </summary>
    private void UpdateMenu()
    {
        bool hasFile = _picture.FilePath is not null;
        Visibility fileItems = hasFile ? Visibility.Visible : Visibility.Collapsed;

        _openInAppItem.Visibility = fileItems;
        _showInFolderItem.Visibility = fileItems;
        _openInAppItem.IsEnabled = !_isDeleted;

        _copyItem.IsEnabled = _isLoaded;
        _fitItem.IsEnabled = _isLoaded;
        _actualSizeItem.IsEnabled = _isLoaded;
        _infoItem.IsChecked = _infoPanel.Visibility == Visibility.Visible;
    }

    /// <summary>
    /// Hands the file to whichever program Windows opens it with. A type with nothing registered
    /// shows the file in its folder instead, as the main window does for a local link.
    /// </summary>
    private void OpenInDefaultApp()
    {
        if (_picture.FilePath is not { } path || _isDeleted)
        {
            return;
        }

        try
        {
            Explorer.Launch(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Picture} with its default app.", _picture.DisplayName);
            ShowInFolder();
        }
    }

    // ------------------------------------------------------------------ copying

    /// <summary>
    /// Puts the picture on the clipboard as one bitmap, on white, through the same path a copied
    /// diagram takes (<see cref="ClipboardImage.SetAsync"/>): a copy is output, and output is
    /// light. A photo is turned the way it is shown. An SVG has no pixels of its own, so it is
    /// drawn at the size it is shown in the window.
    /// </summary>
    private async Task CopyImageAsync()
    {
        if (!_isLoaded || _bytes is not { } bytes)
        {
            return;
        }

        try
        {
            byte[]? png = _picture.IsSvg
                ? await RenderShownSvgAsync().ConfigureAwait(true)
                : await WicImaging.EncodeAsync(bytes, maxWidth: null, mustReencode: true, _logger).ConfigureAwait(true);

            if (!await ClipboardImage.SetAsync(png, _logger).ConfigureAwait(true))
            {
                _logger.LogWarning("{Picture} could not be put on the clipboard.", _picture.DisplayName);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException
            or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not copy {Picture}.", _picture.DisplayName);
        }
    }

    /// <summary>The longest edge a copied SVG is drawn at, however far it is zoomed in.</summary>
    private const int MaximumCopyEdge = 8192;

    /// <summary>
    /// The SVG as the window shows it, at its displayed size in physical pixels, as PNG. The
    /// whole picture, not only the part in view.
    /// </summary>
    private async Task<byte[]?> RenderShownSvgAsync()
    {
        double physical = _surface.XamlRoot?.RasterizationScale ?? 1;
        double width = _width * _scale * physical;
        double height = _height * _scale * physical;
        double shrink = Math.Min(1, MaximumCopyEdge / Math.Max(width, height));

        int pixelWidth = Math.Max(1, (int)Math.Round(width * shrink));
        int pixelHeight = Math.Max(1, (int)Math.Round(height * shrink));

        return _rasterizer is null
            ? null
            : await _rasterizer.RenderAsync(pixelWidth, pixelHeight).ConfigureAwait(true);
    }

    private void OnEffectiveThemeChanged(object? sender, AppTheme theme) => ApplyTheme(theme);

    /// <summary>
    /// The page and caption follow Light/Dark; the picture is shown as it is. Colors written out,
    /// never looked up in code: see <see cref="WindowChrome.SurfaceBrush"/>.
    /// </summary>
    private void ApplyTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;

        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _root.Background = WindowChrome.SurfaceBrush(theme);

        _zoomBar.Background = new SolidColorBrush(dark ? WindowChrome.Rgb(0x2B, 0x2B, 0x2B) : WindowChrome.Rgb(0xFF, 0xFF, 0xFF));
        _zoomBar.BorderBrush = new SolidColorBrush(dark ? WindowChrome.Rgb(0x3A, 0x3A, 0x3A) : WindowChrome.Rgb(0xE1, 0xE1, 0xE1));

        _infoPanel.Background = new SolidColorBrush(dark ? WindowChrome.Rgb(0x27, 0x27, 0x27) : WindowChrome.Rgb(0xFB, 0xFB, 0xFB));
        _infoPanel.BorderBrush = new SolidColorBrush(dark ? WindowChrome.Rgb(0x3A, 0x3A, 0x3A) : WindowChrome.Rgb(0xE1, 0xE1, 0xE1));
        FillInfo();

        WindowChrome.ApplyTitleBarTheme(AppWindow.TitleBar, theme);
    }

    // ------------------------------------------------------------------ the view

    /// <summary>View pixels per picture unit at real size: one picture pixel per screen pixel, or a drawing's CSS size.</summary>
    private double RealScale =>
        _picture.IsSvg || _surface.XamlRoot is not { } root || root.RasterizationScale <= 0
            ? 1
            : 1 / root.RasterizationScale;

    private double ViewWidth => Math.Max(1, _surface.ActualWidth);

    private double ViewHeight => Math.Max(1, _surface.ActualHeight);

    /// <summary>Shrink only: the scale that fits, but never past real size (D5).</summary>
    private double FitScale =>
        Math.Min(RealScale, Math.Min(ViewWidth / _width, ViewHeight / _height));

    private double MaximumScale => Math.Max(FitScale, RealScale * MaximumZoom);

    private bool CanPan =>
        _isLoaded && (_width * _scale > ViewWidth + 0.5 || _height * _scale > ViewHeight + 0.5);

    private void OnSurfaceSizeChanged()
    {
        _clip.Rect = new Rect(0, 0, ViewWidth, ViewHeight);

        if (!_isLoaded)
        {
            return;
        }

        // A fitted picture follows the window; a chosen zoom is kept, and only re-centered or
        // kept in bounds (section 2).
        if (_isFitted)
        {
            _scale = FitScale;
        }

        ApplyView();
    }

    private void Fit()
    {
        if (!_isLoaded)
        {
            return;
        }

        _isFitted = true;
        _scale = FitScale;
        ApplyView();
    }

    /// <summary>Real size, keeping <paramref name="at"/> where it is; the middle of the window when null.</summary>
    private void ActualSize(Point? at) => ZoomTo(RealScale, at);

    /// <summary>
    /// Actual Size asked for by name - Ctrl+0, the 100% button, the menu item - rather than the
    /// double-click, which only flips the zoom at the point clicked: the picture goes to real size
    /// and the window grows so as much of it as the screen allows is in view.
    /// </summary>
    private void ShowActualSize()
    {
        if (!_isLoaded)
        {
            return;
        }

        ActualSize(null);
        GrowToActualSize();
    }

    /// <summary>
    /// Grows the window, never shrinks it, until the picture fits at real size - the info panel
    /// included when it is open. Only as far as the screen's work area, moving left or up when
    /// growing in place would run off it; a picture larger than the screen still pans. A
    /// maximized or minimized window is left as it is. Nothing else resizes the window: once it
    /// is open, this is the one time the window changes size without the user dragging it.
    /// </summary>
    private void GrowToActualSize()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }
            || _surface.XamlRoot is not { } root
            || root.RasterizationScale <= 0)
        {
            return;
        }

        double physical = root.RasterizationScale;

        // The picture at real size, in physical pixels, plus the panel when it sits beside it.
        double pictureWidth = _width * RealScale * physical;
        double pictureHeight = _height * RealScale * physical;
        double panel = _infoPanel.Visibility == Visibility.Visible ? InfoPanelWidth * physical : 0;

        SizeInt32 client = AppWindow.ClientSize;
        SizeInt32 outer = AppWindow.Size;
        int frameWidth = outer.Width - client.Width;
        int frameHeight = outer.Height - client.Height;

        RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

        int width = Math.Min(
            Math.Max(client.Width, (int)Math.Ceiling(pictureWidth + panel)),
            work.Width - frameWidth);
        int height = Math.Min(
            Math.Max(client.Height, (int)Math.Ceiling(pictureHeight)),
            work.Height - frameHeight);

        if (width <= client.Width && height <= client.Height)
        {
            return;
        }

        int outerWidth = width + frameWidth;
        int outerHeight = height + frameHeight;

        PointInt32 at = AppWindow.Position;
        int x = Math.Max(work.X, Math.Min(at.X, work.X + work.Width - outerWidth));
        int y = Math.Max(work.Y, Math.Min(at.Y, work.Y + work.Height - outerHeight));

        AppWindow.MoveAndResize(new RectInt32(x, y, outerWidth, outerHeight));
    }

    private void ZoomBy(double factor) => ZoomTo(_scale * factor, null);

    /// <summary>
    /// Zooms so that the picture point under <paramref name="at"/> stays under it - the point
    /// under the mouse for the wheel, the window's middle for a button or key.
    /// </summary>
    private void ZoomTo(double scale, Point? at)
    {
        if (!_isLoaded)
        {
            return;
        }

        double target = Math.Clamp(scale, FitScale, MaximumScale);
        Point anchor = at ?? new Point(ViewWidth / 2, ViewHeight / 2);

        double ratio = target / _scale;

        _offsetX = anchor.X - ((anchor.X - _offsetX) * ratio);
        _offsetY = anchor.Y - ((anchor.Y - _offsetY) * ratio);
        _scale = target;

        // Zoomed all the way out is fitted again, and follows the window from then on.
        _isFitted = Math.Abs(_scale - FitScale) < 1e-9;

        ApplyView();
    }

    private void PanBy(double dx, double dy)
    {
        _offsetX += dx;
        _offsetY += dy;
        ApplyView();
    }

    /// <summary>
    /// Keeps the picture in bounds and puts it on screen. Along an axis the picture is narrower
    /// than the window it is centered; wider, it may not be dragged to show empty page past
    /// either edge.
    /// </summary>
    private void ApplyView()
    {
        double shownWidth = _width * _scale;
        double shownHeight = _height * _scale;

        _offsetX = shownWidth <= ViewWidth
            ? (ViewWidth - shownWidth) / 2
            : Math.Clamp(_offsetX, ViewWidth - shownWidth, 0);

        _offsetY = shownHeight <= ViewHeight
            ? (ViewHeight - shownHeight) / 2
            : Math.Clamp(_offsetY, ViewHeight - shownHeight, 0);

        _transform.ScaleX = _scale;
        _transform.ScaleY = _scale;
        _transform.TranslateX = _offsetX;
        _transform.TranslateY = _offsetY;

        _zoomLevel.Text = string.Create(CultureInfo.CurrentCulture, $"{_scale / RealScale * 100:0}%");

        _surface.UseCursor(_isPanning
            ? InputSystemCursorShape.SizeAll
            : CanPan ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);

        _settle.Stop();
        _settle.Start();
    }

    /// <summary>
    /// Once the zoom stops moving, draws the picture sharply at it: an SVG is rasterized again at
    /// the size it is shown, and a large picture decoded at screen size is decoded in full once
    /// it is shown bigger than that.
    /// </summary>
    private void OnViewSettled()
    {
        double physical = (_surface.XamlRoot?.RasterizationScale ?? 1) * _scale;

        if (_picture.IsSvg)
        {
            int edge = (int)Math.Min(MaximumSvgEdge, Math.Ceiling(Math.Max(_width, _height) * physical));

            if (_isLoaded && edge > 0 && Math.Abs(edge - _svgRasterEdge) > 2)
            {
                _ = RasterizeAsync(edge);
            }

            return;
        }

        if (_isReduced && _bytes is { } bytes && Math.Max(_width, _height) * physical > ScreenDecodeEdge * 1.05)
        {
            _isReduced = false;
            _ = DecodeInFullAsync(bytes);
        }
    }

    private async Task DecodeInFullAsync(byte[] bytes)
    {
        try
        {
            await LoadBitmapAsync(bytes, reduced: false).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            _logger.LogInformation(ex, "{Picture} could not be decoded in full; keeping the screen-size copy.", _picture.DisplayName);
        }
    }

    // ------------------------------------------------------------------ input

    /// <summary>The wheel zooms toward the pointer, Ctrl or not; a tilt wheel pans sideways (section 2).</summary>
    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(_surface);
        int delta = point.Properties.MouseWheelDelta;

        if (delta == 0)
        {
            return;
        }

        e.Handled = true;

        if (point.Properties.IsHorizontalMouseWheel)
        {
            PanBy(-delta / 2.0, 0);
            return;
        }

        ZoomTo(_scale * Math.Pow(WheelStep, delta / 120.0), point.Position);
    }

    /// <summary>The left or middle button drags the picture when there is more of it than window.</summary>
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(_surface);

        _surface.Focus(FocusState.Pointer);

        if (!CanPan || !(point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed))
        {
            return;
        }

        if (sender is UIElement element && element.CapturePointer(e.Pointer))
        {
            _isPanning = true;
            _panStart = point.Position;
            _panFromX = _offsetX;
            _panFromY = _offsetY;
            _surface.UseCursor(InputSystemCursorShape.SizeAll);
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        Point now = e.GetCurrentPoint(_surface).Position;

        _offsetX = _panFromX + (now.X - _panStart.X);
        _offsetY = _panFromY + (now.Y - _panStart.Y);
        ApplyView();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isPanning && sender is UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }

        EndPan();
    }

    private void EndPan()
    {
        if (!_isPanning)
        {
            return;
        }

        _isPanning = false;
        ApplyView();
    }

    /// <summary>Fitted, a double-click shows real size at the spot clicked; otherwise it fits again.</summary>
    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_isLoaded)
        {
            return;
        }

        e.Handled = true;

        if (_isFitted && Math.Abs(FitScale - RealScale) > 1e-9)
        {
            ActualSize(e.GetPosition(_surface));
        }
        else
        {
            Fit();
        }
    }

    /// <summary>Ctrl+= and Ctrl+- zoom, Ctrl+0 is real size, Ctrl+9 or F fits, the arrows pan, I opens and closes the info panel and Escape closes it.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        bool handled = true;

        switch (e.Key)
        {
            case VirtualKey.Add or (VirtualKey)187 when ctrl: // Ctrl+= and the keypad's +
                ZoomBy(ButtonStep);
                break;

            case VirtualKey.Subtract or (VirtualKey)189 when ctrl: // Ctrl+- and the keypad's -
                ZoomBy(1 / ButtonStep);
                break;

            case VirtualKey.Number0 or VirtualKey.NumberPad0 when ctrl:
                ShowActualSize();
                break;

            case VirtualKey.Number9 or VirtualKey.NumberPad9 when ctrl:
            case VirtualKey.F when !ctrl:
                Fit();
                break;

            case VirtualKey.I when !ctrl:
                ToggleInfo();
                break;

            case VirtualKey.Escape when _infoPanel.Visibility == Visibility.Visible:
                ToggleInfo();
                break;

            case VirtualKey.Left:
                PanBy(ArrowStep, 0);
                break;

            case VirtualKey.Right:
                PanBy(-ArrowStep, 0);
                break;

            case VirtualKey.Up:
                PanBy(0, ArrowStep);
                break;

            case VirtualKey.Down:
                PanBy(0, -ArrowStep);
                break;

            default:
                handled = false;
                break;
        }

        e.Handled = handled;
    }

    /// <summary>
    /// The focusable surface the picture sits on. A subclass only because the pointer shape is a
    /// protected member: the hand says the picture can be dragged, the four-way arrow that it is.
    /// </summary>
    private sealed partial class PictureSurface : ContentControl
    {
        private InputSystemCursorShape? _shape;

        public void UseCursor(InputSystemCursorShape shape)
        {
            if (_shape == shape)
            {
                return;
            }

            _shape = shape;
            ProtectedCursor = InputSystemCursor.Create(shape);
        }
    }
}
