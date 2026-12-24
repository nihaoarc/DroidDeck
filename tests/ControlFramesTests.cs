using System;
using System.IO;

internal static class ControlFramesTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Control framing: " + reason);
    }

    // Check every split even when the array contains readable data beyond the
    // requested slice. A payload byte equal to RESET_VIDEO is still just data.
    static void Frame(int size, params byte[] header)
    {
        const int offset = 3;
        byte[] buffer = new byte[offset + size + 1];
        for (int i = 0; i < buffer.Length; ++i) buffer[i] = 17;
        Array.Copy(header, 0, buffer, offset, header.Length);
        for (int count = 0; count < size; ++count)
            Check(ControlFrames.NextSize(buffer, offset, count) == 0, "partial frame");
        Check(ControlFrames.NextSize(buffer, offset, size) == size, "exact frame");
        Check(ControlFrames.NextSize(buffer, offset, size + 1) == size, "coalesced frame");
        Check(ControlFrames.NextSize(buffer, offset + size, 1) == 1, "following reset");
    }

    static void Reject(params byte[] header)
    {
        try { ControlFrames.NextSize(header, 0, header.Length); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid control frame accepted");
    }

    internal static void Run()
    {
        Check(ControlFrames.ResetVideo == 17 && ControlFrames.MaxSize == 262144, "scrcpy 5.1 constants");
        Check(ControlFrames.NextSize(new byte[1], 1, 0) == 0, "empty suffix");
        Frame(14, 0);
        Frame(32, 2);
        Frame(21, 3);
        foreach (byte type in new byte[] { 4, 8, 10, 18 }) Frame(2, type);
        foreach (byte type in new byte[] { 5, 6, 7, 11, 15, 17, 19, 20 }) Frame(1, type);
        Frame(3, 14);
        Frame(5, 21);
        Frame(5, 1, 0, 0, 0, 0);
        Frame(305, 1, 0, 0, 1, 44);
        Frame(262144, 9, 1, 2, 3, 4, 5, 6, 7, 8, 1, 0, 3, 255, 242);
        Frame(10, 12, 0, 1, 0, 2, 0, 3, 0, 0, 0);
        Frame(271, 12, 0, 1, 0, 2, 0, 3, 3, 65, 66, 67, 1, 2);
        byte[] device = new byte[137];
        device[0] = 12;
        device[7] = 127;
        device[135] = device[136] = 255;
        Frame(137 + 65535, device);
        Frame(20, 13, 0, 1, 0, 15);
        Frame(257, 16, 255);
        Frame(261, 22, 0, 0, 1, 0);
        Console.WriteLine("PASS all scrcpy 5.1 controls, split headers and coalesced frames");

        Reject(23);
        Reject(255);
        Reject(1, 0, 0, 1, 45);
        Reject(9, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 3, 255, 243);
        Reject(9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255);
        Reject(12, 0, 0, 0, 0, 0, 0, 128);
        Reject(13, 0, 1, 0, 16);
        Reject(22, 0, 0, 1, 1);
        Console.WriteLine("PASS unknown controls and malformed lengths rejected before buffering payload");
    }
}
