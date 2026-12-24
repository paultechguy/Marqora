// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Folders;
using PaulTechGuy.MQ.Repositories;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Follows the themes folder, so a theme installed or edited while Marqora is running is there
/// a moment later.
///
/// Files are read on a pool thread and the result put in force on the UI thread - and not while
/// <see cref="Held"/>, which is on for as long as an export runs. An export asks for its colors
/// more than once, and a theme that changed in the middle would leave in two sets of them.
/// </summary>
public sealed class ColorThemeWatcher(ThemeLibrary library, IUiDispatcher ui, ILogger<ColorThemeWatcher> logger) : IDisposable
{
    private readonly object _gate = new();

    private FolderTreeWatcher? _watcher;
    private bool _disposed;

    /// <summary>The newest reading not yet in force. UI thread only.</summary>
    private ThemeUpdate? _pending;

    private bool _held;

    /// <summary>While true, changes wait. Setting it false puts the newest in force. UI thread only.</summary>
    public bool Held
    {
        get => _held;
        set
        {
            _held = value;
            ApplyPending();
        }
    }

    /// <summary>
    /// Makes sure the folder is being watched. A watch can fail to start, and one whose folder
    /// was deleted never recovers, so this is asked again whenever the gallery opens; when the
    /// watch was down the folder is read too, for whatever was missed. UI thread only.
    /// </summary>
    public void EnsureWatching()
    {
        lock (_gate)
        {
            if (_disposed || _watcher is { IsWatching: true })
            {
                return;
            }
        }

        Restart();
        Take(library.Prepare());
    }

    private void Restart()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _watcher?.Dispose();
            _watcher = null;

            try
            {
                Directory.CreateDirectory(library.Folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The themes folder {Folder} could not be made.", library.Folder);
                return;
            }

            _watcher = new FolderTreeWatcher(library.Folder, watchWrites: true);
            _watcher.ChangesReady += OnChangesReady;

            if (!_watcher.IsWatching)
            {
                logger.LogWarning("The themes folder {Folder} cannot be watched; it is read when the gallery opens.", library.Folder);
            }
        }
    }

    private void OnChangesReady(object? sender, IReadOnlyList<FolderChange> changes)
    {
        // An error on the watch, which the folder being deleted is one of. It may not see
        // anything again, so it is replaced rather than trusted.
        if (changes.Any(change => change.Kind == FolderChangeKind.Rescan))
        {
            Restart();
        }

        ThemeUpdate? update = library.Prepare();

        ui.Post(() => Take(update));
    }

    /// <summary>Null as well as an update: files put back as they were cancel a change still waiting.</summary>
    private void Take(ThemeUpdate? update)
    {
        _pending = update;
        ApplyPending();
    }

    private void ApplyPending()
    {
        if (_held || _pending is not { } update)
        {
            return;
        }

        _pending = null;
        library.Apply(update);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
        }
    }
}
