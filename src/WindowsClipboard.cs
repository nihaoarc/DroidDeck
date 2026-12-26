using System;
using System.Runtime.InteropServices;

// Access Unicode text directly. Never ask a clipboard owner to deserialize
// arbitrary objects, and never leave the clipboard open between attempts.
internal sealed partial class WindowsClipboard : IClipboardPort
{
    const uint UnicodeText = 13, FileDrop = 15;
    const uint MoveableZeroed = 0x42; // GMEM_MOVEABLE | GMEM_ZEROINIT
    const int MaxBackupBytes = 1024 * 1024;
    readonly IntPtr window;
    readonly uint exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    readonly uint history = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    readonly uint cloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
    bool listening;

    internal WindowsClipboard(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) throw new ArgumentException("Missing clipboard owner.", "hwnd");
        window = hwnd;
    }

    public uint Sequence { get { return GetClipboardSequenceNumber(); } }

    public bool Start()
    {
        if (!listening && exclude != 0 && history != 0 && cloud != 0)
            listening = AddClipboardFormatListener(window);
        return listening;
    }

    public void Stop()
    {
        if (listening) RemoveClipboardFormatListener(window);
        listening = false;
    }

    // Windows privacy formats are serialized DWORDs. Treat a malformed
    // opt-out marker as private rather than exporting the associated text.
    static bool Restricted(uint format)
    {
        if (!IsClipboardFormatAvailable(format)) return false;
        IntPtr handle = GetClipboardData(format);
        if (handle == IntPtr.Zero || GlobalSize(handle).ToUInt64() < 4) return true;
        IntPtr data = GlobalLock(handle);
        if (data == IntPtr.Zero) return true;
        try { return Marshal.ReadInt32(data) != 1; }
        finally { GlobalUnlock(handle); }
    }

    // False requests a short retry. A stale sequence, a private clipboard
    // or an unsupported format is a completed read with no text.
    public bool TryRead(uint expected, out string text)
    {
        return Read(expected, false, out text);
    }

    // An explicit paste works even when continuous synchronization is off.
    // It can also use a phone-originated copy excluded from Windows history.
    internal static string ReadPaste(IntPtr hwnd)
    {
        var source = new WindowsClipboard(hwnd);
        uint sequence = source.Sequence;
        string text;
        for (int i = 0; i < 4; i++)
        {
            if (source.Read(sequence, true, out text)) return text;
            System.Threading.Thread.Sleep(6);
        }
        return null;
    }

    bool Read(uint expected, bool explicitPaste, out string text)
    {
        text = null;
        if ((!listening && !explicitPaste) || expected != Sequence) return true;
        if (!OpenClipboard(window)) return false;
        try
        {
            if (expected != Sequence || IsClipboardFormatAvailable(FileDrop) ||
                !IsClipboardFormatAvailable(UnicodeText)) return true;
            if (!explicitPaste && (GetClipboardOwner() == window || IsClipboardFormatAvailable(exclude) ||
                Restricted(history) || Restricted(cloud))) return true;

            IntPtr handle = GetClipboardData(UnicodeText);
            if (handle == IntPtr.Zero) return true;
            int count = (int)Math.Min(GlobalSize(handle).ToUInt64() / 2, (ulong)ClipboardFrames.MaxTextBytes + 1);
            if (count < 2) return true;
            IntPtr data = GlobalLock(handle);
            if (data == IntPtr.Zero) return true;
            try
            {
                // CF_UNICODETEXT must terminate inside its allocation. The
                // allocation may be rounded up beyond the actual text.
                char[] chars = new char[count];
                Marshal.Copy(data, chars, 0, count);
                int length = Array.IndexOf(chars, '\0');
                if (length > 0 && expected == Sequence) text = new string(chars, 0, length);
            }
            finally { GlobalUnlock(handle); }
            return true;
        }
        finally { CloseClipboard(); }
    }

    // Keep a short-lived native copy only for Unicode text. Do not enumerate
    // private formats or deserialize clipboard objects on the UI thread.
    static IntPtr BackupText(IntPtr source)
    {
        if (source == IntPtr.Zero) return IntPtr.Zero;
        ulong bytes = GlobalSize(source).ToUInt64();
        if (bytes < 2 || bytes > MaxBackupBytes) return IntPtr.Zero;
        return OleDuplicateData(source, (ushort)UnicodeText, MoveableZeroed);
    }

    static bool Transfer(Func<uint, IntPtr, IntPtr> set, uint format, ref IntPtr handle)
    {
        if (set(format, handle) == IntPtr.Zero) return false;
        handle = IntPtr.Zero; // Windows now owns this allocation.
        return true;
    }

    static bool PublishText(Func<uint, IntPtr, IntPtr> set, uint exclude,
        ref IntPtr marker, ref IntPtr payload, ref IntPtr previous)
    {
        bool protectedWrite = Transfer(set, exclude, ref marker);
        if (protectedWrite && Transfer(set, UnicodeText, ref payload)) return true;

        // Roll back before closing the clipboard. The previous text may also
        // be private, so never restore without the history/cloud exclusion.
        if (previous != IntPtr.Zero && (protectedWrite || Transfer(set, exclude, ref marker)))
            Transfer(set, UnicodeText, ref previous);
        return false;
    }

    public bool TryWrite(uint expected, string text)
    {
        if (!listening || expected != Sequence || String.IsNullOrEmpty(text) ||
            text.Length > ClipboardFrames.MaxTextBytes * 2 || text.IndexOf('\0') >= 0) return true;
        // Prepare both handles before emptying the clipboard. Windows takes
        // ownership only after each successful SetClipboardData call.
        IntPtr marker = IntPtr.Zero, payload = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            marker = GlobalAlloc(MoveableZeroed, new UIntPtr(4u));
            payload = GlobalAlloc(MoveableZeroed, new UIntPtr((uint)(2 * (text.Length + 1))));
            if (marker == IntPtr.Zero || payload == IntPtr.Zero) return false;
            IntPtr data = GlobalLock(payload);
            if (data == IntPtr.Zero) return false;
            try { Marshal.Copy(text.ToCharArray(), 0, data, text.Length); }
            finally { GlobalUnlock(payload); }

            if (!OpenClipboard(window)) return false;
            try
            {
                if (!listening || expected != Sequence) return true;
                if (!IsClipboardFormatAvailable(FileDrop) && IsClipboardFormatAvailable(UnicodeText))
                {
                    previous = BackupText(GetClipboardData(UnicodeText));
                    // A delayed renderer may have changed the sequence.
                    if (!listening || expected != Sequence) return true;
                    if (previous == IntPtr.Zero) return true;
                }
                Func<uint, IntPtr, IntPtr> set = SetClipboardData;
                if (!EmptyClipboard()) return false;
                return PublishText(set, exclude, ref marker, ref payload, ref previous);
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            if (marker != IntPtr.Zero) GlobalFree(marker);
            if (payload != IntPtr.Zero) GlobalFree(payload);
            if (previous != IntPtr.Zero) GlobalFree(previous);
        }
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr source, ushort format, uint flags);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
}
