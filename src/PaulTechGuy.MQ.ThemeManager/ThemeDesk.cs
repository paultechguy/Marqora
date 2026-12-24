// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>
/// Everything the manager does to themes, with no window in it.
///
/// An installed theme is never edited where it is: a change goes into a draft, and only a draft
/// that passes every check replaces it. Drafts are written as they are edited, one write behind
/// another and only the newest of what is waiting, so a color dragged in a picker costs a few
/// writes rather than one for each step.
/// </summary>
public sealed class ThemeDesk(ThemeCatalog builtIn, ThemeLibrary library, ThemeDraftStore store, ThemeInstaller installer) : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>Drafts by their id, as they are now: ahead of the disk while a write is waiting.</summary>
    private readonly Dictionary<string, ThemeDraft> _drafts = [];

    private readonly HashSet<string> _unsaved = [];
    private IReadOnlyList<string> _unreadable = [];

    /// <summary>The list: drafts, then the user's own, then the built-in ones, each by name.</summary>
    public IReadOnlyList<ThemeEntry> Entries { get; private set; } = [];

    /// <summary>Reads both folders again. Not for the UI thread; it may wait for a file.</summary>
    public void Refresh()
    {
        library.Reload();

        ThemeDraftList drafts = store.List();

        lock (_gate)
        {
            foreach (string gone in _drafts.Keys.Where(id => !_unsaved.Contains(id) && drafts.Drafts.All(draft => draft.DraftId != id)).ToList())
            {
                _drafts.Remove(gone);
            }

            foreach (ThemeDraft draft in drafts.Drafts.Where(draft => !_unsaved.Contains(draft.DraftId)))
            {
                _drafts[draft.DraftId] = draft;
            }

            _unreadable = drafts.Unreadable;
        }

        Rebuild();
    }

    /// <summary>What is wrong with a draft: its colors, its name, and any theme it would clash with.</summary>
    public IReadOnlyList<ThemeFinding> Check(ThemeDraft draft) =>
        [.. ThemeRules.Check(draft.Current), .. ThemeRules.CheckAgainst(draft.Current, Others(draft.Replaces))];

    /// <summary>What is wrong with a name and description, before anything is made with them.</summary>
    /// <param name="replaces">The installed theme that would be renamed, or null for a new one.</param>
    public IReadOnlyList<ThemeFinding> CheckText(string name, string description, string? replaces)
    {
        // Default's colors pass every check, so whatever is found is about the text.
        ColorTheme named = Named(builtIn.Default, name, description, replaces);

        return [.. ThemeRules.Check(named), .. ThemeRules.CheckAgainst(named, Others(replaces))];
    }

    /// <summary>A name nobody has, for a copy of <paramref name="theme"/>.</summary>
    public string NameForCopy(ColorTheme theme)
    {
        for (int number = 2; ; number++)
        {
            string suffix = $" {number}";
            string stem = theme.Name.Length + suffix.Length > ThemeNames.MaxName ? theme.Name[..(ThemeNames.MaxName - suffix.Length)].TrimEnd() : theme.Name;

            if (CheckText(stem + suffix, theme.Description, null).All(finding => finding.Rule != ThemeRule.Duplicate))
            {
                return stem + suffix;
            }
        }
    }

    /// <summary>A new theme starting from any other.</summary>
    public Task<ThemeDraft> NewFromAsync(ColorTheme theme, string name, string description) =>
        AddAsync(ThemeDraft.From(Named(theme, name, description, null)));

    /// <summary>The draft for one of the user's themes: the one already open, or a new one.</summary>
    public Task<ThemeDraft> EditAsync(ThemeEntry entry)
    {
        ColorTheme theme = entry.Theme ?? throw new InvalidOperationException("The theme has no colors to edit.");

        return DraftFor(theme.Id) is { } open ? Task.FromResult(open) : AddAsync(ThemeDraft.From(theme, theme.Id));
    }

    /// <summary>Changes the name and description, of a draft or, through its draft, of an installed theme.</summary>
    public async Task<ThemeDraft> RenameAsync(ThemeEntry entry, string name, string description)
    {
        ThemeDraft draft = entry.Draft is { } own ? Latest(own) : await EditAsync(entry).ConfigureAwait(false);

        return await ChangeAsync(draft with { Current = Named(draft.Current, name, description, draft.Replaces) }).ConfigureAwait(false);
    }

    /// <summary>Reads a file somebody wants to bring in. Nothing is made yet.</summary>
    public async Task<ThemeImport> ReadImportAsync(string path)
    {
        if (new FileInfo(path).Length > ThemeRules.MaxBytes)
        {
            return new ThemeImport(null, [ThemeRules.TooLarge], null);
        }

        ThemeCheck check = ThemeRules.CheckFile(await File.ReadAllTextAsync(path).ConfigureAwait(false));

        // A file that says something this version does not understand is not brought in with
        // that part left out: what was installed would not be what was sent.
        IReadOnlyList<ThemeFinding> refusals = [.. check.Findings.Where(finding =>
            finding.Rule == ThemeRule.File || (finding.Rule == ThemeRule.Color && ThemeSlots.Find(finding.Slot ?? string.Empty) is not { Shared: false }))];

        if (check.Theme is not { } theme || refusals.Count > 0)
        {
            return new ThemeImport(null, refusals.Count > 0 ? refusals : check.Findings, null);
        }

        ColorTheme? installed = Installed().FirstOrDefault(other =>
            other.Id == theme.Id || string.Equals(other.Name, theme.Name, StringComparison.OrdinalIgnoreCase));

        return new ThemeImport(theme, [], installed);
    }

    /// <summary>A draft of an imported theme, as a new one.</summary>
    public Task<ThemeDraft> ImportAsNewAsync(ColorTheme theme) =>
        AddAsync(ThemeDraft.From(Named(
            theme,
            CheckText(theme.Name, theme.Description, null).Any(finding => finding.Rule == ThemeRule.Duplicate) ? NameForCopy(theme) : theme.Name,
            theme.Description,
            null)));

    /// <summary>A draft that turns <paramref name="installed"/> into the imported theme.</summary>
    /// <exception cref="InvalidOperationException">The installed theme has a draft already; see <see cref="DraftFor"/>.</exception>
    public Task<ThemeDraft> ImportAsUpdateAsync(ColorTheme theme, ColorTheme installed) =>
        DraftFor(installed.Id) is null
            ? AddAsync(ThemeDraft.From(installed, installed.Id) with { Current = Named(theme, theme.Name, theme.Description, installed.Id) })
            : throw new InvalidOperationException($"\"{installed.Name}\" already has a draft.");

    /// <summary>The draft that would replace this installed theme, or null.</summary>
    public ThemeDraft? DraftFor(string installedId)
    {
        lock (_gate)
        {
            return _drafts.Values.FirstOrDefault(draft => draft.Replaces == installedId);
        }
    }

    /// <summary>Takes a changed draft in, at once, and writes it.</summary>
    /// <exception cref="IOException">It could not be written. The change is kept, and written with the next one.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public async Task<ThemeDraft> ChangeAsync(ThemeDraft draft)
    {
        lock (_gate)
        {
            _drafts[draft.DraftId] = draft;
            _unsaved.Add(draft.DraftId);
        }

        Rebuild();
        await SaveAsync().ConfigureAwait(false);

        return draft;
    }

    /// <summary>Writes whatever is waiting. Returns once it is on the disk.</summary>
    public async Task SaveAsync()
    {
        await _writing.WaitAsync().ConfigureAwait(false);

        try
        {
            while (NextUnsaved() is { } draft)
            {
                try
                {
                    await store.SaveAsync(draft).ConfigureAwait(false);
                }
                catch
                {
                    lock (_gate)
                    {
                        _unsaved.Add(draft.DraftId);
                    }

                    throw;
                }
            }
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Installs a draft, and removes it once the theme is in place.</summary>
    public async Task<ThemeInstallResult> InstallAsync(ThemeDraft draft, bool replaceChanged = false)
    {
        await SaveAsync().ConfigureAwait(false);

        ThemeInstallResult result = await installer.InstallAsync(Latest(draft), replaceChanged).ConfigureAwait(false);

        if (result.Theme is not null)
        {
            await store.RemoveAsync(draft).ConfigureAwait(false);
            Refresh();
        }

        return result;
    }

    /// <summary>Saves a copy of a theme somewhere else, whether or not it passes: it is checked where it is brought in.</summary>
    public static async Task ExportAsync(ColorTheme theme, string path)
    {
        string temporary = $"{path}.{Guid.NewGuid():n}.new";

        try
        {
            await File.WriteAllTextAsync(temporary, ThemeWriter.Write(theme)).ConfigureAwait(false);
            await FileSwap.ReplaceAsync(temporary, path).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Sends a theme or a draft to the Recycle Bin. Returns what went wrong, or null.</summary>
    public async Task<string?> DeleteAsync(ThemeEntry entry, IRecycleBin recycleBin)
    {
        if (entry.Path is not { } path)
        {
            throw new InvalidOperationException("A built-in theme can't be deleted.");
        }

        await SaveAsync().ConfigureAwait(false);

        RecycleResult result = await recycleBin.RecycleAsync(path).ConfigureAwait(false);

        Refresh();

        return result.Succeeded ? null : result.Error;
    }

    /// <summary>The draft as it is now, which may be ahead of the one a window is holding.</summary>
    private ThemeDraft Latest(ThemeDraft draft)
    {
        lock (_gate)
        {
            return _drafts.GetValueOrDefault(draft.DraftId, draft);
        }
    }

    private Task<ThemeDraft> AddAsync(ThemeDraft draft) => ChangeAsync(draft);

    private ThemeDraft? NextUnsaved()
    {
        lock (_gate)
        {
            if (_unsaved.FirstOrDefault() is not { } id)
            {
                return null;
            }

            _unsaved.Remove(id);

            return _drafts.GetValueOrDefault(id);
        }
    }

    private ColorTheme Named(ColorTheme theme, string name, string description, string? replaces)
    {
        string clean = ThemeNames.Clean(name);

        return theme with { Id = replaces ?? installer.IdFor(clean), Name = clean, Description = ThemeNames.Clean(description) };
    }

    private IEnumerable<ColorTheme> Others(string? replaces) => library.Current.Themes.Where(theme => theme.Id != replaces);

    /// <summary>The user's themes that can be opened, in use or refused.</summary>
    private IEnumerable<ColorTheme> Installed() =>
        library.Refused.Select(refused => refused.Theme).OfType<ColorTheme>()
            .Concat(library.Current.Themes.Where(theme => library.Current.IsUserTheme(theme.Id)))
            .DistinctBy(theme => theme.Id);

    private void Rebuild()
    {
        ThemeDraft[] drafts;
        IReadOnlyList<string> unreadable;

        lock (_gate)
        {
            drafts = [.. _drafts.Values];
            unreadable = _unreadable;
        }

        IReadOnlyList<RefusedTheme> refused = library.Refused;
        HashSet<string> refusedIds = [.. refused.Select(theme => theme.Id)];

        Entries =
        [
            .. ByName(
                drafts.Select(draft => new ThemeEntry(ThemeEntryKind.Draft, draft.Current.Name, draft.Current, store.PathFor(draft), draft, Check(draft)))
                    .Concat(unreadable.Select(path => Damaged(ThemeEntryKind.Draft, path, [])))),
            .. ByName(
                refused.Select(theme => theme.Theme is { } read
                        ? new ThemeEntry(ThemeEntryKind.Yours, read.Name, read, theme.Path, null, theme.Findings)
                        : Damaged(ThemeEntryKind.Yours, theme.Path, theme.Findings))
                    .Concat(library.Current.Themes
                        .Where(theme => library.Current.IsUserTheme(theme.Id) && !refusedIds.Contains(theme.Id))
                        .Select(theme => new ThemeEntry(ThemeEntryKind.Yours, theme.Name, theme, installer.PathFor(theme.Id), null, [])))),
            .. builtIn.Themes.Select(theme => new ThemeEntry(ThemeEntryKind.BuiltIn, theme.Name, theme, null, null, [])),
        ];

        static ThemeEntry Damaged(ThemeEntryKind kind, string path, IReadOnlyList<ThemeFinding> problems) =>
            new(kind, Path.GetFileName(path), null, path, null, problems);

        static IEnumerable<ThemeEntry> ByName(IEnumerable<ThemeEntry> entries) =>
            entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Key, StringComparer.Ordinal);
    }

    public void Dispose() => _writing.Dispose();
}
