using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

internal interface IClipboardChannel : IDisposable
{
    void Start(Action ready, Action<string> receive, Action failed);
}

// scrcpy 5.1 registers its Android listener only at server startup. A separate
// control-only instance lets us stop that listener without touching the viewer.
// It never requests the existing clipboard, injects input or powers on the phone.
internal sealed class ClipboardChannel : IClipboardChannel
{
    readonly string serial;
    readonly string jar, socket, id;
    volatile bool stopped;
    volatile TcpClient reader;

    internal ClipboardChannel(string target)
    {
        if (!PhoneLink.IsMdnsId(target) && !PhoneLink.IsEndpoint(target))
            throw new ArgumentException("Invalid clipboard target.", "target");
        serial = target;
        var nonce = Guid.NewGuid();
        id = (BitConverter.ToUInt32(nonce.ToByteArray(), 0) & 0x7fffffff).ToString("x8");
        socket = "localabstract:scrcpy_" + id;
        jar = "/data/local/tmp/droiddeck-clip-" + nonce.ToString("N") + ".jar";
    }

    Process Adb(string args)
    {
        var info = new ProcessStartInfo(Path.Combine(Program.Bin, "adb.exe"), "-s " + serial + " " + args) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Program.Bin,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string name in new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_ADB_SERVER_PORT" })
            info.EnvironmentVariables.Remove(name);
        return Process.Start(info);
    }

    string Command(string args)
    {
        using (var p = Adb(args))
        {
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(4500))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                throw new IOException("Clipboard transport timeout.");
            }
            if (p.ExitCode != 0 || !output.Wait(500) || !error.Wait(500))
                throw new IOException("Clipboard transport failed.");
            return output.Result.Trim();
        }
    }

    // Drop only this instance's mapping. Its existing TCP stream stays alive.
    void RemoveForward(int port)
    {
        foreach (string row in Command("forward --list").Split('\n'))
        {
            string[] parts = row.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[2] != socket || !parts[1].StartsWith("tcp:", StringComparison.Ordinal)) continue;
            int found;
            if (Int32.TryParse(parts[1].Substring(4), out found) && found > 0 && found <= 65535 &&
                (port == 0 || port == found)) Command("forward --remove tcp:" + found);
        }
    }

    TcpClient Connect(Process server, int port)
    {
        // adb accepts then closes the TCP stream until the abstract socket is
        // listening. The startup deadline must not limit a healthy session.
        var timer = Stopwatch.StartNew();
        while (!server.HasExited && timer.ElapsedMilliseconds < 5000)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 1400;
                if (client.GetStream().ReadByte() == 0)
                {
                    client.ReceiveTimeout = 0;
                    return client;
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            client.Close();
            Thread.Sleep(60);
        }
        throw new IOException("No clipboard listener.");
    }

    void Run(Action ready, Action<string> receive)
    {
        int port = 0;
        bool remove = true;
        Process server = null;
        try
        {
            if (!Int32.TryParse(Command("forward tcp:0 " + socket), NumberStyles.None, CultureInfo.InvariantCulture,
                                out port) || port < 1 || port > 65535)
                throw new IOException("Invalid clipboard port.");
            if (stopped) return;
            Command("push scrcpy-server " + jar);
            // Finish the handshake even if cancelled during push. scrcpy's
            // CleanUp owns this private classpath and removes it on startup.
            server = Adb("shell -T CLASSPATH=" + jar + " app_process / com.genymobile.scrcpy.Server 5.1 scid=" + id +
                " tunnel_forward=true log_level=error video=false audio=false control=true send_dummy_byte=true" +
                " send_device_meta=false clipboard_autosync=true power_on=false cleanup=true");
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();
            using (var client = Connect(server, port))
            {
                reader = client;
                if (stopped) return;
                RemoveForward(port);
                remove = false;
                if (stopped) return;
                ready();
                ReadMessages(client.GetStream(), text => { if (!stopped) receive(text); });
            }
        }
        finally
        {
            reader = null;
            if (server != null)
            {
                using (server)
                    if (!server.WaitForExit(1500)) try { server.Kill(); } catch (InvalidOperationException) { }
            }
            if (remove) RemoveForward(port);
        }
    }

    public void Start(Action ready, Action<string> receive, Action failed)
    {
        new Thread(delegate()
        {
            try { if (!stopped) Run(ready, receive); }
            catch (Exception ex) { if (!stopped) Trace.WriteLine("Clipboard listener: " + ex.GetType().Name); }
            if (!stopped) failed();
        }) { Name = "DroidDeck clipboard", IsBackground = true }.Start();
    }

    internal static void ReadMessages(Stream input, Action<string> receive)
    {
        byte[] buffer = new byte[ClipboardFrames.MaxSize];
        int used = 0;
        while (true)
        {
            int count = input.Read(buffer, used, buffer.Length - used);
            if (count == 0) return;
            used += count;
            int offset = 0;
            while (offset < used)
            {
                int size = ClipboardFrames.NextSize(buffer, offset, used - offset);
                if (size == 0) break;
                if (buffer[offset] == ClipboardFrames.Clipboard)
                {
                    string text = ClipboardFrames.Decode(buffer, offset, size);
                    if (text != null) receive(text);
                }
                offset += size;
            }
            used -= offset;
            if (used > 0 && offset > 0) Buffer.BlockCopy(buffer, offset, buffer, 0, used);
        }
    }

    public void Dispose()
    {
        stopped = true;
        var client = reader;
        if (client != null) client.Close();
    }
}
