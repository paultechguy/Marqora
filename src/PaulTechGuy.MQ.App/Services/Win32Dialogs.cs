// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// The Windows common file dialogs, called through their COM interfaces.
///
/// Marqora is an unpackaged desktop app, and the WinRT pickers in Windows.Storage.Pickers
/// do not work reliably in that configuration: PickSingleFolderAsync and its siblings simply
/// never complete, with no exception to catch. These are the underlying Win32 dialogs that
/// every desktop app has always used, and they behave identically packaged or not.
///
/// Only the members Marqora actually calls are given real signatures. The rest are declared
/// to keep the vtable layout correct and are never invoked.
/// </summary>
internal static class Win32Dialogs
{
    private const uint FOS_OVERWRITEPROMPT = 0x00000002;
    private const uint FOS_STRICTFILETYPES = 0x00000004;
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_ALLOWMULTISELECT = 0x00000200;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint FOS_FILEMUSTEXIST = 0x00001000;

    private const int ERROR_CANCELLED = unchecked((int)0x800704C7);

    /// <summary>Display name form: the full file-system path.</summary>
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    /// <summary>Shows the Open dialog. Returns null when the user cancels.</summary>
    public static string? OpenFile(
        IntPtr owner,
        string title,
        IReadOnlyList<string> extensions,
        string filterLabel = "Markdown",
        Guid? purpose = null,
        string? startFolder = null)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogRcw();

        try
        {
            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_FILEMUSTEXIST | FOS_PATHMUSTEXIST);
            dialog.SetTitle(title);
            SetFilters(dialog, extensions, includeAllFiles: true, filterLabel);
            Remember(dialog, purpose);
            StartIn(dialog, startFolder);

            return Show(dialog, owner);
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>
    /// Shows the Open dialog with several files allowed. Returns an empty list when the user
    /// cancels. The order is the dialog's, which is not the order they were clicked in.
    /// </summary>
    /// <param name="extraFilters">
    /// Further entries in the type list, after the first and before "All files". The first stays
    /// the one the dialog opens on.
    /// </param>
    public static IReadOnlyList<string> OpenFiles(
        IntPtr owner,
        string title,
        IReadOnlyList<string> extensions,
        string filterLabel = "Markdown",
        IReadOnlyList<(string Label, IReadOnlyList<string> Extensions)>? extraFilters = null,
        Guid? purpose = null,
        string? startFolder = null)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogRcw();

        try
        {
            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_FILEMUSTEXIST | FOS_PATHMUSTEXIST | FOS_ALLOWMULTISELECT);
            dialog.SetTitle(title);
            SetFilters(dialog, extensions, includeAllFiles: true, filterLabel, extraFilters);
            Remember(dialog, purpose);
            StartIn(dialog, startFolder);

            if (!ShowModal(dialog, owner))
            {
                return [];
            }

            // GetResult answers only for a single selection and fails on several; GetResults
            // answers for both.
            dialog.GetResults(out IShellItemArray items);

            try
            {
                items.GetCount(out uint count);
                List<string> paths = new((int)count);

                for (uint i = 0; i < count; i++)
                {
                    items.GetItemAt(i, out IShellItem item);

                    try
                    {
                        paths.Add(PathOf(item));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }

                return paths;
            }
            finally
            {
                Marshal.ReleaseComObject(items);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>Shows the Save As dialog. Returns null when the user cancels.</summary>
    /// <param name="purpose">
    /// Gives this dialog a memory of its own. Windows keeps the last folder per client id, so a
    /// dialog with one opens where it was last used for that purpose rather than wherever the
    /// process last saved anything. Null shares the process-wide memory, which is every other
    /// dialog's behavior.
    /// </param>
    /// <param name="defaultFolder">
    /// Where to open when there is no memory yet - the first time for a <paramref name="purpose"/>.
    /// Windows ignores it once it remembers a folder, which is the point: it is a first answer,
    /// not a fixed one.
    /// </param>
    /// <param name="forceFolder">Where to open regardless of what Windows remembers, or null.</param>
    public static string? SaveFile(
        IntPtr owner,
        string title,
        string? suggestedFileName,
        IReadOnlyList<string> extensions,
        string filterLabel = "Markdown",
        Guid? purpose = null,
        string? defaultFolder = null,
        string? forceFolder = null)
    {
        var dialog = (IFileSaveDialog)new FileSaveDialogRcw();

        try
        {
            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_OVERWRITEPROMPT | FOS_PATHMUSTEXIST | FOS_STRICTFILETYPES);
            dialog.SetTitle(title);
            SetFilters(dialog, extensions, includeAllFiles: false, filterLabel);

            Remember(dialog, purpose);

            if (!string.IsNullOrWhiteSpace(defaultFolder)
                && Directory.Exists(defaultFolder)
                && SHCreateItemFromParsingName(defaultFolder, IntPtr.Zero, typeof(IShellItem).GUID, out IShellItem folder) == 0)
            {
                try
                {
                    dialog.SetDefaultFolder(folder);
                }
                finally
                {
                    Marshal.ReleaseComObject(folder);
                }
            }

            // Opens here over whatever is remembered, for the one case that has a better answer
            // than memory: the folder of the page a resumed review came from.
            StartIn(dialog, forceFolder);


            if (extensions.Count > 0)
            {
                dialog.SetDefaultExtension(extensions[0].TrimStart('.'));
            }

            if (!string.IsNullOrWhiteSpace(suggestedFileName))
            {
                dialog.SetFileName(suggestedFileName);
            }

            return Show(dialog, owner);
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>
    /// Shows the Save dialog with several file types to choose between, and says which was chosen
    /// as well as where. Two types may share an extension - comma and semicolon CSV are both .csv -
    /// so the path alone cannot tell them apart; the type's position can.
    /// </summary>
    /// <returns>The path and the zero-based position of the chosen type, or null when canceled.</returns>
    public static (string Path, int Type)? SaveFileOfType(
        IntPtr owner,
        string title,
        string? suggestedFileName,
        IReadOnlyList<(string Label, string Extension)> types,
        int selected,
        Guid? purpose = null,
        string? forceFolder = null)
    {
        ArgumentNullException.ThrowIfNull(types);

        var dialog = (IFileSaveDialog)new FileSaveDialogRcw();

        try
        {
            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_OVERWRITEPROMPT | FOS_PATHMUSTEXIST | FOS_STRICTFILETYPES);
            dialog.SetTitle(title);

            COMDLG_FILTERSPEC[] filters = [.. types.Select(t => new COMDLG_FILTERSPEC { pszName = t.Label, pszSpec = "*" + t.Extension })];
            int start = Math.Clamp(selected, 0, types.Count - 1);

            dialog.SetFileTypes((uint)filters.Length, filters);
            dialog.SetFileTypeIndex((uint)start + 1);
            dialog.SetDefaultExtension(types[start].Extension.TrimStart('.'));

            Remember(dialog, purpose);
            StartIn(dialog, forceFolder);

            if (!string.IsNullOrWhiteSpace(suggestedFileName))
            {
                dialog.SetFileName(suggestedFileName);
            }

            if (Show(dialog, owner) is not { } path)
            {
                return null;
            }

            // One-based, as the dialog counts its types.
            dialog.GetFileTypeIndex(out uint chosen);

            return (path, Math.Clamp((int)chosen - 1, 0, types.Count - 1));
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>
    /// Shows the folder picker. This is the Open dialog with FOS_PICKFOLDERS, which is how
    /// the modern folder chooser is produced; there is no separate folder dialog class.
    /// </summary>
    public static string? PickFolder(IntPtr owner, string title, Guid? purpose = null, string? startFolder = null)
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogRcw();

        try
        {
            dialog.SetOptions(FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
            dialog.SetTitle(title);
            Remember(dialog, purpose);
            StartIn(dialog, startFolder);

            return Show(dialog, owner);
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>
    /// Gives the dialog a memory of its own: Windows keeps the last folder per client id,
    /// across sessions, so a dialog with one opens where it was last used for that purpose
    /// rather than wherever the process last opened or saved anything. Null shares the
    /// process-wide memory.
    /// </summary>
    private static void Remember(IFileDialog dialog, Guid? purpose)
    {
        if (purpose is Guid id)
        {
            dialog.SetClientGuid(ref id);
        }
    }

    /// <summary>
    /// Opens the dialog in this folder, over whatever Windows remembers - for a folder Marqora
    /// remembers itself, and for one with a better claim than memory. Skipped for a folder
    /// that no longer exists, which leaves the dialog to Windows.
    /// </summary>
    private static void StartIn(IFileDialog dialog, string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder)
            && Directory.Exists(folder)
            && SHCreateItemFromParsingName(folder, IntPtr.Zero, typeof(IShellItem).GUID, out IShellItem item) == 0)
        {
            try
            {
                dialog.SetFolder(item);
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
    }

    private static void SetFilters(
        IFileDialog dialog,
        IReadOnlyList<string> extensions,
        bool includeAllFiles,
        string filterLabel = "Markdown",
        IReadOnlyList<(string Label, IReadOnlyList<string> Extensions)>? extraFilters = null)
    {
        if (extensions.Count == 0)
        {
            return;
        }

        static string PatternOf(IReadOnlyList<string> extensions) =>
            string.Join(";", extensions.Select(e => "*" + e));

        List<COMDLG_FILTERSPEC> filters =
        [
            new COMDLG_FILTERSPEC { pszName = filterLabel, pszSpec = PatternOf(extensions) },
        ];

        foreach ((string label, IReadOnlyList<string> more) in extraFilters ?? [])
        {
            filters.Add(new COMDLG_FILTERSPEC { pszName = label, pszSpec = PatternOf(more) });
        }

        if (includeAllFiles)
        {
            filters.Add(new COMDLG_FILTERSPEC { pszName = "All files", pszSpec = "*.*" });
        }

        dialog.SetFileTypes((uint)filters.Count, [.. filters]);
        dialog.SetFileTypeIndex(1);
    }

    /// <summary>Runs the dialog modally and reads the chosen path back.</summary>
    private static string? Show(IFileDialog dialog, IntPtr owner)
    {
        if (!ShowModal(dialog, owner))
        {
            return null;
        }

        dialog.GetResult(out IShellItem item);

        try
        {
            return PathOf(item);
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>Runs the dialog modally. False when the user cancels.</summary>
    private static bool ShowModal(IFileDialog dialog, IntPtr owner)
    {
        int hr = dialog.Show(owner);

        if (hr == ERROR_CANCELLED)
        {
            return false;
        }

        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        return true;
    }

    private static string PathOf(IShellItem item)
    {
        item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr buffer);

        try
        {
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    // ------------------------------------------------------------------- interop

    // DllImport rather than LibraryImport, matching the rest of the app's interop: one call,
    // and it hands back a COM interface the classic marshaller already knows how to build.
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        out IShellItem ppv);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct COMDLG_FILTERSPEC
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pszName;
        [MarshalAs(UnmanagedType.LPWStr)] public string pszSpec;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogRcw;

    [ComImport, Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")]
    private class FileSaveDialogRcw;

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        // IModalWindow
        [PreserveSig] int Show(IntPtr parent);

        // IFileDialog
        void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog : IFileDialog
    {
        // The base members are redeclared because COM interop does not inherit vtable slots.
        [PreserveSig] new int Show(IntPtr parent);

        new void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        new void SetFileTypeIndex(uint iFileType);
        new void GetFileTypeIndex(out uint piFileType);
        new void Advise(IntPtr pfde, out uint pdwCookie);
        new void Unadvise(uint dwCookie);
        new void SetOptions(uint fos);
        new void GetOptions(out uint pfos);
        new void SetDefaultFolder(IShellItem psi);
        new void SetFolder(IShellItem psi);
        new void GetFolder(out IShellItem ppsi);
        new void GetCurrentSelection(out IShellItem ppsi);
        new void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        new void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        new void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        new void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        new void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        new void GetResult(out IShellItem ppsi);
        new void AddPlace(IShellItem psi, int fdap);
        new void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        new void Close(int hr);
        new void SetClientGuid(ref Guid guid);
        new void ClearClientData();
        new void SetFilter(IntPtr pFilter);

        // IFileOpenDialog
        void GetResults(out IShellItemArray ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("84bccd23-5fde-4cdb-aea4-af64b83d78ab"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileSaveDialog : IFileDialog
    {
        [PreserveSig] new int Show(IntPtr parent);

        new void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        new void SetFileTypeIndex(uint iFileType);
        new void GetFileTypeIndex(out uint piFileType);
        new void Advise(IntPtr pfde, out uint pdwCookie);
        new void Unadvise(uint dwCookie);
        new void SetOptions(uint fos);
        new void GetOptions(out uint pfos);
        new void SetDefaultFolder(IShellItem psi);
        new void SetFolder(IShellItem psi);
        new void GetFolder(out IShellItem ppsi);
        new void GetCurrentSelection(out IShellItem ppsi);
        new void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        new void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        new void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        new void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        new void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        new void GetResult(out IShellItem ppsi);
        new void AddPlace(IShellItem psi, int fdap);
        new void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        new void Close(int hr);
        new void SetClientGuid(ref Guid guid);
        new void ClearClientData();
        new void SetFilter(IntPtr pFilter);

        // IFileSaveDialog
        void SetSaveAsItem(IShellItem psi);
        void SetProperties(IntPtr pStore);
        void SetCollectedProperties(IntPtr pList, bool fAppendDefault);
        void GetProperties(out IntPtr ppStore);
        void ApplyProperties(IShellItem psi, IntPtr pStore, IntPtr hwnd, IntPtr pSink);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);

        /// <summary>The buffer is allocated with CoTaskMemAlloc and must be freed by the caller.</summary>
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);

        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
        void GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
        void GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        void GetCount(out uint pdwNumItems);
        void GetItemAt(uint dwIndex, out IShellItem ppsi);
        void EnumItems(out IntPtr ppenumShellItems);
    }
}
