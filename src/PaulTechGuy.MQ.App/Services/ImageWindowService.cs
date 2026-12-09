// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Views;
using PaulTechGuy.MQ.Domain;
using Windows.Graphics;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Owns the windows pictures from the preview open in, and the rule about a second
/// double-click: the same picture - the same file, or the same bytes - raises the window
/// already showing it (docs/ImagePopout-Plan.md, D4).
/// </summary>
public sealed class ImageWindowService(
    WindowContext window,
    IThemeService theme,
    PopOutCascade cascade,
    IFileWatcherFactory watchers,
    ILoggerFactory loggerFactory,
    ILogger<ImageWindowService> logger) : IImageWindowService
{
    /// <summary>The size a window opens at when its picture could not be read.</summary>
    private const int FallbackWidth = 640;
    private const int FallbackHeight = 480;

    private readonly Dictionary<string, ImageWindow> _windows = new(StringComparer.Ordinal);

    /// <summary>
    /// Pictures whose window is still being built, so a second double-click during the moment a
    /// large picture takes to decode does not open a duplicate.
    /// </summary>
    private readonly HashSet<string> _opening = new(StringComparer.Ordinal);

    public int OpenCount => _windows.Count;

    public event EventHandler<int>? OpenCountChanged;

    public async Task ShowAsync(PreviewPicture picture, bool maximize)
    {
        ArgumentNullException.ThrowIfNull(picture);

        if (_windows.TryGetValue(picture.Key, out ImageWindow? already))
        {
            logger.LogDebug("Raising the window already showing {Picture}.", picture.DisplayName);

            // One-way, as for diagrams: maximized grows an open window, an ordinary request
            // never undoes how the user arranged one.
            if (maximize)
            {
                already.Maximize();
            }

            already.Raise();
            return;
        }

        if (!_opening.Add(picture.Key))
        {
            logger.LogDebug("Ignoring a second request for that picture; its window is opening.");
            return;
        }

        ImageWindow? opened = null;
        bool placed = false;

        try
        {
            opened = new ImageWindow(picture, theme, watchers, loggerFactory.CreateLogger<ImageWindow>());
            opened.Dismissed += OnDismissed;

            // Before placing: the window is sized to the picture, so the picture has to be read
            // first. A picture that cannot be read still gets its window, which says so (D18).
            await opened.LoadAsync().ConfigureAwait(true);

            _windows[picture.Key] = opened;

            ImageWindowPlacement placement = PlacementFor(opened);
            placed = true;

            opened.Place(placement, maximize);

            opened.Activate();

            logger.LogInformation("Opened a window for {Picture}. {Count} picture window(s) open.", picture.DisplayName, _windows.Count);
            Changed();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A picture window could not be opened.");

            if (opened is not null)
            {
                opened.Dismissed -= OnDismissed;

                if (_windows.Remove(picture.Key) && placed)
                {
                    cascade.Release();
                }

                try
                {
                    opened.Shutdown();
                }
                catch (Exception closing)
                {
                    logger.LogDebug(closing, "The half-built picture window did not close cleanly.");
                }
            }
        }
        finally
        {
            _opening.Remove(picture.Key);
        }
    }

    public void CloseAll()
    {
        if (_windows.Count == 0)
        {
            return;
        }

        logger.LogInformation("Closing {Count} picture window(s).", _windows.Count);

        // Copied first: closing raises Dismissed, which changes the dictionary being walked.
        foreach (ImageWindow open in _windows.Values.ToArray())
        {
            open.Dismissed -= OnDismissed;
            cascade.Release();

            try
            {
                open.Shutdown();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A picture window did not close cleanly.");
            }
        }

        _windows.Clear();

        Changed();
    }

    public void Shutdown() => CloseAll();

    private void OnDismissed(object? sender, EventArgs e)
    {
        if (sender is not ImageWindow closed)
        {
            return;
        }

        closed.Dismissed -= OnDismissed;

        if (_windows.Remove(closed.Key))
        {
            cascade.Release();
            logger.LogDebug("A picture window closed. {Count} still open.", _windows.Count);
            Changed();
        }
    }

    private void Changed() => OpenCountChanged?.Invoke(this, _windows.Count);

    /// <summary>
    /// Where a new window goes and how big it is: stepped down from the main window like every
    /// pop-out, with its page the picture's own size - one picture pixel to one screen pixel
    /// (D17) - but never larger than the screen it is on, and never off it.
    /// </summary>
    private ImageWindowPlacement PlacementFor(ImageWindow opened)
    {
        int offset = cascade.Take();

        AppWindow? main = window.Window?.AppWindow;

        DisplayArea area = main is not null
            ? DisplayArea.GetFromWindowId(main.Id, DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;

        RectInt32 work = area.WorkArea;
        double scale = DisplayScale.Of(window.WindowHandle);

        (int width, int height) = opened.PreferredClientSize(scale) ?? (
            (int)(FallbackWidth * scale),
            (int)(FallbackHeight * scale));

        // Room for the window's frame and caption, and a margin, inside the work area.
        int caption = (int)(40 * scale);
        int maxWidth = Math.Max(ImageWindow.MinimumWidth, work.Width - (2 * PopOutCascade.Step));
        int maxHeight = Math.Max(ImageWindow.MinimumHeight, work.Height - (2 * PopOutCascade.Step) - caption);

        var client = new SizeInt32(
            Math.Clamp(width, (int)(ImageWindow.MinimumWidth * scale), maxWidth),
            Math.Clamp(height, (int)(ImageWindow.MinimumHeight * scale), maxHeight));

        var position = main is not null
            ? new PointInt32(main.Position.X + offset, main.Position.Y + offset)
            : new PointInt32(work.X + offset, work.Y + offset);

        return new ImageWindowPlacement(position, client, work);
    }
}

/// <summary>Where an image window opens: its corner, its page size, and the screen area it must stay on.</summary>
public readonly record struct ImageWindowPlacement(PointInt32 Position, SizeInt32 Client, RectInt32 WorkArea);
