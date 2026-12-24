// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Folders;

/// <summary>One markdown file a <see cref="MarkdownFolderWalk"/> came to.</summary>
/// <param name="IsOnlineOnly">
/// Its content is not on this machine: reading it would make OneDrive, or whatever put it there,
/// download it.
/// </param>
public sealed record WalkedFile(string FullPath, long Length, bool IsOnlineOnly);

/// <summary>
/// Every markdown file below a folder, in the order the folder panel shows them: a folder's
/// subfolders first, then its files, both in natural name order.
///
/// It reads the disk for itself rather than asking the panel's tree, which knows only the folders
/// somebody has opened. The rules are the panel's: always-hidden folders are never entered, and a
/// file named by <c>.gitignore</c> counts, because the panel grays such a file and does not hide it.
///
/// A junction or symbolic link below the starting folder is not followed, since a link back up the
/// tree would never end. Starting on one is fine: the panel lists them, and somebody asked for it.
///
/// Files are handed over as they are found. What was left out is counted, so that whoever asked can
/// say so. One walk is good for one enumeration.
/// </summary>
public sealed class MarkdownFolderWalk(string folder, int ceiling = MarkdownFolderWalk.DefaultCeiling)
{
    /// <summary>A panel can be pointed at a whole drive. Entries of every kind count towards this.</summary>
    public const int DefaultCeiling = 100_000;

    // Named by Windows but not by .NET: the content, or for a folder the listing, is fetched when
    // it is opened or first read.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x0004_0000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x0040_0000;

    /// <summary>
    /// The panel's enumeration, except that a folder that may not be read says so. Skipping it in
    /// silence would let a search claim to have covered it.
    /// </summary>
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.None,
        ReturnSpecialDirectories = false,
    };

    private int _seen;

    public string Folder { get; } = FolderPaths.TrimEnd(folder);

    /// <summary>The starting folder was not there.</summary>
    public bool IsMissing { get; private set; }

    /// <summary>The walk stopped at its ceiling, with folders still to read.</summary>
    public bool IsIncomplete { get; private set; }

    public int UnreadableFolders { get; private set; }

    /// <summary>Folders whose listing is not on this machine.</summary>
    public int OnlineOnlyFolders { get; private set; }

    public int SkippedLinks { get; private set; }

    /// <summary>Whether reading something with these attributes would fetch it from somewhere else.</summary>
    public static bool IsOnlineOnly(FileAttributes attributes) =>
        (attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;

    public IEnumerable<WalkedFile> Files(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(Folder))
        {
            IsMissing = true;
            yield break;
        }

        // What is still to come, the next on top: a folder to read, or a file to hand over.
        var ahead = new Stack<(string? Folder, WalkedFile? File)>();
        ahead.Push((Folder, null));

        while (ahead.TryPop(out (string? Folder, WalkedFile? File) next))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (next.File is { } file)
            {
                yield return file;
                continue;
            }

            (List<string> folders, List<WalkedFile> files) = Read(next.Folder!, cancellationToken);

            for (int i = files.Count - 1; i >= 0; i--)
            {
                ahead.Push((null, files[i]));
            }

            for (int i = folders.Count - 1; i >= 0; i--)
            {
                ahead.Push((folders[i], null));
            }
        }
    }

    private (List<string> Folders, List<WalkedFile> Files) Read(string folder, CancellationToken cancellationToken)
    {
        var folders = new List<string>();
        var files = new List<WalkedFile>();

        if (IsIncomplete)
        {
            return (folders, files);
        }

        try
        {
            foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Options))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (++_seen > ceiling)
                {
                    IsIncomplete = true;
                    break;
                }

                if (info is FileInfo file)
                {
                    if (!file.Name.StartsWith('.') && FolderListing.KindOfFile(file.Name) == FolderEntryKind.Markdown)
                    {
                        files.Add(new WalkedFile(file.FullName, file.Length, IsOnlineOnly(file.Attributes)));
                    }
                }
                else if (!FolderListing.IsAlwaysHiddenFolder(info.Name))
                {
                    if (IsOnlineOnly(info.Attributes))
                    {
                        OnlineOnlyFolders++;
                    }
                    else if (IsLink(info))
                    {
                        SkippedLinks++;
                    }
                    else
                    {
                        folders.Add(info.FullName);
                    }
                }
            }
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex))
        {
            // Whatever was read before it failed still counts.
            UnreadableFolders++;
        }

        folders.Sort(ByName);
        files.Sort((a, b) => ByName(a.FullPath, b.FullPath));

        return (folders, files);
    }

    /// <summary>
    /// Whether a folder points somewhere else. The attribute alone does not say: OneDrive may put a
    /// reparse point on an ordinary folder, which leads nowhere and is safe to enter.
    /// </summary>
    private static bool IsLink(FileSystemInfo info)
    {
        if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return false;
        }

        try
        {
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (FolderListing.IsReadFailure(ex))
        {
            return true;
        }
    }

    private static int ByName(string a, string b) =>
        NaturalNameComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b));
}
