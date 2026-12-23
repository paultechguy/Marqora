// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Folders;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// The window's side of the Git marks: what the status bar says of the active document, what each
/// tab says on hover, and telling <see cref="GitStatusService"/> what happened. The folder panel
/// draws its own rows.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly GitStatusService _git;

    /// <summary>"Git: modified" and the like for the active document, or empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitStatus))]
    public partial string GitStatusText { get; private set; }

    [ObservableProperty]
    public partial string GitStatusDetail { get; private set; } = string.Empty;

    public bool HasGitStatus => GitStatusText.Length > 0;

    /// <summary>
    /// Passes on the changes that can alter the answer. Not an edit: Git knows about files, and
    /// typing changes none until it is saved. May be called from any thread.
    /// </summary>
    private void FollowGit(WorkspaceChange change)
    {
        switch (change)
        {
            case WorkspaceChange.Opened:
            case WorkspaceChange.Closed:
            case WorkspaceChange.Activated:
            case WorkspaceChange.Deactivated:
                _git.SetDocument(_workspace.Active?.Path);
                break;

            case WorkspaceChange.Saved:
            case WorkspaceChange.ReloadedFromDisk:
            case WorkspaceChange.Renamed:
            case WorkspaceChange.ExternalStateChanged:
                _git.SetDocument(_workspace.Active?.Path);
                _git.FileWritten();
                break;
        }
    }

    private void OnGitChanged(object? sender, EventArgs e) =>
        _ui.Post(() =>
        {
            GitFileState state = _git.DocumentState;

            GitStatusText = GitWording.Status(state);
            GitStatusDetail = GitWording.Describe(state) ?? string.Empty;

            foreach (DocumentTabViewModel tab in Tabs)
            {
                tab.GitState = _git.KnownStateOf(tab.Path);
            }
        });
}
