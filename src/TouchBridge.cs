using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// The register command is asynchronous. Only InputReader's "Device N:" record
// confirms the new device, not the earlier EventHub line or a running adb process.
internal sealed class TouchRegistration
{
    internal readonly string Name = "DroidDeck Touch " + Guid.NewGuid().ToString("N").Substring(0, 12);
    private readonly TaskCompletionSource<bool> signal = new TaskCompletionSource<bool>();

    internal string Command
    {
        get
        {
            // This bounded helper shares the existing shell, but never its touch input.
            // Name is generated above, never derived from an adb serial or user input.
            return "command -v uinput >/dev/null 2>&1 || exit 1; " +
                "(for n in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16; do " +
                "if dumpsys input 2>/dev/null | grep -E '^[[:space:]]*Device [0-9]+: " + Name +
                "[[:space:]]*$' >/dev/null; then echo 'ready " + Name + "'; exit 0; fi; " +
                "sleep 0.06; done; echo unavailable) </dev/null & exec uinput -";
        }
    }

    internal void Receive(string line)
    {
        if (line == "ready " + Name) signal.TrySetResult(true);
        else if (line == null || line == "unavailable") End();
    }

    internal void End() { signal.TrySetResult(false); }

    internal bool Wait(int timeout)
    {
        if (!signal.Task.Wait(timeout)) End();
        return signal.Task.Result;
    }
}

// One adb shell, one writer. All frames use the display's natural orientation.
public sealed class TouchBridge : IDisposable
{
    private static string Adb { get { return Path.Combine(Program.Bin, "adb.exe"); } }
    private readonly int maxX = DeviceScreen.Width - 1, maxY = DeviceScreen.Height - 1;

    private static string Axis(int code, int maximum, int resolution)
    {
        return "{\"code\":" + code.ToString(CultureInfo.InvariantCulture)
            + ",\"info\":{\"minimum\":0,\"maximum\":" + maximum.ToString(CultureInfo.InvariantCulture)
            + ",\"resolution\":" + resolution.ToString(CultureInfo.InvariantCulture) + "}}";
    }

    private string Registration
    {
        get
        {
            if (maxX < 1 || maxY < 1) throw new InvalidOperationException("无法读取手机屏幕尺寸，请重新连接。");
            return @"{""id"":1,""command"":""register"",""name"":""" + registration.Name +
                @""",""vid"":4617,""pid"":4512,""bus"":""usb"",""configuration"":["
                + @"{""type"":""UI_SET_EVBIT"",""data"":[1,3]},{""type"":""UI_SET_KEYBIT"",""data"":[330,325]},"
                + @"{""type"":""UI_SET_ABSBIT"",""data"":[0,1,47,53,54,57]},{""type"":""UI_SET_PROPBIT"",""data"":[1]}],""abs_info"":["
                + String.Join(",", Axis(0, maxX, 18), Axis(1, maxY, 18), Axis(47, SlotCount - 1, 0),
                                   Axis(53, maxX, 18), Axis(54, maxY, 18), Axis(57, 65535, 0)) + "]}";
        }
    }
    private const string FrameStart =
        "{\"id\":1,\"command\":\"updateTimeBase\"}\n" +
        "{\"id\":1,\"command\":\"inject\",\"events\":[";
    private const string FrameEnd = ",0,0,0]}\n"; // SYN_REPORT
    internal const int SlotCount = 10;
    private struct Contact
    {
        public int X, Y, TrackingId; // ID 0 is reserved for an inactive slot.
    }

    private readonly object gate = new object();
    private readonly TouchRegistration registration = new TouchRegistration();
    private readonly Contact[] contacts = new Contact[SlotCount];
    // Keep the oldest finger as the source of the legacy ABS_X / ABS_Y axes.
    private readonly List<int> order = new List<int>(SlotCount);
    private int lastId;
    private readonly Action<string> output;
    private readonly TouchFrames frames;
    private readonly Process process;
    private readonly Thread writer;
    private readonly Stream input;
    private readonly Encoding utf8 = new UTF8Encoding(false);
    private long writingAt;
    private bool disposed;

    // Synchronous test sink. Never creates a process, writer or transport.
    internal TouchBridge(Action<string> output)
    {
        if (output == null) throw new ArgumentNullException("output");
        this.output = output;
        output(Registration + "\n");
    }

    // Test a stalled consumer with the production queue and no adb process.
    internal TouchBridge(TouchFrames frames)
    {
        this.frames = frames;
        Emit(Registration + "\n");
    }

    public TouchBridge(string serial)
    {
        if (String.IsNullOrWhiteSpace(serial) || serial.IndexOfAny(new[] { '"', '\\', '\r', '\n', '\0' }) >= 0)
            throw new ArgumentException("Invalid adb serial.", "serial");

        process = new Process();
        frames = new TouchFrames();
        process.StartInfo = new ProcessStartInfo(Adb, "-s \"" + serial + "\" shell -T \"" + registration.Command + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8
        };
        process.StartInfo.WorkingDirectory = Program.Bin;
        process.StartInfo.EnvironmentVariables.Remove("ADB_SERVER_SOCKET");
        process.StartInfo.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_ADDRESS");
        process.StartInfo.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_PORT");
        process.EnableRaisingEvents = true;
        process.Exited += delegate { registration.End(); };
        process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { registration.Receive(e.Data); };
        process.ErrorDataReceived += ReadLine;
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            input = process.StandardInput.BaseStream;
            Emit(Registration + "\n");
            writer = new Thread(WriteLoop) { IsBackground = true, Name = "TouchBridge" };
            writer.Start();
        }
        catch
        {
            if (input != null) input.Dispose();
            CloseProcess(true);
            throw;
        }
    }

    private static void ReadLine(object sender, DataReceivedEventArgs e)
    {
        if (!String.IsNullOrEmpty(e.Data)) Trace.WriteLine("TouchBridge: " + e.Data);
    }

    public bool Alive
    {
        get
        {
            lock (gate)
            {
                // The overlay polls Alive even when no more input arrives. A blocked
                // pipe can otherwise hold a DOWN indefinitely with just one pending UP.
                long now = Stopwatch.GetTimestamp();
                long started = Volatile.Read(ref writingAt);
                if (started != 0 && now - started >= 2 * Stopwatch.Frequency)
                    Stop(true);
                return !disposed && (process == null || !process.HasExited);
            }
        }
    }

    internal bool WaitUntilReady()
    {
        if (process == null) return Alive;
        if (registration.Wait(1500) && Alive) return true;
        // Do not keep a partially registered device alongside basic mouse mode.
        Stop(true);
        return false;
    }

    private void Emit(string frame, int moveSlot = -1)
    {
        if (frames == null) output(frame);
        else if (!frames.TryAdd(frame, moveSlot)) Stop(true);
    }

    private void Send(string message)
    {
        byte[] bytes = utf8.GetBytes(message);
        input.Write(bytes, 0, bytes.Length);
        input.Flush();
    }

    private void WriteLoop()
    {
        try
        {
            using (input)
            {
                string frame;
                while ((frame = frames.Take()) != null)
                {
                    Volatile.Write(ref writingAt, Stopwatch.GetTimestamp());
                    Send(frame);
                    Volatile.Write(ref writingAt, 0);
                }
            }
        }
        catch (Exception ex)
        {
            Stop(true);
            Trace.WriteLine("TouchBridge: " + ex.Message);
        }
    }

    private static void CheckSlot(int slot)
    {
        if (slot < 0 || slot >= SlotCount) throw new ArgumentOutOfRangeException("slot");
    }

    private int NextTrackingId()
    {
        // A long-lived joystick can survive a complete 16-bit ID cycle.
        do
        {
            lastId = lastId == 65535 ? 1 : lastId + 1;
            int i = 0;
            while (i < SlotCount && contacts[i].TrackingId != lastId) ++i;
            if (i == SlotCount) return lastId;
        } while (true);
    }

    private static void LegacyPosition(StringBuilder frame, Contact contact)
    {
        frame.AppendFormat(CultureInfo.InvariantCulture, ",3,0,{0},3,1,{1}", contact.X, contact.Y);
    }

    private void Position(int slot, int x, int y, bool start)
    {
        x = Math.Max(0, Math.Min(maxX, x));
        y = Math.Max(0, Math.Min(maxY, y));
        if (!start && x == contacts[slot].X && y == contacts[slot].Y) return;

        var frame = new StringBuilder(FrameStart, 192);
        if (start)
        {
            if (order.Count == 0) frame.Append("1,330,1,1,325,1,");
            contacts[slot].TrackingId = NextTrackingId();
            order.Add(slot);
        }

        contacts[slot].X = x;
        contacts[slot].Y = y;
        frame.AppendFormat(CultureInfo.InvariantCulture, "3,47,{0}", slot);
        if (start) frame.AppendFormat(CultureInfo.InvariantCulture, ",3,57,{0}", contacts[slot].TrackingId);
        frame.AppendFormat(CultureInfo.InvariantCulture, ",3,53,{0},3,54,{1}", x, y);
        if (slot == order[0]) LegacyPosition(frame, contacts[slot]);
        Emit(frame.Append(FrameEnd).ToString(), start ? -1 : slot);
    }

    public void Down(int x, int y) { Down(0, x, y); }
    public void Move(int x, int y) { Move(0, x, y); }
    public void Up() { Up(0); }

    public void Down(int slot, int x, int y)
    {
        CheckSlot(slot);
        lock (gate)
        {
            if (!Alive) return;
            // Repeated Down starts a new contact without resetting any other finger.
            if (contacts[slot].TrackingId != 0)
            {
                Up(slot);
                if (disposed) return;
            }
            Position(slot, x, y, true);
        }
    }

    public void Move(int slot, int x, int y)
    {
        CheckSlot(slot);
        lock (gate)
        {
            if (contacts[slot].TrackingId != 0 && Alive) Position(slot, x, y, false);
        }
    }

    public void Up(int slot)
    {
        CheckSlot(slot);
        lock (gate)
        {
            if (contacts[slot].TrackingId == 0) return;
            bool wasPrimary = order[0] == slot;
            contacts[slot] = new Contact();
            order.Remove(slot);
            if (!Alive) return;

            var frame = new StringBuilder(FrameStart, 160);
            if (order.Count == 0) frame.Append("1,330,0,1,325,0,");
            frame.AppendFormat(CultureInfo.InvariantCulture, "3,47,{0},3,57,-1", slot);
            if (wasPrimary && order.Count > 0) LegacyPosition(frame, contacts[order[0]]);
            Emit(frame.Append(FrameEnd).ToString());
        }
    }

    public void ReleaseAll()
    {
        lock (gate)
        {
            if (order.Count == 0) return;
            // Release all active slots in one report; never leave a half-released gesture.
            var frame = new StringBuilder(FrameStart, 320);
            frame.Append("1,330,0,1,325,0");
            foreach (int slot in order)
            {
                frame.AppendFormat(CultureInfo.InvariantCulture, ",3,47,{0},3,57,-1", slot);
                contacts[slot] = new Contact();
            }
            order.Clear();
            if (Alive) Emit(frame.Append(FrameEnd).ToString());
        }
    }

    private void CloseProcess(bool abort)
    {
        try
        {
            if (abort || !process.WaitForExit(450)) process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception ex) { Trace.WriteLine(ex.Message); }
        finally { process.Dispose(); }
    }

    private void Stop(bool abort)
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            registration.End();
            if (frames != null) frames.Complete(abort);
            if (process == null) return;
        }
        // Give normal shutdown a bounded chance to deliver UP and EOF. On failure
        // tear down only this adb shell so Android removes its virtual touch device.
        // A short-lived foreground worker finishes cleanup even as the UI exits.
        new Thread(delegate()
        {
            if (!abort) writer.Join(350);
            CloseProcess(abort);
        }) { Name = "TouchBridge.Close" }.Start();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            ReleaseAll();
            Stop(false);
        }
    }
}
