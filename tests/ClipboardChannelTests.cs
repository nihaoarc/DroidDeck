using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class ClipboardChannelTests
{
    sealed class Chunks : MemoryStream
    {
        readonly int limit;
        internal Chunks(byte[] data, int limit) : base(data, false) { this.limit = limit; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) throw new InvalidOperationException("Clipboard reader has no buffer space");
            return base.Read(buffer, offset, Math.Min(count, limit));
        }
    }

    static byte[] Message(string text)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        int n = body.Length;
        byte[] bytes = new byte[5 + n];
        bytes[1] = (byte)(n >> 24);
        bytes[2] = (byte)(n >> 16);
        bytes[3] = (byte)(n >> 8);
        bytes[4] = (byte)n;
        Buffer.BlockCopy(body, 0, bytes, 5, n);
        return bytes;
    }

    static void Expect(byte[] bytes, int limit, params string[] expected)
    {
        var received = new List<string>();
        using (var input = new Chunks(bytes, limit))
            ClipboardChannel.ReadMessages(input, received.Add);
        if (received.Count != expected.Length)
            throw new InvalidOperationException("Clipboard channel: unexpected callback count");
        for (int i = 0; i < expected.Length; i++)
            if (received[i] != expected[i])
                throw new InvalidOperationException("Clipboard channel: payload or order mismatch");
    }

    static void Reject(params byte[] bytes)
    {
        try { Expect(bytes, 1); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Clipboard channel: invalid header accepted");
    }

    internal static void Run()
    {
        const string text = "中文\U0001F642\ntext";
        var wire = new List<byte>();
        wire.AddRange(new byte[] { 1,0,0,0,0,0,0,0,1 }); // ACK
        wire.AddRange(Message(text));
        wire.AddRange(new byte[] { 2,0,1,0,6, 0,0,0,0,1,65 }); // UHID with a frame-like payload
        wire.AddRange(Message(""));
        wire.AddRange(new byte[] { 0,0,0,0,2, 0xF0,0x9F }); // malformed UTF-8
        wire.AddRange(Message("A\0B"));
        wire.AddRange(Message(" "));
        wire.AddRange(Message(text)); // Distinct copies may carry the same text.
        wire.AddRange(new byte[] { 0,0,0,0,4,65,66 }); // EOF in a body
        Expect(new byte[0], 1);
        Expect(new byte[] { 0,0,0 }, 2);
        foreach (int chunk in new[] { 1, 4, 13, Int32.MaxValue })
            Expect(wire.ToArray(), chunk, text, " ", text);
        Console.WriteLine("PASS independent clipboard stream, fragmented Unicode, ACK/UHID, invalid text and EOF");

        string largest = new string('a', ClipboardFrames.MaxTextBytes);
        wire.Clear();
        wire.AddRange(Message("before"));
        wire.AddRange(Message(new string('b', ClipboardFrames.MaxSize - 5)));
        wire.AddRange(Message(largest));
        wire.AddRange(Message("after"));
        Expect(wire.ToArray(), 8191, "before", largest, "after");
        Expect(wire.ToArray(), Int32.MaxValue, "before", largest, "after");
        Reject(3);
        Reject(0,0,3,255,252); // 262140 bytes exceed the device payload limit by one.
        Reject(0,255,255,255,255);
        Console.WriteLine("PASS independent clipboard stream limits, buffer reuse and invalid headers");
    }
}
