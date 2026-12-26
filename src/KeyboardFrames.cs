using System;
using System.Collections.Generic;

// scrcpy 5.1 keyboard_uhid.c uses keyboard id 1 and an eight-byte boot
// keyboard report. Every report replaces the entire previous key state.
internal static class KeyboardFrames
{
    const byte Control = 1, V = 0x19;
    const int Width = 13, FirstKey = 7;

    internal static byte[] Report(byte modifiers, params byte[] usages)
    {
        byte[] frame = { 13, 0,1, 0,8, modifiers,0, 0,0,0,0,0,0 };
        int end = FirstKey;
        if (usages == null) return frame;
        foreach (byte key in usages)
        {
            if (key < 4 || key > 0x65 || Array.IndexOf(frame, key, FirstKey, end - FirstKey) >= 0) continue;
            if (end == frame.Length)
            {
                // Same ErrorRollOver representation as hid/hid_keyboard.c.
                for (int i = FirstKey; i < end; ++i) frame[i] = 1;
                break;
            }
            frame[end++] = key;
        }
        return frame;
    }

    internal static byte[] Tap(byte usage, byte modifiers = 0)
    {
        if (usage < 4 || usage > 0x65) return null;
        var bytes = new List<byte>(modifiers == 0 ? Width * 2 : Width * 4);
        if (modifiers != 0) bytes.AddRange(Report(modifiers));
        bytes.AddRange(Report(modifiers, usage));
        if (modifiers != 0) bytes.AddRange(Report(modifiers));
        bytes.AddRange(Report(0));
        return bytes.ToArray();
    }

    internal static byte[] ShiftTap()
    {
        var bytes = new List<byte>(Width * 2);
        bytes.AddRange(Report(2));
        bytes.AddRange(Report(0));
        return bytes.ToArray();
    }

    // Windows WM_CHAR can also arrive without WM_KEYDOWN. Map US key
    // legends to HID reports without touching either clipboard.
    static readonly byte[][] ascii = BuildAscii();
    static byte[][] BuildAscii()
    {
        var keys = new byte[128][];
        for (int vk = 0; vk < 256; vk++)
        {
            if (vk >= 0x60 && vk <= 0x69) continue;
            for (byte shift = 0; shift <= 1; shift++)
            {
                char c = Printable(vk, shift == 1);
                if (c != 0 && keys[c] == null)
                    keys[c] = Tap(Usage(vk, false), (byte)(shift * 2));
            }
        }
        return keys;
    }

    internal static byte[] Characters(string text)
    {
        if (String.IsNullOrEmpty(text) || text.Length > ControlFrames.MaxSize / (4 * Width)) return null;
        var result = new List<byte>();
        foreach (char c in text)
        {
            if (c >= ascii.Length || ascii[c] == null) return null;
            result.AddRange(ascii[c]);
        }
        return result.ToArray();
    }

    internal static byte[] Paste(string text)
    {
        // Keep SET_CLIPBOARD (paste=false) and the physical Ctrl+V together.
        // A failed encoding must never paste the phone's previous clipboard.
        byte[] clip = ClipboardFrames.Encode(text);
        if (clip == null) return null;
        byte[] keys = Tap(V, Control);
        byte[] result = new byte[clip.Length + keys.Length];
        Buffer.BlockCopy(clip, 0, result, 0, clip.Length);
        Buffer.BlockCopy(keys, 0, result, clip.Length, keys.Length);
        return result;
    }

    // A directed key without a Windows text event uses the standard US
    // legends. Focused text uses the actual Windows keyboard layout/IME.
    internal static char Printable(int vk, bool shift)
    {
        if (vk >= 'A' && vk <= 'Z') return (char)(shift ? vk : vk + 32);
        if (vk >= '0' && vk <= '9') return shift ? ")!@#$%^&*("[vk - '0'] : (char)vk;
        if (vk >= 0x60 && vk <= 0x69) return (char)('0' + vk - 0x60);
        if (vk == 0x20) return ' ';
        const string keys = "\u00bd\u00bb\u00db\u00dd\u00dc\u00ba\u00de\u00c0\u00bc\u00be\u00bf";
        int n = keys.IndexOf((char)vk);
        if (n >= 0) return (shift ? "_+{}|:\"~<>?" : "-=[]\\;'\u0060,./")[n];
        return '\0';
    }

    // VK_* to keyboard-page usage. Modifiers belong in the report's first
    // payload byte and must never appear in the six regular key slots.
    internal static byte Usage(int vk, bool extended)
    {
        if (vk >= 'A' && vk <= 'Z') return (byte)(4 + vk - 'A');
        if (vk >= '1' && vk <= '9') return (byte)(0x1e + vk - '1');
        if (vk >= 0x70 && vk <= 0x7b) return (byte)(0x3a + vk - 0x70); // F1..F12
        if (vk >= 0x61 && vk <= 0x69) return (byte)(0x59 + vk - 0x61); // keypad 1..9
        switch (vk)
        {
            case '0': return 0x27;
            case 0x08: return 0x2a; // Backspace
            case 0x09: return 0x2b; // Tab
            case 0x0c: return 0x5d; // Clear (keypad 5)
            case 0x0d: return extended ? (byte)0x58 : (byte)0x28;
            case 0x13: return 0x48; // Pause
            case 0x14: return 0x39; // Caps Lock
            case 0x1b: return 0x29; // Escape
            case 0x20: return 0x2c; // Space
            case 0x21: return 0x4b; // Page Up
            case 0x22: return 0x4e; // Page Down
            case 0x23: return 0x4d; // End
            case 0x24: return 0x4a; // Home
            case 0x25: return 0x50; // Left
            case 0x26: return 0x52; // Up
            case 0x27: return 0x4f; // Right
            case 0x28: return 0x51; // Down
            case 0x2c: return 0x46; // Print Screen
            case 0x2d: return 0x49; // Insert
            case 0x2e: return 0x4c; // Delete
            case 0x5d: return 0x65; // Menu
            case 0x60: return 0x62; // keypad 0
            case 0x6a: return 0x55; // keypad *
            case 0x6b: return 0x57; // keypad +
            case 0x6d: return 0x56; // keypad -
            case 0x6e: return 0x63; // keypad .
            case 0x6f: return 0x54; // keypad /
            case 0x90: return 0x53; // Num Lock
            case 0x91: return 0x47; // Scroll Lock
            case 0xba: return 0x33; // ;
            case 0xbb: return 0x2e; // =
            case 0xbc: return 0x36; // ,
            case 0xbd: return 0x2d; // -
            case 0xbe: return 0x37; // .
            case 0xbf: return 0x38; // /
            case 0xc0: return 0x35; // grave
            case 0xdb: return 0x2f; // [
            case 0xdc: return 0x31; // backslash
            case 0xdd: return 0x30; // ]
            case 0xde: return 0x34; // apostrophe
            case 0xe2: return 0x64; // non-US backslash
            default: return 0;
        }
    }
}
