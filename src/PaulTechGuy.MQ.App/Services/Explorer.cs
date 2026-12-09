// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Shows a file in File Explorer, or opens it the way Explorer would. One copy, for the main
/// window's Show in Folder, recent files and local links, and for an image window's folder link
/// and menu.
/// </summary>
internal static class Explorer
{
    /// <summary>Opens a file or a folder the way double-clicking it in Explorer would.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">
    /// Most often a file type with nothing registered to open it. Explorer would offer "Open
    /// with"; from here it throws, and the caller decides what to fall back to.
    /// </exception>
    public static void Launch(string path) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        })?.Dispose();

    /// <summary>
    /// The file selected inside its folder while it is still there, otherwise the folder on its
    /// own. A recent entry, or a picture deleted while its window is open, outlives the file it
    /// points at, and /select on something missing leaves Explorer to pick a landing spot of its
    /// own.
    /// </summary>
    /// <returns>False when the folder is gone too, so the caller can say so; nothing was opened.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">Explorer could not be started.</exception>
    public static bool Reveal(string path)
    {
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true,
            });

            return true;
        }

        string? folder = Path.GetDirectoryName(path);

        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return false;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folder}\"",
            UseShellExecute = true,
        });

        return true;
    }
}
