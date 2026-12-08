// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>
/// Owns the one Bookmarks window (docs/Bookmarks-Plan.md, WP-6).
///
/// Built on first use and kept afterwards, as Find All is: dismissing it hides it, so calling it
/// up again is instant and the filter and the scroll position are still there.
/// </summary>
public interface IBookmarksWindowService
{
    /// <summary>Shows the window, or raises the one already open, and puts the keyboard in its list.</summary>
    void Show(IBookmarksWindowHost host);

    /// <summary>
    /// Closes the window as the application exits. A hidden window is still an open one, and
    /// WinUI keeps the process alive until every window has gone.
    /// </summary>
    void Shutdown();
}

/// <summary>
/// What the Bookmarks window needs from the main window: what is open and in front, which
/// bookmark was last gone to, and somebody to carry out what is asked for in the list.
///
/// The window reads the bookmarks themselves from the store. Everything that touches a tab, the
/// source pane or the status bar goes through here, so the window never decides any of it.
/// </summary>
public interface IBookmarksWindowHost
{
    /// <summary>
    /// Raised on the UI thread when something below changed: the document in front, the open
    /// documents, or the bookmark last gone to.
    /// </summary>
    event EventHandler? BookmarksWindowStateChanged;


    /// <summary>The bookmark last gone to, as its file's key and its id, or null.</summary>
    (string Key, string Id)? CurrentBookmark { get; }

    /// <summary>Whether the file filed under this key is open in a tab.</summary>
    bool IsBookmarkFileOpen(string key);

    /// <summary>What to call the file filed under this key: its name, or an untitled tab's title.</summary>
    string BookmarkFileName(string key);

    /// <summary>Goes to a bookmark, opening its file first if it is closed.</summary>
    /// <param name="focusEditor">
    /// True to hand the keyboard to the document, for Enter and a double-click. A single click
    /// leaves it in the window.
    /// </param>
    void GoToBookmark(string key, string id, bool focusEditor);

    /// <summary>Removes one bookmark, from the row's Delete.</summary>
    void RemoveBookmark(string key, string id);

    /// <summary>Removes every bookmark of one file, from its heading's Remove. Undo puts them back.</summary>
    void RemoveBookmarksOf(string key);

    /// <summary>Remove Missing: the bookmarks of every file known to be gone. Undo puts them back.</summary>
    void RemoveMissingBookmarks();


    /// <summary>Clear All Bookmarks.</summary>
    void ClearAllBookmarks();

    /// <summary>F2 and Shift+F2 in the window: the next or previous bookmark of the document in front.</summary>
    void StepBookmark(bool forward);
}
