using System.Runtime.InteropServices;

namespace Reviteer.Desktop.Features.ConversionPipeline;

/// <summary>
/// Displays a native Windows Save As dialog parented to the Photino window, supporting
/// Unicode/Arabic initial directories, suggested filenames, and distinct cancel vs failure outcomes.
/// </summary>
public static class NativeSaveFileDialog
{
    private const int ErrorCancelled = unchecked((int)0x800704C7);
    private const uint FosOverwritePrompt = 0x00000002;
    private const uint FosNoChangeDir = 0x00000008;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosPathMustExist = 0x00000800;
    private const uint SigdnFileSysPath = 0x80058000;

    public static string? Show(IntPtr ownerHandle, string title, string? initialDirectory, string defaultFileName)
    {
        var dialog = (IFileSaveDialog)new FileSaveDialogCoClass();
        try
        {
            dialog.SetOptions(FosOverwritePrompt | FosNoChangeDir | FosForceFileSystem | FosPathMustExist);
            dialog.SetTitle(title);
            dialog.SetFileTypes(1, [new ComDlgFilterSpec("Revit Project (*.rvt)", "*.rvt")]);
            dialog.SetFileTypeIndex(1);
            dialog.SetDefaultExtension("rvt");
            dialog.SetFileName(defaultFileName);

            var folderPath = ResolveExistingDirectory(initialDirectory);
            if (folderPath is not null)
            {
                var shellItemGuid = typeof(IShellItem).GUID;
                var hrFolder = SHCreateItemFromParsingName(folderPath, IntPtr.Zero, ref shellItemGuid, out var folderItem);
                if (hrFolder >= 0 && folderItem is not null)
                {
                    try
                    {
                        dialog.SetFolder(folderItem);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(folderItem);
                    }
                }
            }

            var hr = dialog.Show(ownerHandle);
            if (hr == ErrorCancelled)
            {
                return null;
            }

            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            dialog.GetResult(out var resultItem);
            try
            {
                resultItem.GetDisplayName(SigdnFileSysPath, out var pathPtr);
                try
                {
                    return Marshal.PtrToStringUni(pathPtr);
                }
                finally
                {
                    if (pathPtr != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(pathPtr);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(resultItem);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(dialog);
        }
    }

    public static string? ResolveExistingDirectory(string? candidate)
    {
        var current = candidate;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (Directory.Exists(current))
            {
                return current;
            }

            current = Path.GetDirectoryName(current);
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return !string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents) ? documents : null;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        out IShellItem? ppv);

    [ComImport]
    [Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")]
    private class FileSaveDialogCoClass
    {
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ComDlgFilterSpec(string name, string spec)
    {
        public string pszName = name;
        public string pszSpec = spec;
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport]
    [Guid("84BCCD23-5FDE-4CDB-AEA4-AF64B83D78AB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileSaveDialog
    {
        [PreserveSig]
        int Show(IntPtr parent);
        void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ComDlgFilterSpec[] rgFilterSpec);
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
        void SetSaveAsItem(IShellItem psi);
        void SetProperties(IntPtr pStore);
        void SetCollectedProperties(IntPtr pList, int fAppendDefault);
        void GetProperties(out IntPtr ppStore);
        void ApplyProperties(IShellItem psi, IntPtr pStore, IntPtr hwnd, IntPtr pSink);
    }
}
