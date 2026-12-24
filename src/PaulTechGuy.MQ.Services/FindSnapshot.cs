// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Services;

/// <summary>One document a search looked at.</summary>
/// <param name="RowId">What its rows carry. The document's own id, or one made up for a closed file.</param>
/// <param name="Path">Null for an untitled document.</param>
/// <param name="Tab">The document as it was searched, when a tab held it.</param>
/// <param name="Stamp">The file as it was read, when no tab did.</param>
public sealed record SearchedDocument(Guid RowId, string? Path, MarkdownDocument? Tab, FileStamp? Stamp);

/// <summary>What a workspace change means for the results on screen.</summary>
/// <param name="IsStale">The rows may no longer be where they say.</param>
/// <param name="Rows">Documents whose heading should be drawn again.</param>
public sealed record FindNote(bool IsStale, IReadOnlyList<Guid> Rows)
{
    public static FindNote Nothing { get; } = new(false, []);
}

/// <summary>What a results heading says about its document now.</summary>
/// <param name="Subfolder">Where the file is below the folder searched; empty at its top, and for a search of tabs.</param>
/// <param name="DocumentId">The tab holding it, or null.</param>
/// <param name="IsGone">It was searched as a tab, and the tab has closed: its rows lead nowhere.</param>
public sealed record FindRowState(string Name, string? Path, string Subfolder, Guid? DocumentId, bool IsGone);

/// <summary>
/// What Find All's results were found in, and whether they still hold.
///
/// Results are a snapshot. This is what they are a snapshot of, kept current as tabs open, close and
/// change, so that the window can say its rows are out of date without searching again.
///
/// The text's reference is the version stamp: documents are immutable records and an edit allocates
/// a new string, so reference equality answers "has this changed?" exactly, for nothing.
///
/// A search of the tabs and a search of a folder differ in one thing. A closed tab's rows lead
/// nowhere. A closed file is still in its folder, so its rows go on working, and the file is
/// followed through being opened and closed again, each time under a new document id.
///
/// Belongs to the UI thread.
/// </summary>
public sealed class FindSnapshot
{
    private sealed class Entry
    {
        public required Guid RowId { get; init; }

        public string? Path { get; set; }

        /// <summary>The text that was searched, while a tab holds it. Null for a closed file.</summary>
        public string? Text { get; set; }

        /// <summary>
        /// The tab's document as last reported. Kept because a tab that closes is reported by id
        /// alone, and what had been saved by then decides whether the rows still hold.
        /// </summary>
        public MarkdownDocument? Tab { get; set; }

        /// <summary>The file on disk as the rows know it, while no tab holds it.</summary>
        public FileStamp? Stamp { get; set; }

        public bool IsGone { get; set; }

        public IReadOnlyList<FindMatch> Matches { get; init; } = [];
    }

    private readonly Dictionary<Guid, Entry> _byRow = [];
    private readonly Dictionary<Guid, Entry> _byTab = [];
    private readonly Dictionary<string, Entry> _byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">The folder that was searched, or null for a search of the tabs.</param>
    public FindSnapshot(
        string? folder,
        IEnumerable<SearchedDocument> searched,
        IReadOnlyList<FindDocumentMatches> matches)
    {
        ArgumentNullException.ThrowIfNull(searched);
        ArgumentNullException.ThrowIfNull(matches);

        Folder = folder;
        Dictionary<Guid, IReadOnlyList<FindMatch>> found = matches.ToDictionary(m => m.DocumentId, m => m.Matches);

        foreach (SearchedDocument document in searched)
        {
            var entry = new Entry
            {
                RowId = document.RowId,
                Path = document.Path,
                Text = document.Tab?.Text,
                Tab = document.Tab,
                Stamp = document.Stamp,
                Matches = found.GetValueOrDefault(document.RowId) ?? [],
            };

            _byRow[entry.RowId] = entry;

            if (entry.Tab is { } tab)
            {
                _byTab[tab.Id] = entry;
            }

            if (IsFolder && entry.Path is { } path)
            {
                _byPath[path] = entry;
            }
        }
    }

    /// <summary>Nothing searched yet, or nothing to show for it.</summary>
    public static FindSnapshot Empty { get; } = new(null, [], []);

    public string? Folder { get; }

    public bool IsFolder => Folder is not null;

    /// <summary>The text a tab held when it was searched, or null when it was not.</summary>
    public string? TextOf(Guid documentId) => _byTab.GetValueOrDefault(documentId)?.Text;

    public FindRowState? StateOf(Guid rowId)
    {
        if (!_byRow.TryGetValue(rowId, out Entry? entry))
        {
            return null;
        }

        string name = entry.Path is { } path ? Path.GetFileName(path) : entry.Tab?.DisplayName ?? "Untitled";

        return new FindRowState(name, entry.Path, SubfolderOf(entry.Path), entry.Tab?.Id, entry.IsGone);
    }

    /// <summary>
    /// Catches up with tabs that opened, changed or closed while the search ran. Their events came
    /// before there was a snapshot to tell.
    /// </summary>
    public bool Reconcile(IReadOnlyList<MarkdownDocument> live)
    {
        ArgumentNullException.ThrowIfNull(live);

        bool stale = false;
        HashSet<Guid> open = [.. live.Select(d => d.Id)];

        foreach (Guid id in _byTab.Keys.Where(id => !open.Contains(id)).ToList())
        {
            stale |= Closed(id).IsStale;
        }

        foreach (MarkdownDocument document in live)
        {
            if (!_byTab.TryGetValue(document.Id, out Entry? entry))
            {
                stale |= Opened(document).IsStale;
                continue;
            }

            // Renamed or saved under another name; which of the two can no longer be told, so the
            // rows are only said to be out of date.
            if (IsFolder && !SamePath(entry.Path, document.Path))
            {
                stale = true;
                Moved(entry, document);
            }

            stale |= Edited(document).IsStale;
        }

        return stale;
    }

    public FindNote Note(WorkspaceChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (change.Change == WorkspaceChange.Closed)
        {
            return Closed(change.DocumentId);
        }

        if (change.Document is not { } document)
        {
            return FindNote.Nothing;
        }

        switch (change.Change)
        {
            case WorkspaceChange.Opened:
                return Opened(document);

            case WorkspaceChange.Edited or WorkspaceChange.ReloadedFromDisk:
                return Edited(document);

            case WorkspaceChange.Saved:
                return Saved(document);

            case WorkspaceChange.Renamed when IsFolder && _byTab.TryGetValue(document.Id, out Entry? renamed):
                Moved(renamed, document);
                return new FindNote(false, [renamed.RowId]);

            default:
                if (_byTab.TryGetValue(document.Id, out Entry? entry))
                {
                    entry.Tab = document;
                }

                return FindNote.Nothing;
        }
    }

    private FindNote Opened(MarkdownDocument document)
    {
        if (!IsFolder
            || document.Path is not { } path
            || !_byPath.TryGetValue(path, out Entry? entry)
            || entry.Tab is not null)
        {
            return FindNote.Nothing;
        }

        // A different stamp alone is not a change: a file that was only touched has one too.
        bool holds = (entry.Stamp is not null && entry.Stamp == document.Stamp) || StillThere(entry.Matches, document.Text);

        entry.Tab = document;
        entry.Text = document.Text;
        _byTab[document.Id] = entry;

        return new FindNote(!holds, [entry.RowId]);
    }

    private FindNote Edited(MarkdownDocument document)
    {
        if (!_byTab.TryGetValue(document.Id, out Entry? entry))
        {
            return FindNote.Nothing;
        }

        entry.Tab = document;

        return ReferenceEquals(document.Text, entry.Text) ? FindNote.Nothing : new FindNote(true, []);
    }

    private FindNote Saved(MarkdownDocument document)
    {
        if (!IsFolder)
        {
            return FindNote.Nothing;
        }

        FindNote left = FindNote.Nothing;

        if (_byTab.TryGetValue(document.Id, out Entry? entry))
        {
            if (SamePath(entry.Path, document.Path))
            {
                entry.Tab = document;
                return FindNote.Nothing;
            }

            // Save As: the tab has gone to another file, and the one that was searched is where it
            // always was, holding what was last saved there.
            left = LetGo(document.Id, entry);
        }

        // It may have been saved over another file that was searched.
        FindNote taken = Opened(document);

        return new FindNote(left.IsStale || taken.IsStale, [.. left.Rows, .. taken.Rows]);
    }

    private FindNote Closed(Guid documentId)
    {
        if (!_byTab.TryGetValue(documentId, out Entry? entry))
        {
            return FindNote.Nothing;
        }

        if (IsFolder)
        {
            return LetGo(documentId, entry);
        }

        // Its last document is kept for the heading's name.
        _byTab.Remove(documentId);
        entry.IsGone = true;

        return new FindNote(true, [entry.RowId]);
    }

    /// <summary>The tab no longer holds this file. The rows hold if what was searched is what the file has.</summary>
    private FindNote LetGo(Guid documentId, Entry entry)
    {
        bool holds = string.Equals(entry.Text, entry.Tab?.SavedText, StringComparison.Ordinal);

        _byTab.Remove(documentId);
        entry.Stamp = entry.Tab?.Stamp;
        entry.Tab = null;
        entry.Text = null;

        return new FindNote(!holds, [entry.RowId]);
    }

    private void Moved(Entry entry, MarkdownDocument document)
    {
        if (entry.Path is { } from)
        {
            _byPath.Remove(from);
        }

        entry.Path = document.Path;
        entry.Tab = document;

        if (document.Path is { } to)
        {
            _byPath[to] = entry;
        }
    }

    private string SubfolderOf(string? path)
    {
        if (Folder is not { } folder || Path.GetDirectoryName(path) is not { } holder)
        {
            return string.Empty;
        }

        string relative = Path.GetRelativePath(folder, holder);

        return relative == "." ? string.Empty : relative;
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether every match is where it was found. Both are in line order, so one pass over the text answers.</summary>
    private static bool StillThere(IReadOnlyList<FindMatch> matches, string text)
    {
        if (matches.Count == 0)
        {
            return true;
        }

        int at = 0;
        int number = 0;
        int start = 0;

        while (at < matches.Count)
        {
            int end = start;

            while (end < text.Length && text[end] is not ('\n' or '\r'))
            {
                end++;
            }

            while (at < matches.Count && matches[at].Line == number)
            {
                if (!text.AsSpan(start, end - start).SequenceEqual(matches[at].LineText))
                {
                    return false;
                }

                at++;
            }

            if (end >= text.Length)
            {
                break;
            }

            start = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            number++;
        }

        return at == matches.Count;
    }
}
