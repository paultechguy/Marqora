// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Abstractions.Repositories;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Repositories;

/// <summary>
/// Stores the bookmarks as JSON in the per-user data directory (docs/Bookmarks-Plan.md, D1, D3).
///
/// A file that will not read is moved aside to <c>bookmarks.json.corrupt</c> by the store before
/// anything is written over it, so a damaged file is never quietly replaced by an empty set.
/// </summary>
public sealed class JsonBookmarksRepository : IBookmarksRepository, IDisposable
{
    private readonly JsonFileStore<BookmarksDocument> _store;
    private readonly ILogger<JsonBookmarksRepository> _logger;

    public JsonBookmarksRepository(IAppPaths paths, ILogger<JsonBookmarksRepository> logger)
    {
        _logger = logger;
        _store = new JsonFileStore<BookmarksDocument>(
            paths.BookmarksFilePath,
            MarqoraJsonContext.Default.BookmarksDocument,
            logger);
    }

    public async Task<StoredBookmarks> LoadAsync(CancellationToken cancellationToken = default)
    {
        BookmarksDocument? document = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);

        if (document is null)
        {
            return StoredBookmarks.Empty;
        }

        if (document.SchemaVersion > BookmarksDocument.CurrentSchemaVersion)
        {
            // Written by a newer build. Read it rather than lose it, but say so in the log.
            _logger.LogInformation(
                "Bookmarks file uses schema {Found}, newer than the supported {Supported}.",
                document.SchemaVersion,
                BookmarksDocument.CurrentSchemaVersion);
        }

        var files = new List<BookmarkFile>(document.Files.Count);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (BookmarkedFileEntry file in document.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path) || !paths.Add(file.Path))
            {
                continue;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var lines = new HashSet<int>();

            // A hand-edited or damaged entry is skipped rather than allowed to put two bookmarks
            // on one line or two under one id, which everything downstream assumes never happens.
            List<Bookmark> marks =
            [
                .. (file.Marks ?? [])
                    .Where(mark => !string.IsNullOrWhiteSpace(mark.Id) && mark.Line >= 1)
                    .Where(mark => ids.Add(mark.Id) && lines.Add(mark.Line))
                    .Select(mark => new Bookmark(mark.Id, mark.Line, mark.Text ?? string.Empty, mark.Moved)),
            ];

            if (marks.Count > 0)
            {
                files.Add(new BookmarkFile(file.Path, file.Sequence, marks));
            }
        }

        long highest = files.Count == 0 ? 0 : files.Max(file => file.Sequence);
        return new StoredBookmarks(Math.Max(document.NextSequence, highest + 1), files);
    }

    public Task SaveAsync(StoredBookmarks bookmarks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bookmarks);

        var document = new BookmarksDocument
        {
            NextSequence = bookmarks.NextSequence,
            Files =
            [
                .. bookmarks.Files
                    .Where(file => file.Marks.Count > 0 && !BookmarkKeys.IsUntitled(file.Key))
                    .Select(file => new BookmarkedFileEntry
                    {
                        Path = file.Key,
                        Sequence = file.Sequence,
                        Marks =
                        [
                            .. file.Marks.Select(mark => new BookmarkEntry
                            {
                                Id = mark.Id,
                                Line = mark.Line,
                                Text = Bookmark.Cut(mark.Text),
                                Moved = mark.Moved,
                            }),
                        ],
                    }),
            ],
        };

        return _store.WriteAsync(document, cancellationToken);
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default) => _store.DeleteAsync(cancellationToken);

    /// <summary>Releases the store's write lock. Called by the DI container at shutdown.</summary>
    public void Dispose() => _store.Dispose();
}
