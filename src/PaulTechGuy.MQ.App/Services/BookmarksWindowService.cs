// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.Views;
using Windows.Graphics;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Owns the one Bookmarks window (docs/Bookmarks-Plan.md, WP-6).
///
/// Built on first use and kept afterwards, as Find All is. Dismissing it hides it, so it comes
/// back instantly with its filter and its scroll position.
/// </summary>
public sealed class BookmarksWindowService(
    WindowContext window,
    IBookmarks bookmarks,
    ISettingsService settings,
    IThemeService theme,
    IUiDispatcher ui,
    ILoggerFactory loggerFactory,
    ILogger<BookmarksWindowService> logger) : IBookmarksWindowService
{
    private BookmarksWindow? _window;

    public void Show(IBookmarksWindowHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        try
        {
            if (_window is null)
            {
                _window = new BookmarksWindow(
                    host,
                    bookmarks,
                    () => window.Window?.Activate(),
                    settings,
                    theme,
                    ui,
                    window.WindowHandle,
                    loggerFactory.CreateLogger<BookmarksWindow>());

                logger.LogInformation("Opened the Bookmarks window.");
            }

            _window.Present(MainWindowBounds());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The Bookmarks window could not be opened.");
            _window = null;
        }
    }

    public void Shutdown()
    {
        if (_window is null)
        {
            return;
        }

        // Hidden is not closed, and WinUI keeps the process alive until every window has gone.
        logger.LogDebug("Closing the Bookmarks window as the application exits.");

        try
        {
            _window.Shutdown();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The Bookmarks window did not close cleanly.");
        }
        finally
        {
            _window = null;
        }
    }

    /// <summary>Where to put the window the first time, before it has a saved position.</summary>
    private RectInt32 MainWindowBounds() =>
        window.Window?.AppWindow is { } main
            ? new RectInt32(main.Position.X, main.Position.Y, main.Size.Width, main.Size.Height)
            : new RectInt32(120, 120, 1_400, 900);
}
