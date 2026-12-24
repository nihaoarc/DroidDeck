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
        internal readonly int Rotation;
        internal readonly long Timestamp = Stopwatch.GetTimestamp();

        internal Sample(long sequence, int? milliseconds, bool? awake, bool? locked, long? lastWake, long? lastSleep,
                        int rotation = -1)
        {
            Sequence = sequence;
            Milliseconds = milliseconds;
            Awake = awake;
            Locked = locked;
            LastWake = lastWake;
            LastSleep = lastSleep;
            Rotation = rotation;
        }
    }

    internal const string RotationCommand =
        "dumpsys -t 1 input 2>/dev/null | grep -m1 -E '(Viewport INTERNAL:.*orientation=|SurfaceOrientation:[[:space:]]*)[0-3]([^0-9]|$)' " +
        "|| dumpsys -t 1 display 2>/dev/null | grep -m1 -E '^[[:space:]]*mCurrentOrientation=[0-3]([^0-9]|$)'";

    // Measure RTT before requesting state. Only a second line containing 'r'
    // asks the same shell to collect orientation as well.
    private const string Command =
        "echo ready; while read line; do echo pong; read line || break; " +
        // Only read the primary panel. The virtual mirroring display may stay
        // on while the actual screen is off or showing its always-on display.
        "cmd display get-displays 2>/dev/null | grep -m1 -E '^[[:space:]]*Display id 0:' " +
        "| grep -oE ' state [A-Z_]+' | head -1; " +
        "dumpsys power 2>/dev/null | grep -E '^[[:space:]]*(mWakefulness|mLastWakeTime|mLastSleepTime)='; " +
        "dumpsys window policy 2>/dev/null | grep -E -A 5 '^[[:space:]]*(Keyguard(ServiceDelegate|StateMonitor):?[[:space:]]*$|" +
        "(mKeyguardShowing|mShowingLockscreen|isStatusBarKeyguard)=)'; " +
        "if [ x$line = xr ]; then " + RotationCommand + "; fi; echo end; done";

    private readonly string serial;
    private readonly object gate = new object();
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private bool started, trackRotation;
    private long rotationRetry;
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

    internal void Start(bool trackOrientation = true)
    {
        lock (gate)
        {
            if (started || disposed) return;
            trackRotation = trackOrientation;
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

    private static bool? Keyguard(string text)
    {
        // 'showing' also occurs in unrelated policy sections. Only accept
        // direct fields of a keyguard block and prefer those to fallback flags.
        int header = -1, child = -1;
        using (var reader = new StringReader(text))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string field = line.TrimStart();
                int indent = line.Length - field.Length;
                if (Regex.IsMatch(field, @"^Keyguard(ServiceDelegate|StateMonitor):?\s*$"))
                {
                    header = indent;
                    child = -1;
                    continue;
                }
                if (header < 0) continue;
                if (indent <= header || (child >= 0 && indent != child) || !field.Contains("="))
                {
                    header = -1;
                    continue;
                }
                child = indent;
                Match value = Regex.Match(field, @"^(?:showing|mShowing)=(true|false)(?=\s|$)");
                if (value.Success) return value.Groups[1].Value == "true";
            }
        }
        Match flag = Regex.Match(text, @"(?m)^[ \t]*(?:mKeyguardShowing|mShowingLockscreen|isStatusBarKeyguard)=(true|false)(?=\s|$)");
        return flag.Success ? (bool?)(flag.Groups[1].Value == "true") : null;
    }

    internal static Sample Parse(long sequence, int milliseconds, string text)
    {
        // Some ROMs append a second numeric mWakefulness value.
        string state = Regex.Match(text, @"(?m)^[ \t]*mWakefulness=(Awake|Asleep|Dozing)(?=\s|$)").Groups[1].Value;
        bool? awake = state.Length == 0 ? (bool?)null : state == "Awake";
        var panel = Regex.Match(text, @"(?m)^ state (ON|OFF|DOZE|DOZE_SUSPEND|ON_SUSPEND|SUSPEND|VR)\r?$");
        if (panel.Success) awake = panel.Groups[1].Value == "ON" || panel.Groups[1].Value == "VR";
        var display = Regex.Match(text, @"(?m)^[ \t]*(?:Viewport INTERNAL:|SurfaceOrientation:|mCurrentOrientation=)[^\r\n]*");
        return new Sample(sequence, milliseconds, awake, Keyguard(text), Uptime(text, "mLastWakeTime"),
            Uptime(text, "mLastSleepTime"), Program.ParseRotation(display.Value));
    }

    private void Run()
    {
        int delay = 2000;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                long before = sequence;
                try { MonitorPhone(); }
                catch (Exception) { latest = null; } // An unavailable probe must not end mirroring.
                if (before != sequence) delay = 2000;
                if (stop.Token.WaitHandle.WaitOne(delay)) break;
                delay = Math.Min(30000, delay * 2);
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
                var rotationAge = new Stopwatch();
                int revision = -1;
                while (!stop.IsCancellationRequested)
                {
                    timeout.CancelAfter(2500);
                    watch.Restart();
                    input.WriteByte(10);
                    input.Flush();
                    if (output.ReadLine() != "pong") throw new IOException();
                    int milliseconds = (int)Math.Round(watch.Elapsed.TotalMilliseconds);
                    // Flips by 180 degrees do not necessarily change the texture.
                    int texture = Program.Revision;
                    bool changed = texture != revision;
                    bool rotate = trackRotation && Stopwatch.GetTimestamp() >= rotationRetry &&
                        (changed || latest == null || (latest.Awake != false &&
                        (!rotationAge.IsRunning || rotationAge.ElapsedMilliseconds >= 2500)));
                    if (rotate)
                    {
                        // If the shell stalls during this request, the next client
                        // will still report power and RTT while rotation backs off.
                        rotationRetry = Stopwatch.GetTimestamp() + 15 * Stopwatch.Frequency;
                        input.WriteByte((byte)'r');
                    }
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
                    int period = latest.Awake == false ? 500 : 1000;
                    if (rotate)
                    {
                        rotationRetry = 0;
                        revision = texture;
                        rotationAge.Restart();
                        int angle = latest.Rotation;
                        if (angle < 0 ? changed : angle != DeviceScreen.ResolveRotation(angle, Program.Video))
                        {
                            rotationAge.Reset();
                            if (latest.Awake != false) period = 650;
                        }
                    }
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
