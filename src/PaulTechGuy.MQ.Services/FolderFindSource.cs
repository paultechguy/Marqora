// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Folders;

namespace PaulTechGuy.MQ.Services;

/// <summary>
/// Feeds a folder's markdown files to Find All, one at a time.
///
/// A file open in a tab is searched as the tab has it, unsaved edits included. That is asked first,
/// so none of the reasons for passing over a file on disk ever leaves out text that is already in
/// memory. Any other file is read, handed over and let go: a match carries its own line, and a
/// large folder must not stay in memory because it was searched once.
///
/// Runs on a pool thread. <see cref="FilesSearched"/> may be read from another while it does; the
/// rest is for afterwards.
/// </summary>
public sealed class FolderFindSource(
    string folder,
    IEnumerable<MarkdownDocument> open,
    int ceiling = MarkdownFolderWalk.DefaultCeiling,
    long maximumLength = FolderFindSource.DefaultMaximumLength)
{
    public const long DefaultMaximumLength = 16 * 1024 * 1024;

    private readonly MarkdownFolderWalk _walk = new(folder, ceiling);
    private readonly Dictionary<string, MarkdownDocument> _open = ByPath(open);
    private readonly List<SearchedDocument> _searched = [];

    private int _filesSearched;
    private int _unreadable;
    private int _onlineOnly;
    private int _tooLarge;

    public string Folder => _walk.Folder;

    /// <summary>The folder was not there to be searched.</summary>
    public bool IsMissing => _walk.IsMissing;

    public int FilesSearched => Volatile.Read(ref _filesSearched);

    /// <summary>What was searched, for <see cref="FindSnapshot"/>.</summary>
    public IReadOnlyList<SearchedDocument> Searched => _searched;

    public FindCoverage Coverage => new(
        FolderPaths.NameOf(Folder),
        FilesSearched,
        _unreadable,
        _walk.UnreadableFolders,
        _onlineOnly + _walk.OnlineOnlyFolders,
        _tooLarge,
        _walk.SkippedLinks,
        _walk.IsIncomplete);

    public IEnumerable<FindDocument> Documents(CancellationToken cancellationToken = default)
    {
        foreach (WalkedFile file in _walk.Files(cancellationToken))
        {
            if (Take(file) is { } document)
            {
                Interlocked.Increment(ref _filesSearched);
                yield return document;
            }
        }
    }

    private FindDocument? Take(WalkedFile file)
    {
        if (_open.TryGetValue(file.FullPath, out MarkdownDocument? tab))
        {
            _searched.Add(new SearchedDocument(tab.Id, file.FullPath, tab, null));

            return new FindDocument(tab.Id, tab.DisplayName, file.FullPath, tab.Text);
        }

        if (file.IsOnlineOnly)
        {
            _onlineOnly++;
            return null;
        }

        if (file.Length > maximumLength)
        {
            _tooLarge++;
            return null;
        }

        try
        {
            (string text, _, FileStamp? stamp) = DocumentFileReader.Read(file.FullPath);

            // A closed file has no document id, so its rows get one of their own.
            var id = Guid.NewGuid();
            _searched.Add(new SearchedDocument(id, file.FullPath, null, stamp));

            return new FindDocument(id, Path.GetFileName(file.FullPath), file.FullPath, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unreadable++;
            return null;
        }
    }

    private static Dictionary<string, MarkdownDocument> ByPath(IEnumerable<MarkdownDocument> open)
    {
        var byPath = new Dictionary<string, MarkdownDocument>(StringComparer.OrdinalIgnoreCase);

        foreach (MarkdownDocument document in open)
        {
            if (document.Path is { } path)
            {
                byPath.TryAdd(path, document);
            }
        }

        return byPath;
    }
}
