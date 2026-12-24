// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// The theme manager, marqora-themes.exe: a program of its own that ships in Marqora's folder.
/// All Marqora knows of it is its name and that it takes a theme to open on.
/// </summary>
internal static class ThemeManagerProgram
{
    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "marqora-themes.exe");

    /// <summary>
    /// Starts it, or brings it forward when it is open already, which it sees to itself.
    /// </summary>
    /// <param name="themeId">The theme to select, or null for whatever it opens on.</param>
    /// <returns>False when the program is not in Marqora's folder; nothing was started.</returns>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows would not start it.</exception>
    public static bool Open(string? themeId)
    {
        if (!File.Exists(Exe))
        {
            return false;
        }

        var start = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };

        if (themeId is not null)
        {
            start.ArgumentList.Add("--theme");
            start.ArgumentList.Add(themeId);
        }

        Process.Start(start)?.Dispose();

        return true;
    }
}
