using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Owned by a single viewer. Neither PhoneLink's command lock nor the touch
// writer should have to wait for a performance sample.
internal sealed class PhoneProbe : IDisposable
{
    internal sealed class Sample
    {
        internal readonly long Sequence;
        internal readonly int? Milliseconds;
        internal readonly bool? Awake, Locked;
        internal readonly long? LastWake, LastSleep;
        internal readonly long Timestamp = Stopwatch.GetTimestamp();

        internal Sample(long sequence, int? milliseconds, bool? awake, bool? locked, long? lastWake, long? lastSleep)
        {
            Sequence = sequence;
            Milliseconds = milliseconds;
            Awake = awake;
            Locked = locked;
            LastWake = lastWake;
            LastSleep = lastSleep;
        }
    }

    // The first newline requests a round trip only. Wait for a second newline
    // before collecting state, so dumpsys and shell startup never enter the RTT.
    private const string Command =
        "echo ready; while read line; do echo pong; read line || break; " +
        "dumpsys power 2>/dev/null | grep -E '^[[:space:]]*(mWakefulness|mLastWakeTime|mLastSleepTime)='; " +
        "dumpsys window policy 2>/dev/null | grep -E '^[[:space:]]*showing='; echo end; done";

    private readonly string serial;
    private readonly object gate = new object();
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private bool started;
    private volatile bool disposed;
    private volatile Sample latest;
    private long sequence;

    internal PhoneProbe(string serial)
    {
        if (!PhoneLink.IsEndpoint(serial) && !PhoneLink.IsMdnsId(serial))
            throw new ArgumentException("Invalid wireless device.", "serial");
        this.serial = serial;
    }

    internal Sample Latest
    {
        get
        {
            var value = latest;
            return disposed || value == null || Stopwatch.GetTimestamp() - value.Timestamp > 3 * Stopwatch.Frequency
                ? null : value;
        }
    }

    internal void Start()
    {
        lock (gate)
        {
            if (started || disposed) return;
            var worker = new Thread(Run) { IsBackground = true, Name = "DroidDeck phone monitor" };
            worker.Start();
            started = true;
        }
    }

    private static long? Uptime(string text, string key)
    {
        // Take the uptime in milliseconds, never the continuously changing "(... ms ago)".
        string digits = Regex.Match(text, @"(?m)^[ \t]*" + key + @"=([0-9]+)(?=\s|$)").Groups[1].Value;
        long value;
        return Int64.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value) ? (long?)value : null;
    }

    internal static Sample Parse(long sequence, int milliseconds, string text)
    {
        // Some ROMs append a second numeric mWakefulness value.
        string state = Regex.Match(text, @"(?m)^[ \t]*mWakefulness=(Awake|Asleep|Dozing)(?=\s|$)").Groups[1].Value;
        bool? awake = state.Length == 0 ? (bool?)null : state == "Awake";
        bool? locked = null;
        foreach (Match match in Regex.Matches(text, @"(?m)^[ \t]*showing=(true|false)(?=\s|$)"))
            locked = locked == true || match.Groups[1].Value == "true";
        return new Sample(sequence, milliseconds, awake, locked, Uptime(text, "mLastWakeTime"), Uptime(text, "mLastSleepTime"));
    }

    private void Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { MonitorPhone(); }
                catch (Exception) { latest = null; } // An unavailable probe must not end mirroring.
                if (stop.Token.WaitHandle.WaitOne(2000)) break;
            }
        }
        finally { lock (gate) stop.Dispose(); }
    }

    private static void EndClient(Process client)
    {
        try { if (!client.HasExited) client.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private void MonitorPhone()
    {
        var info = new ProcessStartInfo(Path.Combine(Program.Bin, "adb.exe"),
            "-s " + serial + " shell -T \"" + Command + "\"")
        {
            WorkingDirectory = Program.Bin, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.EnvironmentVariables.Remove("ADB_SERVER_SOCKET");
        info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_ADDRESS");
        info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_PORT");
        using (var client = Process.Start(info))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        using (timeout.Token.Register(delegate { EndClient(client); }))
        {
            try
            {
                client.BeginErrorReadLine();
                var input = client.StandardInput.BaseStream;
                var output = client.StandardOutput;
                timeout.CancelAfter(3000);
                if (output.ReadLine() != "ready") throw new IOException();
                var watch = new Stopwatch();
                while (!stop.IsCancellationRequested)
                {
                    timeout.CancelAfter(2500);
                    watch.Restart();
                    input.WriteByte(10);
                    input.Flush();
                    if (output.ReadLine() != "pong") throw new IOException();
                    int milliseconds = (int)Math.Round(watch.Elapsed.TotalMilliseconds);
                    input.WriteByte(10);
                    input.Flush();
                    var fields = new StringBuilder();
                    string line;
                    while ((line = output.ReadLine()) != "end")
                    {
                        if (line == null || fields.Length > 4096) throw new IOException();
                        fields.AppendLine(line);
                    }
                    timeout.CancelAfter(Timeout.Infinite);
                    if (timeout.IsCancellationRequested) throw new IOException();
                    latest = Parse(++sequence, milliseconds, fields.ToString());
                    int period = latest.Awake == false ? 1800 : 1000;
                    if (stop.Token.WaitHandle.WaitOne(Math.Max(100, period - (int)watch.ElapsedMilliseconds))) break;
                }
            }
            finally { EndClient(client); }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            stop.Cancel(); // Unblock pipe reads by stopping only this probe's client.
            if (!started) stop.Dispose();
        }
    }
}
