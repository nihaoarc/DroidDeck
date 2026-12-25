using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

// A per-viewer loopback tunnel for the pinned scrcpy 5.1 protocol. Forward
// video/audio unchanged. Serialize resets and clipboard updates with whole messages,
// without simulating global shortcuts or intercepting desktop input.
internal sealed partial class ViewerRelay : IDisposable
{
    readonly TcpListener listener;
    readonly int adbPort;
    readonly List<TcpClient> clients = new List<TcpClient>();
    readonly object writeGate = new object();
    readonly Stopwatch clock = Stopwatch.StartNew();
    volatile NetworkStream control;
    volatile bool disposed;
    volatile bool SyncClipboard;
    byte[] pendingClipboard;
    int pid;
    long lastMotion = -1;
    internal long LastMotion { get { return Interlocked.Read(ref lastMotion); } }
    internal void Motion() { Interlocked.Exchange(ref lastMotion, Now); }
    internal readonly VideoTiming Video = new VideoTiming();
    internal long Now { get { return clock.ElapsedMilliseconds; } }
    internal bool Connected { get { return !disposed && control != null; } }
    internal string Arguments { get; private set; }

    static TcpListener Listen()
    {
        var server = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        server.Start(3);
        return server;
    }

    internal ViewerRelay()
    {
        listener = Listen();
        try
        {
            // scrcpy creates its own forward on this port before connecting.
            var reservation = Listen();
            try { adbPort = ((IPEndPoint)reservation.LocalEndpoint).Port; }
            finally { reservation.Stop(); }
            Arguments = String.Format(CultureInfo.InvariantCulture,
                " --force-adb-forward --port={0} --tunnel-host=127.0.0.1 --tunnel-port={1}",
                adbPort, ((IPEndPoint)listener.LocalEndpoint).Port);
        }
        catch { listener.Stop(); throw; }
    }

    internal void Start(int viewerPid)
    {
        pid = viewerPid;
        StartWorker(Connect);
    }

    void StartWorker(Action action)
    {
        new Thread(delegate()
        {
            try { action(); }
            catch (Exception ex)
            {
                if (!disposed) Trace.WriteLine("Viewer relay: " + ex.GetType().Name);
                Dispose();
            }
        }) { Name = "DroidDeck viewer channel", IsBackground = true }.Start();
    }

    TcpClient Track(TcpClient client)
    {
        try { client.NoDelay = true; }
        catch { client.Close(); throw; }
        lock (clients)
        {
            if (disposed) { client.Close(); throw new ObjectDisposedException("ViewerRelay"); }
            clients.Add(client);
        }
        return client;
    }

    TcpClient OpenForward()
    {
        var client = Track(new TcpClient(AddressFamily.InterNetwork));
        try { client.Connect(IPAddress.Loopback, adbPort); }
        catch { Drop(client); throw; }
        return client;
    }

    TcpClient AcceptViewer()
    {
        while (true)
        {
            TcpClient client;
            try { client = Track(listener.AcceptTcpClient()); }
            catch (SocketException ex)
            {
                // A queued peer can disappear before Accept or NoDelay.
                if (ex.SocketErrorCode == SocketError.ConnectionReset ||
                    ex.SocketErrorCode == SocketError.ConnectionAborted) continue;
                throw;
            }
            if (IsViewerSocket(client.Client, pid)) return client;
            Drop(client);
        }
    }

    void Drop(TcpClient client)
    {
        if (client == null) return;
        lock (clients) clients.Remove(client);
        client.Close();
    }

    void Connect()
    {
        TcpClient video, fromPhone;
        while (true)
        {
            video = AcceptViewer();
            fromPhone = null;
            // Before the Android server starts listening, adb may accept then
            // close. Mirror that EOF so scrcpy can use its own retry budget.
            try
            {
                fromPhone = OpenForward();
                fromPhone.ReceiveTimeout = 3500;
                if (fromPhone.GetStream().ReadByte() == 0) break;
            }
            catch (IOException) { }
            catch (SocketException) { }
            Drop(video);
            Drop(fromPhone);
        }
        fromPhone.ReceiveTimeout = 0;
        // scrcpy removes the adb forward as soon as it has connected all three
        // sockets. Establish the upstream connections before replying to it.
        TcpClient audioPhone = OpenForward(), controlPhone = OpenForward();
        video.GetStream().WriteByte(0);
        TcpClient audio = AcceptViewer(), commands = AcceptViewer();
        listener.Stop();
        controlPhone.SendTimeout = 3000;
        control = controlPhone.GetStream();
        StartWorker(delegate { ForwardAudio(audioPhone, audio); });
        // Control EOF ends the session in either direction. On viewer exit
        // the Android controller needs EOF even when all media is idle.
        StartWorker(delegate {
            // The primary server always has autosync disabled. Preserve
            // explicit copy shortcuts, keyboard replies and other controls.
            Copy(controlPhone, commands, false);
            Dispose();
        });
        StartWorker(delegate { ForwardControl(commands.GetStream()); Dispose(); });
        Copy(fromPhone, video, true);
    }

    void ForwardAudio(TcpClient source, TcpClient destination)
    {
        // Only codec ID 0 disables audio in scrcpy 5.1. Forward each header
        // fragment immediately and keep normal failure handling until all
        // four bytes have reached the viewer.
        var input = source.GetStream();
        var output = destination.GetStream();
        byte[] codec = new byte[4];
        int sent = 0;
        while (sent < codec.Length)
        {
            int count = input.Read(codec, sent, codec.Length - sent);
            if (count == 0) { destination.Client.Shutdown(SocketShutdown.Send); return; }
            output.Write(codec, sent, count);
            sent += count;
        }
        if (BitConverter.ToInt32(codec, 0) != 0)
        {
            Copy(source, destination, false);
            return;
        }

        // The audio demuxer has no more work after the disable marker.
        // A late socket reset here must not tear down video and control.
        try { Copy(source, destination, false); }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally { Drop(source); Drop(destination); }
    }

    void Copy(TcpClient source, TcpClient destination, bool video)
    {
        NetworkStream input = source.GetStream(), output = destination.GetStream();
        byte[] block = new byte[64 * 1024];
        int count;
        while ((count = input.Read(block, 0, block.Length)) > 0)
        {
            if (video)
            {
                Video.Feed(block, count, Now);
                int delay = Video.DelayMs;
                if (delay > 0) source.Client.Poll(delay * 1000, SelectMode.SelectRead);
            }
            output.Write(block, 0, count);
        }
        // Audio may be unavailable without ending the video session.
        destination.Client.Shutdown(SocketShutdown.Send);
    }

    void ForwardControl(NetworkStream input)
    {
        byte[] buffer = new byte[ControlFrames.MaxSize];
        int used = 0;
        while (!disposed)
        {
            int count = input.Read(buffer, used, buffer.Length - used);
            if (count == 0) return;
            used += count;
            int offset = 0;
            bool? keyboardChange = null;
            while (offset < used)
            {
                int size = ControlFrames.NextSize(buffer, offset, used - offset);
                if (size == 0) break;
                // Basic control mode sends scroll, back and touch moves via scrcpy.
                byte type = buffer[offset];
                if ((type == 12 || type == 14) && buffer[offset + 1] == 0 && buffer[offset + 2] == 1)
                    keyboardChange = type == 12;
                if (type == 3 || type == 4 || (type == 2 && buffer[offset + 1] == 2)) Motion();
                offset += size;
            }
            if (offset == 0) continue;
            lock (writeGate)
            {
                if (disposed) return;
                control.Write(buffer, 0, offset);
                if (keyboardChange.HasValue) keyboardReady = keyboardChange.Value;
            }
            used -= offset;
            if (used > 0) Buffer.BlockCopy(buffer, offset, buffer, 0, used);
        }
    }

    internal void StartClipboard()
    {
        if (!disposed) SyncClipboard = true;
    }

    internal bool SendClipboard(byte[] frame)
    {
        if (!SyncClipboard || !Connected || frame == null) return false;
        // One waiting sender per session. A newer copy supersedes a pending
        // one without blocking keyboard input or the UI on a socket write.
        if (Interlocked.Exchange(ref pendingClipboard, frame) != null) return true;
        return ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                lock (writeGate)
                {
                    var next = Interlocked.Exchange(ref pendingClipboard, null);
                    if (SyncClipboard && Connected && next != null)
                    {
                        // The independent listener can see writes by this server.
                        RememberPaste(next, 14, next.Length - 14);
                        control.Write(next, 0, next.Length);
                    }
                }
            }
            catch (IOException) { Dispose(); }
            catch (ObjectDisposedException) { }
        });
    }

    internal void StopClipboard()
    {
        SyncClipboard = false;
        Interlocked.Exchange(ref pendingClipboard, null);
    }

    internal bool RequestReset()
    {
        if (!Connected) return false;
        return ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                lock (writeGate)
                {
                    if (Connected) control.WriteByte(ControlFrames.ResetVideo);
                }
            }
            catch (IOException) { Dispose(); }
            catch (ObjectDisposedException) { }
        });
    }

    public void Dispose()
    {
        lock (clients)
        {
            if (disposed) return;
            disposed = true;
            StopClipboard();
            CancelTyping();
            listener.Stop();
            foreach (var client in clients) client.Close();
            clients.Clear();
        }
    }

    // Accept only the scrcpy process we started, even if another local
    // process connects first. MIB_TCPTABLE_OWNER_PID, IPv4, row size 24.
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size, bool order,
        int addressFamily, int tableClass, int reserved);

    internal static bool IsViewerSocket(Socket accepted, int expectedPid)
    {
        if (accepted == null) return false;
        IPEndPoint peer, local;
        try
        {
            peer = accepted.RemoteEndPoint as IPEndPoint;
            local = accepted.LocalEndPoint as IPEndPoint;
            if (peer == null || local == null) return false;
            if (accepted.Poll(0, SelectMode.SelectRead) && accepted.Available == 0) return false;
        }
        catch (SocketException) { return false; }
        catch (ObjectDisposedException) { return false; }
        if (!IPAddress.Loopback.Equals(peer.Address) || !IPAddress.Loopback.Equals(local.Address)) return false;
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        for (int attempt = 0; attempt < 3 && size >= 4; attempt++)
        {
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                uint result = GetExtendedTcpTable(data, ref size, false, 2, 5, 0);
                if (result == 122) continue; // Table grew between calls.
                if (result != 0) return false;
                int rows = Marshal.ReadInt32(data);
                for (int i = 0; i < rows; i++)
                {
                    int at = 4 + i * 24;
                    if (Marshal.ReadInt32(data, at + 20) == expectedPid &&
                        Marshal.ReadInt32(data, at + 4) == 0x0100007f &&
                        Marshal.ReadInt32(data, at + 12) == 0x0100007f &&
                        (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(data, at + 8)) == peer.Port &&
                        (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(data, at + 16)) == local.Port) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
        return false;
    }
}
