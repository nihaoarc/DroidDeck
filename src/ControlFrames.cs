using System;
using System.IO;

// Client-to-device framing for the bundled scrcpy 5.1. Keep in sync with
// app/src/control_msg.c (sc_control_msg_serialize) and hid/hid_event.h.
internal static class ControlFrames
{
    internal const byte ResetVideo = 17;
    internal const int MaxSize = 1 << 18;

    // A TCP read may split or combine messages. Inspect only type and length
    // fields. Zero means the caller must retain the incomplete suffix.
    internal static int NextSize(byte[] bytes, int offset, int available)
    {
        if (bytes == null) throw new ArgumentNullException("bytes");
        if (offset < 0 || offset > bytes.Length) throw new ArgumentOutOfRangeException("offset");
        if (available < 0 || available > bytes.Length - offset) throw new ArgumentOutOfRangeException("available");
        if (available == 0) return 0;

        int size;
        switch (bytes[offset])
        {
            case 0: size = 14; break; // Key
            case 1: return Variable(bytes, offset, available, 5, 4, 300); // Text
            case 2: size = 32; break; // Touch
            case 3: size = 21; break; // Scroll
            case 4:  // Back or screen on
            case 8:  // Get clipboard
            case 10: // Display power
            case 18: // Camera torch
                size = 2;
                break;
            case 5:  // Expand notifications
            case 6:  // Expand settings
            case 7:  // Collapse panels
            case 11: // Rotate
            case 15: // Keyboard settings
            case ResetVideo:
            case 19: // Zoom in
            case 20: // Zoom out
                return 1;
            case 9: return Variable(bytes, offset, available, 14, 4, MaxSize - 14); // Set clipboard
            case 12: // UHID create: the device name precedes the descriptor length.
                if (available < 8) return 0;
                int nameLength = bytes[offset + 7];
                if (nameLength > 127) throw new InvalidDataException("Invalid UHID name length.");
                return Variable(bytes, offset, available, 10 + nameLength, 2, UInt16.MaxValue);
            case 13: return Variable(bytes, offset, available, 5, 2, 15); // UHID input
            case 14: size = 3; break; // UHID destroy
            case 16: return Variable(bytes, offset, available, 2, 1, Byte.MaxValue); // Start app
            case 21: size = 5; break; // Resize display
            case 22: return Variable(bytes, offset, available, 5, 4, 256); // Scan file
            default: throw new InvalidDataException("Unknown scrcpy control message.");
        }
        return available < size ? 0 : size;
    }

    // The last 1, 2 or 4 bytes of each variable header are an unsigned big-endian count.
    static int Variable(byte[] bytes, int offset, int available, int header, int width, int limit)
    {
        if (available < header) return 0;
        uint length = 0;
        for (int i = header - width; i < header; i++)
            length = (length << 8) | bytes[offset + i];
        if (length > limit) throw new InvalidDataException("Invalid scrcpy control message length.");
        int size = header + (int)length;
        return available < size ? 0 : size;
    }
}
