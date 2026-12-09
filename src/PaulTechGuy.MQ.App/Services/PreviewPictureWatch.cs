// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Watches the picture files the preview has shown, so a picture saved in another program
/// shows there too (docs/ImagePopout-Plan.md, section 10).
///
/// A file is added the first time the preview fetches it, which is the only list that is
/// exactly right: what the preview shows, wherever the document points. One watcher per
/// folder, not per file, and none recursive. Changes are reported once the file has been
/// quiet for a moment, so a program that writes a picture in several steps raises one change,
/// not several.
///
/// Only pictures. A video or a sound is fetched the same way, but swapping one under a player
/// that is partway through it would do more harm than showing the old one.
/// </summary>
internal sealed class PreviewPictureWatch(ILogger logger) : IDisposable
{
    /// <summary>More pictures than any session shows; past it, newly shown ones go unwatched.</summary>
    private const int MaximumFiles = 2000;

    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(400);

    private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".avif", ".bmp", ".ico",
    };

    private readonly Lock _sync = new();
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileSystemWatcher> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Timer> _pending = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <summary>A watched picture changed and has settled. Raised on a pool thread, with the full path.</summary>
    public event EventHandler<string>? PictureChanged;

    /// <summary>Starts watching a file the preview has just been served, if it is a picture and not watched already.</summary>
    public void Track(string path)
    {
        if (!PictureExtensions.Contains(Path.GetExtension(path))
            || Path.GetDirectoryName(path) is not { Length: > 0 } folder)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _files.Contains(path) || _files.Count >= MaximumFiles)
            {
                return;
            }

            if (!_folders.ContainsKey(folder) && !TryWatch(folder))
            {
                return;
            }

            _files.Add(path);
        }
    }

    private bool TryWatch(string folder)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };

            watcher.Changed += OnEvent;
            watcher.Created += OnEvent;
            watcher.Renamed += OnRenamed;
            watcher.EnableRaisingEvents = true;

            _folders[folder] = watcher;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A folder that cannot be watched leaves its pictures as they were drawn, as before.
            logger.LogDebug(ex, "Could not watch {Folder} for picture changes.", folder);
            return false;
        }
    }

    private void OnEvent(object sender, FileSystemEventArgs e) => Queue(e.FullPath);

    // A program that saves by writing a new file and renaming it over the old one ends here.
    private void OnRenamed(object sender, RenamedEventArgs e) => Queue(e.FullPath);

    private void Queue(string path)
    {
        lock (_sync)
        {
            if (_disposed || !_files.Contains(path))
            {
                return;
            }

            if (_pending.Remove(path, out Timer? earlier))
            {
                earlier.Dispose();
            }

            _pending[path] = new Timer(_ => Settle(path), null, QuietPeriod, Timeout.InfiniteTimeSpan);
        }
    }

    private void Settle(string path)
    {
        lock (_sync)
        {
            if (_disposed || !_pending.Remove(path, out Timer? timer))
            {
                return;
            }

            timer.Dispose();
        }

        // Gone is not a change worth drawing: the preview keeps the last picture, as the
        // image window does, and a file that comes back raises Created.
        if (File.Exists(path))
        {
            PictureChanged?.Invoke(this, path);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            foreach (FileSystemWatcher watcher in _folders.Values)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Changed -= OnEvent;
                watcher.Created -= OnEvent;
                watcher.Renamed -= OnRenamed;
                watcher.Dispose();
            }

            foreach (Timer timer in _pending.Values)
            {
                timer.Dispose();
            }

            _folders.Clear();
            _pending.Clear();
            _files.Clear();
        }
    }
}
