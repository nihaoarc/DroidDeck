using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// IP:port endpoints are reusable. Remember a choice only for a paired
// wireless service identity. Store just the switch, never clipboard text.
internal static class ClipboardSettings
{
    static string Setting(string root, string serial)
    {
        GameProfiles.CheckPath(root);
        using (var sha = SHA256.Create())
        {
            byte[] id = sha.ComputeHash(Encoding.ASCII.GetBytes(serial.TrimEnd('.')));
            return Path.Combine(root, "clipboard-" + BitConverter.ToString(id, 0, 16).Replace("-", "") + ".txt");
        }
    }

    internal static bool Load(string root, string serial)
    {
        if (!PhoneLink.IsMdnsId(serial)) return false;
        try
        {
            string path = Setting(root, serial);
            if (!File.Exists(path)) return false;
            GameProfiles.CheckPath(path);
            using (var stream = File.OpenRead(path)) return stream.Length == 1 && stream.ReadByte() == '1';
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return false;
    }

    internal static bool Save(string root, string serial, bool enabled)
    {
        if (!PhoneLink.IsMdnsId(serial)) return true; // Current session only.
        try
        {
            string path = Setting(root, serial);
            Directory.CreateDirectory(root);
            GameProfiles.Publish(path, new byte[] { (byte)(enabled ? '1' : '0') });
            return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return false;
    }
}
