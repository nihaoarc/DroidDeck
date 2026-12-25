using System;
using System.IO;
using System.Text;

// scrcpy 5.1: control_msg.c (host to device), DeviceMessageWriter.java
// (device to host). Both directions cap the complete message at 256 KiB.
internal static class ClipboardFrames
{
    internal const int MaxSize = ControlFrames.MaxSize;
    const int SetHeader = 14, DeviceHeader = 5;
    internal const int MaxTextBytes = MaxSize - SetHeader;
    internal const byte Clipboard = 0;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    internal static byte[] Encode(string text)
    {
        if (String.IsNullOrEmpty(text) || text.Length > MaxTextBytes || text.IndexOf('\0') >= 0) return null;
        try
        {
            int length = Utf8.GetByteCount(text);
            if (length > MaxTextBytes) return null;
            byte[] frame = new byte[SetHeader + length];
            frame[0] = 9; // SET_CLIPBOARD. Zero sequence = no ACK. Byte 9 = no paste.
            frame[10] = (byte)(length >> 24);
            frame[11] = (byte)(length >> 16);
            frame[12] = (byte)(length >> 8);
            frame[13] = (byte)length;
            Utf8.GetBytes(text, 0, text.Length, frame, SetHeader);
            return frame;
        }
        catch (EncoderFallbackException) { return null; }
    }

    static uint TextLength(byte[] bytes, int offset)
    {
        return ((uint)bytes[offset + 1] << 24) | ((uint)bytes[offset + 2] << 16) |
               ((uint)bytes[offset + 3] << 8) | bytes[offset + 4];
    }

    // Never scan for a type byte inside a partial message. An unrelated ACK
    // or UHID report in the same TCP read must reach the viewer unchanged.
    internal static int NextSize(byte[] bytes, int offset, int available)
    {
        if (bytes == null) throw new ArgumentNullException("bytes");
        if (offset < 0 || offset > bytes.Length) throw new ArgumentOutOfRangeException("offset");
        if (available < 0 || available > bytes.Length - offset) throw new ArgumentOutOfRangeException("available");
        if (available == 0) return 0;
        int size;
        switch (bytes[offset])
        {
            case Clipboard:
                if (available < DeviceHeader) return 0;
                uint length = TextLength(bytes, offset);
                if (length > MaxSize - DeviceHeader) throw new InvalidDataException("Invalid device clipboard length.");
                size = DeviceHeader + (int)length;
                break;
            case 1: size = 9; break; // ACK_CLIPBOARD, 64-bit sequence
            case 2: // UHID_OUTPUT, 16-bit id and 16-bit payload length
                if (available < 5) return 0;
                size = 5 + (bytes[offset + 3] << 8) + bytes[offset + 4];
                break;
            default: throw new InvalidDataException("Unknown scrcpy device message.");
        }
        return size <= available ? size : 0;
    }

    internal static string Decode(byte[] bytes, int offset, int size)
    {
        // Use the smaller bidirectional text limit. Android may already have
        // truncated text near its larger device-message limit at a UTF-8 boundary.
        if (bytes == null || offset < 0 || size <= DeviceHeader || size > DeviceHeader + MaxTextBytes ||
            offset > bytes.Length - size || bytes[offset] != Clipboard ||
            TextLength(bytes, offset) != size - DeviceHeader) return null;
        try
        {
            string text = Utf8.GetString(bytes, offset + DeviceHeader, size - DeviceHeader);
            return text.IndexOf('\0') < 0 ? text : null;
        }
        catch (DecoderFallbackException) { return null; }
    }
}
