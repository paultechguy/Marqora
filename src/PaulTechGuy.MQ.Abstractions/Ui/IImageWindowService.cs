// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Abstractions.Ui;

/// <summary>
/// The windows pictures from the preview open in, one per picture (docs/ImagePopout-Plan.md).
/// </summary>
public interface IImageWindowService
{
    int OpenCount { get; }

    event EventHandler<int>? OpenCountChanged;

    /// <summary>
    /// Opens the picture's window, or raises the one already showing it. Asking for maximized
    /// grows an open window; asking for an ordinary one never shrinks it.
    /// </summary>
    Task ShowAsync(PreviewPicture picture, bool maximize);

    void CloseAll();

    void Shutdown();
}
