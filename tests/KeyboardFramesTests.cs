using System;
using System.Text;

internal static class KeyboardFramesTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Keyboard report: " + reason);
    }

    static void State(byte[] bytes, int offset, int modifiers, params byte[] keys)
    {
        Check(bytes != null && bytes.Length >= offset + 13 &&
            ControlFrames.NextSize(bytes, offset, bytes.Length - offset) == 13 &&
            bytes[offset] == 13 && bytes[offset + 1] == 0 && bytes[offset + 2] == 1 &&
            bytes[offset + 3] == 0 && bytes[offset + 4] == 8 &&
            bytes[offset + 5] == modifiers && bytes[offset + 6] == 0, "header and modifiers");
        for (int i = 0; i < 6; ++i)
            Check(bytes[offset + 7 + i] == (i < keys.Length ? keys[i] : 0), "six key slots");
    }

    static void CtrlV(byte[] bytes, int offset)
    {
        Check(bytes.Length == offset + 52, "one Ctrl+V");
        State(bytes, offset, 1);
        State(bytes, offset + 13, 1, 0x19);
        State(bytes, offset + 26, 1);
        State(bytes, offset + 39, 0);
    }

    static void CheckPaste(byte[] bytes, string text)
    {
        int size = ControlFrames.NextSize(bytes, 0, bytes.Length);
        Check(size == 14 + Encoding.UTF8.GetByteCount(text) && bytes[0] == 9 &&
            Encoding.UTF8.GetString(bytes, 14, size - 14) == text, "one exact clipboard payload");
        for (int i = 1; i <= 9; ++i) Check(bytes[i] == 0, "no ACK and no implicit paste");
        CtrlV(bytes, size);
    }

    internal static void Run()
    {
        State(KeyboardFrames.Report(0), 0, 0);
        State(KeyboardFrames.Report(0x22, 0, 4, 4, 0xe0, 26), 0, 0x22, 4, 26);
        State(KeyboardFrames.Report(1, 4, 5, 6, 7, 8, 9, 10), 0, 1, 1, 1, 1, 1, 1, 1);
        CtrlV(KeyboardFrames.Tap(KeyboardFrames.Usage('V', false), 1), 0);
        byte[] back = KeyboardFrames.Tap(KeyboardFrames.Usage(8, false));
        Check(back.Length == 26, "single key down/up");
        State(back, 0, 0, 0x2a);
        State(back, 13, 0);
        State(KeyboardFrames.Tap(KeyboardFrames.Usage(13, false)), 0, 0, 0x28);
        Check(KeyboardFrames.Usage(13, true) == 0x58 && KeyboardFrames.Usage(0x25, true) == 0x50 &&
            KeyboardFrames.Usage(0x2e, true) == 0x4c && KeyboardFrames.Usage(0x7b, false) == 0x45 &&
            KeyboardFrames.Usage(0x60, false) == 0x62 && KeyboardFrames.Usage(0x69, false) == 0x61 &&
            KeyboardFrames.Usage(0x11, false) == 0 && KeyboardFrames.Usage(-1, false) == 0 &&
            KeyboardFrames.Tap(0) == null, "editing, keypad, function keys and unknown VK");

        var seen = new System.Collections.Generic.HashSet<char>();
        for (int vk = 0; vk < 256; ++vk)
            foreach (bool shift in new[] {false,true})
            {
                char ch = KeyboardFrames.Printable(vk,shift);
                if (ch != 0) seen.Add(ch);
            }
        Check(seen.Count == 95 && KeyboardFrames.Printable('D',false) == 'd' &&
            KeyboardFrames.Printable('7',true) == '&' && KeyboardFrames.Printable(13,false) == 0,
            "all 95 printable directed keys and no Return");
        foreach (char c in seen)
        {
            var sequence = KeyboardFrames.Characters(c.ToString());
            Check(sequence != null && (sequence.Length == 26 || sequence.Length == 52), "missing printable key");
            for (int i = 0; i < sequence.Length; i += 13)
                Check(sequence[i] == 13 && (sequence[i+5] & 1) == 0, "typing must never set clipboard or press Ctrl");
        }
        byte[] letters = KeyboardFrames.Characters("nihao ");
        State(letters, 0, 0, 0x11);
        State(letters, 26 * 5, 0, 0x2c);
        State(KeyboardFrames.ShiftTap(), 0, 2);
        State(KeyboardFrames.ShiftTap(), 13, 0);
        Check(KeyboardFrames.Characters("a中文") == null && KeyboardFrames.Characters("🙂") == null,
            "unsupported text must never silently paste");
        Console.WriteLine("PASS all 95 printable characters are key reports only, no clipboard writes");
        foreach (string value in new[] { "A中文🙂", "a\rb", "a\nb", new string('z', 17) })
            CheckPaste(KeyboardFrames.Paste(value), value);
        CheckPaste(KeyboardFrames.Paste("v"), "v");
        foreach (string bad in new[] { null, "", "a\0b", "\ud800", new string('x', ClipboardFrames.MaxTextBytes + 1) })
            Check(KeyboardFrames.Paste(bad) == null,
                "invalid text must never paste old clipboard contents");
    }
}
