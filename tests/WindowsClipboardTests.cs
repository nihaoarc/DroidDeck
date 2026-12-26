using System;
using System.Runtime.InteropServices;

internal sealed partial class WindowsClipboard
{
    static void CheckWrite(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException("Windows clipboard: " + reason);
    }

    internal static void TestWrites()
    {
        // Use real native memory, but never open the user's clipboard.
        IntPtr original = GlobalAlloc(MoveableZeroed, new UIntPtr(32u));
        IntPtr copy = IntPtr.Zero;
        try
        {
            IntPtr data = GlobalLock(original);
            CheckWrite(data != IntPtr.Zero, "lock source");
            try { Marshal.WriteInt16(data, (short)'中'); }
            finally { GlobalUnlock(original); }
            copy = BackupText(original);
            CheckWrite(copy != IntPtr.Zero && copy != original, "independent backup");
            GlobalFree(original);
            original = IntPtr.Zero;
            data = GlobalLock(copy);
            CheckWrite(data != IntPtr.Zero, "lock backup");
            try { CheckWrite(Marshal.PtrToStringUni(data) == "中", "backup survived empty"); }
            finally { GlobalUnlock(copy); }
        }
        finally
        {
            if (original != IntPtr.Zero) GlobalFree(original);
            if (copy != IntPtr.Zero) GlobalFree(copy);
        }

        var large = GlobalAlloc(MoveableZeroed, new UIntPtr((uint)MaxBackupBytes + 1));
        try { CheckWrite(large != IntPtr.Zero && BackupText(large) == IntPtr.Zero, "backup size limit"); }
        finally { if (large != IntPtr.Zero) GlobalFree(large); }

        // A leading ! simulates a rejected SetClipboardData call.
        CheckPublish("marker new", true);
        CheckPublish("!marker marker old", false);
        CheckPublish("marker !new old", false);
        CheckPublish("!marker !marker", false);
        CheckPublish("marker !new !old", false);
        CheckPublish("marker !new", false, false);
        Console.WriteLine("PASS native text backup, protected rollback and clipboard handle ownership");
    }

    static void CheckPublish(string order, bool success, bool backup = true)
    {
        const uint privacy = 0xc000;
        IntPtr marker = new IntPtr(1), payload = new IntPtr(2), previous = backup ? new IntPtr(3) : IntPtr.Zero;
        string[] steps = order.Split(' ');
        int index = 0;
        var accepted = new bool[4];
        Func<uint, IntPtr, IntPtr> set = (format, handle) =>
        {
            int id = handle.ToInt32();
            string name = id == 1 ? "marker" : id == 2 ? "new" : "old";
            CheckWrite(id > 0 && !accepted[id] && format == (id == 1 ? privacy : UnicodeText), "invalid transfer");
            CheckWrite(index < steps.Length && steps[index].TrimStart('!') == name, "write order " + order);
            accepted[id] = !steps[index++].StartsWith("!");
            return accepted[id] ? handle : IntPtr.Zero;
        };
        bool result = PublishText(set, privacy, ref marker, ref payload, ref previous);
        CheckWrite(result == success && index == steps.Length && (marker == IntPtr.Zero) == accepted[1] &&
            (payload == IntPtr.Zero) == accepted[2] && (previous == IntPtr.Zero) == (!backup || accepted[3]),
            "handle ownership " + order);
    }
}
