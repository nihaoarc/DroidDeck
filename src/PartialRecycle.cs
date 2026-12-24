using System;
using System.IO;
using System.Runtime.InteropServices;

// Request only RecycleItem. The generic shell delete operation can fall back to
// permanent deletion when the volume has no bin or the file exceeds its quota.
internal sealed class PartialRecycle
{
    // BY_HANDLE_FILE_INFORMATION. A name can be reused once the download
    // stream has closed. Recycle only the file this transfer actually opened.
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    struct FileIdentity
    {
        [FieldOffset(28)] internal uint Volume;
        [FieldOffset(44)] internal uint IndexHigh;
        [FieldOffset(48)] internal uint IndexLow;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out FileIdentity identity);

    internal readonly string PathName;
    readonly FileIdentity original;
    readonly bool identified;

    internal PartialRecycle(FileStream stream)
    {
        PathName = stream.Name;
        identified = GetFileInformationByHandle(stream.SafeFileHandle, out original);
    }

    internal bool TryMove(Func<string, bool> recycle)
    {
        try
        {
            if (!identified || (File.GetAttributes(PathName) & FileAttributes.ReparsePoint) != 0) return false;
            using (var probe = File.Open(PathName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                FileIdentity current;
                return GetFileInformationByHandle(probe.SafeFileHandle, out current) &&
                    original.Volume == current.Volume && original.IndexHigh == current.IndexHigh &&
                    original.IndexLow == current.IndexLow && recycle(PathName);
            }
        }
        catch (Exception) { return false; } // Never hide the transfer error or retry via delete.
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out ITransferSource result);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITransferSource
    {
        // Unused slots preceding RecycleItem in shobjidl_core.h.
        void Advise();
        void Unadvise();
        void SetProperties();
        void OpenItem();
        void MoveItem();
        void RecycleItem(IShellItem item, IShellItem recycleBin, uint flags, out IShellItem result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem result);

    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHGetKnownFolderItem(ref Guid folder, uint flags, IntPtr token, ref Guid iid, out IShellItem result);

    internal static bool Move(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        Guid shell = typeof(IShellItem).GUID, transfer = typeof(ITransferSource).GUID;
        var binId = new Guid("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
        var handler = new Guid("D5E346A1-F753-4932-B403-4574800E2498");
        IShellItem folder = null, item = null, bin = null, result = null;
        ITransferSource source = null;
        try
        {
            SHCreateItemFromParsingName(Path.GetDirectoryName(path), IntPtr.Zero, ref shell, out folder);
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref shell, out item);
            SHGetKnownFolderItem(ref binId, 0, IntPtr.Zero, ref shell, out bin);
            folder.BindToHandler(IntPtr.Zero, ref handler, ref transfer, out source);
            source.RecycleItem(item, bin, 0, out result);
            return result != null && !File.Exists(path);
        }
        finally
        {
            foreach (var obj in new object[] { result, source, bin, item, folder })
                if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
        }
    }
}
