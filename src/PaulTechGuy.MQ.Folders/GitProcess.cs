// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;

namespace PaulTechGuy.MQ.Folders;

/// <summary>What a run of Git came back with.</summary>
public sealed record GitOutput(int ExitCode, string Text, string Error, bool TimedOut = false, bool TooLong = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !TooLong;
}

/// <summary>
/// Runs the installed Git, and only to ask it for lists.
///
/// A repository can name programs in its own settings, and Git runs them when it has to look
/// inside a file: <c>git status</c> does, through filters and Git LFS. A folder unpacked from a
/// download can hold such a repository, and opening it must not run anything. So nothing here
/// ever asks Git to compare files; <see cref="GitComparer"/> does that. <c>core.fsmonitor</c> is
/// the one setting that names a program the listing commands would run, and it is switched off
/// on every call. <b>Do not replace this with <c>git status</c></b>, and do not add a command
/// without adding it to the hostile repository tests.
/// </summary>
public sealed class GitProcess(string executable, TimeSpan? timeout = null)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>About 300,000 files. Past it the answer is given up rather than held in memory.</summary>
    private const int MaximumCharacters = 64 * 1024 * 1024;

    private static readonly string[] Allowed = ["ls-tree", "ls-files", "config", "version"];

    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    /// <param name="folder">Where to run. Git lists what is below it.</param>
    /// <param name="ceiling">Git looks for a repository no higher than just below this folder. Null for none.</param>
    /// <param name="arguments">The command and its own arguments.</param>
    public async Task<GitOutput> RunAsync(
        string folder,
        string? ceiling,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count == 0
            || !Allowed.Contains(arguments[0])
            || (arguments[0] == "config" && !arguments.Contains("--file")))
        {
            throw new ArgumentException("Git is only ever asked for lists. See GitProcess.", nameof(arguments));
        }

        using var process = new Process { StartInfo = StartInfo(folder, ceiling, arguments) };

        process.Start();
        process.StandardInput.Close();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(_timeout);

        try
        {
            string[] texts = await Task.WhenAll(
                ReadAsync(process.StandardOutput, stop.Token),
                ReadAsync(process.StandardError, stop.Token)).ConfigureAwait(false);

            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);

            return new GitOutput(process.ExitCode, texts[0], texts[1]);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();

            return new GitOutput(-1, string.Empty, string.Empty, TimedOut: true);
        }
        catch (InvalidDataException)
        {
            Kill(process);

            return new GitOutput(-1, string.Empty, string.Empty, TooLong: true);
        }
    }

    private ProcessStartInfo StartInfo(string folder, string? ceiling, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        // On the command line rather than in the environment, which an older Git would ignore.
        // Empty rather than "false", which an older Git would take for the name of a program.
        foreach (string argument in (string[])
            ["-c", "core.fsmonitor=", "-c", "safe.bareRepository=explicit", "--literal-pathspecs", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        // Marqora may itself have been started by Git, from a hook or as its editor, and would
        // then be handed the settings of that other repository.
        foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";

        if (ceiling is not null)
        {
            start.Environment["GIT_CEILING_DIRECTORIES"] = ceiling;
        }

        return start;
    }

    private static async Task<string> ReadAsync(StreamReader reader, CancellationToken stop)
    {
        var text = new StringBuilder();
        char[] buffer = new char[16 * 1024];
        int read;

        while ((read = await reader.ReadAsync(buffer, stop).ConfigureAwait(false)) > 0)
        {
            if (text.Length + read > MaximumCharacters)
            {
                throw new InvalidDataException("Git had more to say than is worth holding.");
            }

            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It ended by itself first.
        }
    }
}

/// <summary>
/// Finds the installed <c>git.exe</c>, always as a full path. Started by its bare name, Windows
/// could take one from the current folder instead.
/// </summary>
public static class GitExecutable
{
    public static string? Find() => Find(
        Environment.GetEnvironmentVariable("PATH"),
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd"),
        ]);

    public static string? Find(string? path, IReadOnlyList<string> usualFolders)
    {
        ArgumentNullException.ThrowIfNull(usualFolders);

        IEnumerable<string> folders = (path ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim('"'))
            .Concat(usualFolders)
            .Where(Path.IsPathFullyQualified);

        return folders.Select(f => Path.Combine(f, "git.exe")).FirstOrDefault(File.Exists);
    }
}
