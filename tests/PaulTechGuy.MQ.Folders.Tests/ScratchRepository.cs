// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Xunit;

namespace PaulTechGuy.MQ.Folders.Tests;

/// <summary>
/// A real repository in a scratch folder, made with the installed Git. A test that needs one is
/// skipped, and says so, on a PC without Git.
/// </summary>
internal sealed class ScratchRepository : IDisposable
{
    private readonly TempFolder _temp = new();

    public ScratchRepository(string folder = "repo")
    {
        Assert.SkipWhen(GitExecutable.Find() is null, "Git is not installed.");

        Top = _temp.Folder(folder);
        Git("init", "-q", "-b", "main");
        Configure();
    }

    public string Top { get; }

    /// <summary>The folder holding the repository, for things beside it.</summary>
    public string Outside => _temp.Path;

    /// <summary>What the planted programs write to.</summary>
    public string Marker => Path.Combine(_temp.Path, "ran.txt");

    public string Full(string relative) => Path.Combine(Top, relative.Replace('/', '\\'));

    public string File(string relative, string text)
    {
        string full = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, text);

        return full;
    }

    public void Commit(string message = "a commit")
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public string Git(params string[] arguments) => GitIn(Top, arguments);

    public static string GitIn(string folder, params string[] arguments) => Run(folder, fail: true, arguments);

    /// <summary>The same, for a command that is expected to complain.</summary>
    public string TryGit(params string[] arguments) => Run(Top, fail: false, arguments);

    /// <summary>A program that notes it ran, then behaves as a filter would. Answers the command line to plant.</summary>
    public string Plant(string name, bool filter = true)
    {
        string script = Path.Combine(_temp.Path, name + ".sh").Replace('\\', '/');
        System.IO.File.WriteAllText(script, $"#!/bin/sh\necho {name} >> '{Marker.Replace('\\', '/')}'\n{(filter ? "cat" : "exit 0")}\n");

        return $"sh '{script}'";
    }

    public void PlantHook(string name)
    {
        string hooks = Path.Combine(Top, ".git", "hooks");
        Directory.CreateDirectory(hooks);
        System.IO.File.WriteAllText(
            Path.Combine(hooks, name),
            $"#!/bin/sh\necho {name} >> '{Marker.Replace('\\', '/')}'\n");
    }

    /// <summary>What ran since this was last asked, sorted.</summary>
    public string Ran()
    {
        if (!System.IO.File.Exists(Marker))
        {
            return string.Empty;
        }

        string ran = string.Join(" ", System.IO.File.ReadAllLines(Marker).Distinct().Order(StringComparer.Ordinal));
        System.IO.File.Delete(Marker);

        return ran;
    }

    /// <summary>
    /// Dates every file and the index alike, which leaves Git unable to trust a date and makes it
    /// open the file. A downloaded folder can arrive like this.
    /// </summary>
    public void MakeDatesUseless()
    {
        var when = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        foreach (string file in Directory.EnumerateFiles(Top, "*.md", SearchOption.AllDirectories))
        {
            System.IO.File.SetLastWriteTimeUtc(file, when);
        }

        System.IO.File.SetLastWriteTimeUtc(Path.Combine(Top, ".git", "index"), when);
    }

    /// <summary>Every file in the repository with its date and size, to show that nothing was written.</summary>
    public string Everything() => string.Join(
        '\n',
        new DirectoryInfo(Top)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None })
            .Select(f => $"{f.FullName} {f.Length} {f.LastWriteTimeUtc:O}")
            .Order(StringComparer.Ordinal));

    public void Configure()
    {
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.com");
        Git("config", "core.autocrlf", "false");
        Git("config", "commit.gpgsign", "false");
    }

    private static string Run(string folder, bool fail, string[] arguments)
    {
        var start = new ProcessStartInfo(GitExecutable.Find()!)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        using Process process = Process.Start(start)!;
        process.StandardInput.Close();

        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();

        if (!process.WaitForExit(20_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("git " + string.Join(' ', arguments));
        }

        return fail && process.ExitCode != 0
            ? throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error.Result}")
            : output;
    }

    public void Dispose()
    {
        // Git marks its object files read-only, which would leave the folder behind.
        foreach (string file in Directory.EnumerateFiles(_temp.Path, "*", SearchOption.AllDirectories))
        {
            System.IO.File.SetAttributes(file, FileAttributes.Normal);
        }

        _temp.Dispose();
    }
}
