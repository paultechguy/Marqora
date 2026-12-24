// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Folders;

namespace PaulTechGuy.MQ.Services;

/// <summary>
/// Where Find All looks: the open tabs, the active one, or a folder.
///
/// Two of these are remembered between runs, the tab scope and whether the panel's folder is the
/// scope. <c>Find in Folder</c> and Replace All set one for now, which is never stored: a subfolder
/// remembered from last week would quietly narrow today's search.
/// </summary>
public sealed class FindScopes
{
    /// <summary>The folder Find in Folder asked for, until something else is picked.</summary>
    private string? _asked;

    /// <summary>Replace All asked for the tabs, until something else is picked.</summary>
    private bool _tabsForNow;

    public FindScopes(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Tabs = settings.FindScope;
        InFolder = settings.FindInFolder;
        Root = settings.FolderRoot;
    }

    /// <summary>The tab scope, stored. What is searched when there is no folder to search.</summary>
    public FindScope Tabs { get; private set; }

    /// <summary>The panel's folder is the scope, stored. Without a folder open it waits for one.</summary>
    public bool InFolder { get; private set; }

    /// <summary>The folder panel's folder, or null.</summary>
    public string? Root { get; private set; }

    /// <summary>The folder to search, or null to search the tabs.</summary>
    public string? Folder => _tabsForNow ? null : _asked ?? (InFolder ? Root : null);

    /// <summary>The folder asked for, when it is not the panel's own: it needs a line of its own in the menu.</summary>
    public string? Subfolder =>
        _asked is { } asked && (Root is null || !FolderPaths.Equal(asked, Root)) ? asked : null;

    public void PickTabs(FindScope scope)
    {
        Forget();
        Tabs = scope;
        InFolder = false;
    }

    public void PickRoot()
    {
        Forget();
        InFolder = true;
    }

    /// <summary>Find in Folder: this folder, for now.</summary>
    public void Ask(string folder)
    {
        Forget();
        _asked = folder;
    }

    /// <summary>Replace All works on tabs, so asking for it from outside looks at them, for now.</summary>
    public void AskTabs()
    {
        Forget();
        _tabsForNow = true;
    }

    /// <summary>The panel shows another folder, or none. True when it did change.</summary>
    public bool SetRoot(string? root)
    {
        if (!HasLeft(root))
        {
            return false;
        }

        Root = root;
        _asked = null;

        return true;
    }

    /// <summary>
    /// Whether the panel shows something other than <paramref name="root"/>, which is what it
    /// showed when a search ran. Going back to it makes the answer no again.
    /// </summary>
    public bool HasLeft(string? root) => !string.Equals(root, Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gives up on a folder that was asked for and has gone since.</summary>
    public void DropMissing(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);

        if (_asked is { } asked && !exists(asked))
        {
            _asked = null;
        }
    }

    private void Forget()
    {
        _asked = null;
        _tabsForNow = false;
    }
}
