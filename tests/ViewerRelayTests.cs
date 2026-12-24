using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

internal static class ViewerRelayTests
{
    const int TimeoutMs = 3000;

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Viewer relay: " + reason);
    }

    // The test process plays both scrcpy and the adb forward. All endpoints
    // come from the arguments the launcher passes to the real viewer.
    sealed class Session : IDisposable
    {
        internal readonly ViewerRelay Relay = new ViewerRelay();
        readonly List<TcpClient> peers = new List<TcpClient>();
        readonly TcpListener adb;
        readonly int port;

        internal Session(int pid, bool startAdb = true)
        {
            try
            {
                string args = Relay.Arguments;
                Check(args.Contains("--force-adb-forward") && args.Contains("--tunnel-host=127.0.0.1"), "loopback arguments");
                port = Int32.Parse(Regex.Match(args, @"--tunnel-port=(\d+)").Groups[1].Value);
                adb = new TcpListener(IPAddress.Loopback, Int32.Parse(Regex.Match(args, @"--port=(\d+)").Groups[1].Value));
                if (startAdb) StartAdb();
                Relay.Start(pid);
            }
            catch { Dispose(); throw; }
        }

        TcpClient Track(TcpClient client)
        {
            peers.Add(client);
            client.SendTimeout = client.ReceiveTimeout = TimeoutMs;
            client.NoDelay = true;
            return client;
        }

        internal TcpClient Viewer()
        {
            var client = Track(new TcpClient(AddressFamily.InterNetwork));
            var connecting = client.BeginConnect(IPAddress.Loopback, port, null, null);
            using (var ready = connecting.AsyncWaitHandle)
                Check(ready.WaitOne(TimeoutMs), "viewer connect timeout");
            client.EndConnect(connecting);
            return client;
        }

        internal TcpClient Phone()
        {
            Check(adb.Server.Poll(TimeoutMs * 1000, SelectMode.SelectRead), "adb accept timeout");
            return Track(adb.AcceptTcpClient());
        }

        internal bool Pending { get { return adb.Pending(); } }
        internal void StartAdb() { adb.Start(); }

        internal int Tracked
        {
            get
            {
                var field = typeof(ViewerRelay).GetField("clients", BindingFlags.Instance | BindingFlags.NonPublic);
                var clients = (List<TcpClient>)field.GetValue(Relay);
                lock (clients) return clients.Count;
            }
        }

        public void Dispose()
        {
            Relay.Dispose();
            if (adb != null) adb.Stop();
            foreach (var peer in peers) peer.Close();
        }
    }

    static void Send(TcpClient peer, params byte[] data)
    {
        peer.GetStream().Write(data, 0, data.Length);
    }

    static void Expect(TcpClient peer, params byte[] expected)
    {
        var stream = peer.GetStream();
        foreach (byte value in expected) Check(stream.ReadByte() == value, "unexpected stream data or EOF");
    }

    static void Closed(TcpClient peer)
    {
        try { Check(peer.Client.Receive(new byte[1]) == 0, "expected EOF"); }
        catch (SocketException ex)
        {
            if (ex.SocketErrorCode != SocketError.ConnectionReset && ex.SocketErrorCode != SocketError.ConnectionAborted) throw;
        }
    }

    static void Abort(TcpClient peer)
    {
        // TcpClient.Close() shuts down its NetworkStream gracefully.
        peer.Client.Close(0);
    }

    internal static void Run()
    {
        int pid;
        using (var process = Process.GetCurrentProcess()) pid = process.Id;
        using (var s = new Session(pid + 1))
        {
            Closed(s.Viewer());
            Check(!s.Pending && !s.Relay.RequestReset(), "wrong PID reached the forward");
        }
        using (var s = new Session(pid, false))
        {
            // The upstream port is not listening. Failed Connect() must
            // release both clients before scrcpy retries on the same relay.
            var refused = s.Viewer();
            refused.ReceiveTimeout = 2 * TimeoutMs;
            Closed(refused);
            Check(s.Tracked == 0, "failed forward retained a socket");
            s.StartAdb();
            var retry = s.Viewer();
            s.Phone().Close();
            Closed(retry);
            var invalid = s.Viewer();
            Send(s.Phone(), 1);
            Closed(invalid);
            var video = s.Viewer();
            var phone = s.Phone();
            Check(!video.Client.Poll(50000, SelectMode.SelectRead) && !s.Pending, "advanced before dummy byte");
            Check(!s.Relay.Connected && !s.Relay.RequestReset(), "reset during setup");
            s.Relay.Dispose();
            Closed(video);
            Closed(phone);
            Check(!ViewerRelay.IsViewerSocket(phone.Client, pid), "closed peer still accepted");
        }
        var gone = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using (gone) Check(!ViewerRelay.IsViewerSocket(gone, pid), "missing peer endpoint");
        Check(!ViewerRelay.IsViewerSocket(gone, pid), "disposed peer");
        Console.WriteLine("PASS loopback viewer PID, handshake retries and cancellation during setup");

        Stream(pid, true);
        Stream(pid, false);
        // Neither an incomplete marker nor a nonzero codec (AAC) disables audio.
        AudioFailure(pid, 0, 0, 0);
        AudioFailure(pid, 0, 97, 97, 99, 0, 0, 0, 0);
        Console.WriteLine("PASS loopback video, disabled and active audio, reset between messages and control EOF");
    }

    static void AudioFailure(int pid, params byte[] data)
    {
        using (var s = new Session(pid))
        {
            var video = s.Viewer();
            Send(s.Phone(), 0);
            Expect(video, 0);
            var audioPhone = s.Phone();
            var controlPhone = s.Phone();
            var audio = s.Viewer();
            var control = s.Viewer();
            Send(audioPhone, data);
            Expect(audio, data);
            Abort(audioPhone);
            Closed(controlPhone);
            Closed(control);
            Check(!s.Relay.Connected, "active audio reset was ignored");
        }
    }

    static void Stream(int pid, bool viewerCloses)
    {
        using (var s = new Session(pid))
        {
            var video = s.Viewer();
            var videoPhone = s.Phone();
            Send(videoPhone, 0);
            Expect(video, 0);
            // The two upstream sockets must exist before scrcpy opens its own.
            var audioPhone = s.Phone();
            var controlPhone = s.Phone();
            var audio = s.Viewer();
            var control = s.Viewer();
            Check(SpinWait.SpinUntil(() => s.Relay.Connected, TimeoutMs), "control channel timeout");
            // scrcpy reports unavailable audio with a zero codec identifier.
            Send(audioPhone, 0, 0);
            Expect(audio, 0, 0);
            Send(audioPhone, 0, 0);
            Expect(audio, 0, 0);
            if (viewerCloses) audioPhone.Client.Shutdown(SocketShutdown.Send);
            else Abort(audioPhone);
            Closed(audio);
            Check(s.Relay.Connected, "disabled audio teardown ended control");
            Send(controlPhone, 1, 0, 0, 0, 0, 0, 0, 0, 9);
            Expect(control, 1, 0, 0, 0, 0, 0, 0, 0, 9);

            // Complete command, then only part of a text payload. Wait for
            // the first command and the reset before finishing the text.
            Send(control, 5, 1, 0, 0, 0, 3, 65);
            Expect(controlPhone, 5);
            Check(s.Relay.RequestReset(), "reset not queued");
            Expect(controlPhone, 17);
            Send(control, 17, 66, 11);
            Expect(controlPhone, 1, 0, 0, 0, 3, 65, 17, 66, 11);

            Send(videoPhone, new byte[64]);
            Expect(video, new byte[64]);
            byte[] frame = {
                104, 50, 54, 52, 128, 0, 0, 0, 0, 0, 4, 0, 0, 0, 8, 0,
                32, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 2, 17, 255
            };
            Send(videoPhone, frame);
            Expect(video, frame);
            Check(s.Relay.Video.Frames == 1, "video timing after audio EOF");
            // No more media is flowing. Either control peer must be able to
            // terminate the session without waiting for an explicit Dispose().
            (viewerCloses ? control : controlPhone).Client.Shutdown(SocketShutdown.Send);
            Closed(viewerCloses ? controlPhone : control);
            Check(SpinWait.SpinUntil(() => !s.Relay.Connected, TimeoutMs), "control EOF left session open");
            Check(!s.Relay.RequestReset(), "reset after control EOF");
            Closed(video);
            Closed(videoPhone);
        }
    }
}
