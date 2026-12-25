using System;
using System.IO;

internal static class ClipboardFramesTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Clipboard framing: " + reason);
    }

    static void Reject(params byte[] bytes)
    {
        try { ClipboardFrames.NextSize(bytes, 0, bytes.Length); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid device header accepted");
    }

    static void Frame(byte[] message, string text)
    {
        const int offset = 3;
        byte[] bytes = new byte[offset + message.Length + 9];
        Array.Copy(message, 0, bytes, offset, message.Length);
        bytes[offset + message.Length] = 1; // a complete ACK follows this frame
        for (int i = 0; i < message.Length; i++)
            Check(ClipboardFrames.NextSize(bytes, offset, i) == 0, "incomplete message");
        Check(ClipboardFrames.NextSize(bytes, offset, message.Length) == message.Length &&
            ClipboardFrames.NextSize(bytes, offset, message.Length + 9) == message.Length &&
            ClipboardFrames.NextSize(bytes, offset + message.Length, 9) == 9, "coalesced messages");
        Check(ClipboardFrames.Decode(bytes, offset, message.Length) == text, "decoded payload");
        Check(ClipboardFrames.Decode(bytes, offset, message.Length - 1) == null &&
            ClipboardFrames.Decode(bytes, offset, message.Length + 1) == null, "wrong slice");
    }

    internal static void Run()
    {
        const string text = "中\U0001F642\r\n ";
        byte[] expected = { 9, 0,0,0,0,0,0,0,0, 0, 0,0,0,10, 0xE4,0xB8,0xAD, 0xF0,0x9F,0x99,0x82, 13,10,32 };
        byte[] frame = ClipboardFrames.Encode(text);
        Check(frame != null && frame.Length == expected.Length &&
            ControlFrames.NextSize(frame, 0, frame.Length) == frame.Length, "SET_CLIPBOARD size");
        for (int i = 0; i < expected.Length; ++i)
            Check(frame[i] == expected[i], "no ACK, no paste, strict UTF-8");
        Frame(new byte[] { 0, 0,0,0,10, 0xE4,0xB8,0xAD, 0xF0,0x9F,0x99,0x82, 13,10,32 }, text);
        Frame(new byte[] { 1, 0,1,2,3,4,5,6,7 }, null);
        Frame(new byte[] { 2, 0xFF,0xFE, 0,3, 0,1,2 }, null);
        byte[] report = new byte[5 + UInt16.MaxValue];
        report[0] = 2;
        report[3] = report[4] = 255;
        Frame(report, null);
        Console.WriteLine("PASS clipboard UTF-8, no automatic paste, fragmented and coalesced clipboard, ACK and UHID");

        foreach (string bad in new[] { null, "", "x\0y", "\ud800", "\udc00", new string('中', 87377) })
            Check(ClipboardFrames.Encode(bad) == null, "invalid or oversized host text");
        Frame(new byte[] { 0, 0,0,0,0 }, null);
        Frame(new byte[] { 0, 0,0,0,2, 65,0 }, null);
        Frame(new byte[] { 0, 0,0,0,2, 0xF0,0x9F }, null);
        Frame(new byte[] { 0, 0,0,0,3, 0xED,0xA0,0x80 }, null);
        Reject(3);
        Reject(0, 0,4,0,0);
        Reject(0, 255,255,255,255);
        const int limit = 262130;
        string longest = new string('a', limit);
        frame = ClipboardFrames.Encode(longest);
        Check(frame != null && frame.Length == 262144 && ControlFrames.NextSize(frame, 0, frame.Length) == 262144 &&
            ClipboardFrames.Encode(longest + "b") == null, "maximum host packet");
        byte[] device = new byte[262144];
        Buffer.BlockCopy(frame, 10, device, 1, 4 + limit);
        Check(ClipboardFrames.Decode(device, 0, 5 + limit) == longest, "maximum lossless text");
        device[4] = 251; // server's 262139-byte limit, possibly already truncated
        for (int i = 5 + limit; i < device.Length; ++i) device[i] = 65;
        Frame(device, null);
        Console.WriteLine("PASS clipboard limits and rejection of invalid Unicode, NUL, malformed and truncated data");
    }
}
