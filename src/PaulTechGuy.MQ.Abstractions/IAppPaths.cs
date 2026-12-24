// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Abstractions;

/// <summary>
/// Resolves every location the app writes to. Injecting this keeps %LOCALAPPDATA%
/// out of the rest of the codebase and lets tests point at a temp directory.
/// </summary>
public interface IAppPaths
{
    /// <summary>Root per-user data directory, created on demand.</summary>
    string DataDirectory { get; }

    string SettingsFilePath { get; }

    string RecentFilesFilePath { get; }

    /// <summary>
    /// Which documents the user has marked read-only.
    ///
    /// Its own file rather than a key in the settings: a mark belongs to a document rather than
    /// to the app, and keeping it here is what lets it survive Reset Preferences - which asks
    /// about settings and says nothing about anybody's files.
    /// </summary>
    string DocumentLocksFilePath { get; }

    /// <summary>
    /// Which documents the user has pinned to the left of the tab strip.
    ///
    /// Its own file beside the marks, and for the same reason: a pin belongs to a document
    /// rather than to the app, so it survives Reset Preferences. Separate from the marks because
    /// the two answer different questions and one of them is a guard - clearing the pins should
    /// never be able to take a read-only mark with it.
    /// </summary>
    string DocumentPinsFilePath { get; }

    /// <summary>
    /// The bookmarked lines of every file.
    ///
    /// Its own file beside the pins rather than a key in the settings: bookmarks move as lines are
    /// typed above them, and the settings are rewritten whole. Like the pins it belongs to the
    /// documents, so it is neither exported with the preferences nor reset with them.
    /// </summary>
    string BookmarksFilePath { get; }

    /// <summary>
    /// The words the user has accepted, one per line.
    ///
    /// Plain text rather than JSON on purpose: it is a list of words, it can be shared and
    /// diffed like any other file, and it can be opened and edited in Marqora itself.
    /// </summary>
    string UserDictionaryPath { get; }

    string LogDirectory { get; }

    /// <summary>Folder holding the user's own snippet files, one snippet per file.</summary>
    string SnippetsDirectory { get; }

    /// <summary>
    /// The user's own color themes, one file each, named by the theme's id. The app and the
    /// command line read it; the theme manager writes it. Every file is checked on every load.
    /// </summary>
    string ThemesDirectory { get; }

    /// <summary>Themes being worked on in the theme manager. Nothing else reads them.</summary>
    string ThemeDraftsDirectory { get; }

    /// <summary>
    /// Where an image is put when the paste that created it is undone.
    ///
    /// Moved rather than deleted, and this is the whole reason the folder exists: nothing in
    /// Marqora destroys a file a user might want back. Emptied on a clean exit, so a crash
    /// leaves the bytes recoverable rather than gone.
    /// </summary>
    string RecycleDirectory { get; }

    /// <summary>Folder containing the bundled preview web assets, shipped next to the executable.</summary>
    string WebAssetsDirectory { get; }

    /// <summary>
    /// The stock welcome document as it ships, beside the executable. Read-only: the install
    /// folder is not necessarily writable, so this is copied before it is opened.
    /// </summary>
    string WelcomeTemplatePath { get; }

    /// <summary>
    /// The docs folder beside the executable, holding the documents that ship with the app. The
    /// next install replaces what is in it, so whatever is opened from here is marked read-only.
    /// </summary>
    string ShippedDocumentsDirectory { get; }

    /// <summary>
    /// marqora-cli's manual as it ships, in the docs folder beside the executable, with the
    /// recipes and the tour folder it links to. Opened where it is, read-only: an install
    /// replaces it, so there is no copy of the user's own to keep.
    /// </summary>
    string CliManualPath { get; }

    /// <summary>
    /// The authoring guide for AI agents, shipped beside the manual it links to and opened the
    /// same way. An agent reads it from here too, so it always describes the installed version.
    /// </summary>
    string AgentGuidePath { get; }

    /// <summary>
    /// The user's own copy of the welcome document, refreshed from the template by each new
    /// release. Its name is fixed, so a release replaces the last one rather than leaving a
    /// trail of them behind.
    /// </summary>
    string WelcomeDocumentPath { get; }

    /// <summary>Ensures the writable directories exist.</summary>
    void EnsureCreated();
}
