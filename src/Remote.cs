using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Markup;
using System.Windows.Controls.Primitives;


[assembly:AssemblyTitle("DroidDeck")]
[assembly:AssemblyProduct("DroidDeck")]
[assembly:AssemblyVersion("1.1.6.3")]
static class Native {
 [StructLayout(LayoutKind.Sequential)] public struct R { public int left,top,right,bottom; }
 [StructLayout(LayoutKind.Sequential)] public struct P { public int x,y; }
 [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h,out R rect);
 [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h,ref P point);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int cmd);
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h,int index);
 [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h,int index,int style);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string name,string title);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string name,string title);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
 internal static IntPtr ViewerWindow(int processId) {
   // Windows may expose an input indicator as the process's MainWindowHandle.
   IntPtr window=IntPtr.Zero;
   while((window=FindWindowEx(IntPtr.Zero,window,null,Program.Title))!=IntPtr.Zero) {
     uint id;
     if(GetWindowThreadProcessId(window,out id)!=0 && id==processId && IsWindowVisible(window))return window;
   }
   return IntPtr.Zero;
 }
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int msg,IntPtr wp, IntPtr lp);
 public static void Restore(IntPtr h) {
   if(h==IntPtr.Zero)return;
   if(IsIconic(h))ShowWindow(h,9);
   SetForegroundWindow(h);
 }
}

static class Program
{
    private static readonly Version BuildVersion = typeof(Program).Assembly.GetName().Version;
    internal static readonly string VersionLabel = "v" + BuildVersion.ToString(BuildVersion.Revision > 0 ? 4 : 3);
    public static string Root { get; internal set; }
    public static string Bin { get { return Path.Combine(Root, Portable.RuntimeName); } }
    public const string Title = "DroidDeck · 无线反控";
    public static volatile int Video, Rotation, Revision;
    public static string Target;
    private static int revision;

    internal static int ParseRotation(string text)
    {
        var match = Regex.Match(text ?? "", @"(?:\borientation=|\bmCurrentOrientation=|\bSurfaceOrientation:\s*)([0-3])\b");
        return match.Success ? Int32.Parse(match.Groups[1].Value) : -1;
    }

    private static bool ConfigureDisplay()
    {
        string shell = "-s " + Target + " shell ";
        string display = PhoneLink.Adb(shell + "\"wm size; " + PhoneProbe.RotationCommand + "\"");
        // A slow input service must not make the mandatory size check fail.
        if (!DeviceScreen.Configure(display) && !DeviceScreen.Configure(PhoneLink.Adb(shell + "wm size"))) return false;
        Rotation = Math.Max(ParseRotation(display), 0);
        Video = Rotation % 2 == 0 ? DeviceScreen.Width * 10000 + DeviceScreen.Height :
                                     DeviceScreen.Height * 10000 + DeviceScreen.Width;
        return true;
    }

    private static void ReadLog(object sender, DataReceivedEventArgs e)
    {
        if (String.IsNullOrEmpty(e.Data)) return;
        var m = Regex.Match(e.Data, @"(?:texture|screen|video).*?(\d{2,4})x(\d{2,4})", RegexOptions.IgnoreCase);
        if (!m.Success) return;
        Video = Int32.Parse(m.Groups[1].Value) * 10000 + Int32.Parse(m.Groups[2].Value);
        Revision = Interlocked.Increment(ref revision);
    }

    internal static ProcessStartInfo ViewerStartInfo(bool multi, VideoSettings settings, WakeWindow restore = null)
    {
        var si = new ProcessStartInfo(Path.Combine(Bin, "scrcpy.exe")) {
            WorkingDirectory = Bin, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        si.EnvironmentVariables["ADB"] = Path.Combine(Bin, "adb.exe");
        foreach (var key in new[]{"ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS", "ANDROID_ADB_SERVER_PORT", "SCRCPY_SERVER_PATH"})
            si.EnvironmentVariables.Remove(key);
        var work = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        bool land = DeviceScreen.Landscape(Rotation);
        int length = Math.Min(land ? 1400 : 1040, Math.Max(300, (int)((land ? work.Width : work.Height) * .80)));
        // Basic mode sends right, middle, X1 and X2 to scrcpy. Keep Shift+right passthrough.
        string controls = multi ? " --mouse=disabled --keyboard=uhid" : " --mouse-bind=bsbh:+sbh";
        si.Arguments = "-s " + Target + controls +
            " " + settings.Arguments + " --print-fps --no-clipboard-autosync" +
            (settings.BufferMs > 0 ? " --video-buffer=" + settings.BufferMs : "") +
            " --window-title=\"" + Title + "\"";
        if (restore != null) restore.Apply(si);
        else si.Arguments += (land ? " --window-width=" : " --window-height=") + length;
        return si;
    }

    private static Process StartPhone(bool multi, VideoSettings settings, StreamStats stats, WakeWindow restore, ViewerRelay relay)
    {
        int server = ViewerRelay.AdbServerPid();
        if (server == 0) throw new InvalidOperationException("无法确认本机 ADB 服务，请检查连接后重试。");
        var p = new Process { StartInfo = ViewerStartInfo(multi, settings, restore) };
        p.StartInfo.Arguments += relay.Arguments;
        p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { stats.OnLine(e.Data); };
        p.OutputDataReceived += ReadLog;
        p.ErrorDataReceived += ReadLog;
        p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) {
            if (e.Data != null && Regex.IsMatch(e.Data, "cannot (re)?bind|address already in use", RegexOptions.IgnoreCase))
                relay.ForwardRejected = true;
        };
        p.Start();
        relay.Start(p.Id, server);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    private static string Mirror(out bool interrupted)
    {
        interrupted = false;
        if (!ConfigureDisplay()) return "无法读取屏幕尺寸，请确认手机已授权并保持连接。";
        using (var bridge = new TouchBridge(Target))
        using (var probe = new PhoneProbe(Target))
        {
            bool multi = bridge.WaitUntilReady(), resumeGame = false, desktopIme = false;
            probe.Start(multi);
            // Keep the user's choice across a deliberate video quality change.
            bool syncClipboard = ClipboardSettings.Load(Root, Target);
            var settings = VideoSettings.Load(Root);
            WakeWindow restore = null;
            var stats = new StreamStats();
            bool retriedForward = false;
            while (true)
            using (var relay = new ViewerRelay(settings.BufferMs > 0))
            using (var p = StartPhone(multi, settings, stats, restore, relay))
            {
                IntPtr handle = IntPtr.Zero;
                for (int i = 0; i < 140 && !p.HasExited && !relay.ForwardRejected; i++)
                {
                    Thread.Sleep(95);
                    handle = Native.ViewerWindow(p.Id);
                    if (handle != IntPtr.Zero) break;
                }
                if (handle == IntPtr.Zero || p.HasExited || relay.ForwardRejected)
                {
                    if (!p.HasExited) StopViewer(p);
                    p.WaitForExit();
                    if (relay.ForwardRejected && !retriedForward)
                    {
                        retriedForward = true;
                        stats = new StreamStats();
                        continue;
                    }
                    return "暂时无法打开手机画面。请检查无线调试，或调低画质和帧率后重试。";
                }
                retriedForward = false;
                var overlay = new ScreenLayer(handle, multi ? bridge : null, settings);
                overlay.Monitor(stats, probe, restore != null && restore.Maximized, relay, syncClipboard);
                overlay.UseDesktopIme(desktopIme);
                var frame = new DispatcherFrame();
                overlay.Closed += delegate { frame.Continue = false; };
                try
                {
                    overlay.Begin(resumeGame, restore == null);
                    Dispatcher.PushFrame(frame);
                }
                finally
                {
                    if (!p.HasExited && Native.IsWindow(handle))
                        Native.PostMessage(handle, 16, IntPtr.Zero, IntPtr.Zero);
                }
                if (!p.WaitForExit(1800)) StopViewer(p);
                if (p.ExitCode == 2)
                {
                    interrupted = true;
                    return "连接已断开。";
                }
                if (overlay.Failed || (overlay.RestartWith != null && multi && !bridge.Alive))
                {
                    interrupted = true;
                    return "触控连接中断。";
                }
                if (overlay.RestartWith == null) return "";
                p.WaitForExit(); // Drain this viewer's async texture messages before the next one.
                settings = overlay.RestartWith;
                syncClipboard = overlay.SyncClipboard;
                desktopIme = overlay.DesktopIme;
                resumeGame = overlay.ResumeGame;
                restore = overlay.WakePosition;
                stats = new StreamStats();
            }
        }
    }

    private static void StopViewer(Process p)
    {
        // Disposing Process alone can leave a late window attached to the old session.
        try
        {
            if (!p.HasExited && (!p.CloseMainWindow() || !p.WaitForExit(600))) p.Kill();
        }
        catch (InvalidOperationException) { if (!p.HasExited) throw; }
        if (!p.WaitForExit(1000)) throw new InvalidOperationException("投屏尚未退出，无法重新启动。");
    }

    // Permit a single automatic attempt per user selection, only for an
    // interrupted live session. An IP address alone can be reassigned.
    internal static string RetryTarget(string serial, bool interrupted, bool autoRetried)
    {
        return interrupted && !autoRetried && PhoneLink.IsMdnsId(serial) ? serial : null;
    }

    internal static string InitialTarget(List<PhoneLink.Device> online, out string message)
    {
        // Keep the first scan's ambiguity even if a phone disappears before
        // the connection dialog performs its first asynchronous scan.
        message = online.Count > 1 ? "启动时发现多台手机，请手动选择。" : "";
        return online.Count == 1 ? online[0].Serial : null;
    }

    private static int Check(bool probe)
    {
        if (probe)
        {
            Target = PhoneLink.Find();
            if (Target == null) return 4;
            if (!ConfigureDisplay()) return 5;
        }
        else DeviceScreen.Configure("Physical size: 1080x2400");
        if (!ScreenLayer.MapTest()) return 6;
        if (!File.Exists(Path.Combine(Bin, "scrcpy-server")) ||
            !PhoneLink.Adb("version").Contains("Android Debug Bridge")) return 7;
        var ui = new ConnectWindow("");
        ui.Close();
        var layer = new ScreenLayer(IntPtr.Zero, null);
        layer.Close();
        if (ConnectWindow.MakeCode("DroidDeck test").PixelWidth < 20) return 8;
        return 0;
    }

    [STAThread] public static int Main(string[] args)
    {
        bool check = args.Length == 1 && (args[0] == "--check" || args[0] == "--probe");
        Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
        AppDomain.CurrentDomain.AssemblyResolve += Portable.Resolve;
        bool created;
        // Offline packaging checks can run beside a viewer. Live probes still
        // share the viewer's single-instance guard.
        string instance = check && args[0] == "--check" ? @"Local\DroidDeck_Check_v1" : @"Local\DroidDeck_Main_v1";
        using (var mutex = new Mutex(true, instance, out created))
        {
            if (!created)
            {
                if (check) return 3;
                var open = Native.FindWindow(null, Title);
                if (open == IntPtr.Zero) open = Native.FindWindow(null, ConnectWindow.WindowTitle);
                Native.Restore(open);
                return 0;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Root = Portable.DataPath();
                Portable.Install(Root);
                if (check) return Check(args[0] == "--probe");
                string message, retrySerial = null;
                Target = InitialTarget(PhoneLink.Online(), out message);
                bool autoRetried = false;
                while (true)
                {
                    if (String.IsNullOrEmpty(Target))
                    {
                        var window = new ConnectWindow(message, retrySerial);
                        if (window.ShowDialog() != true) break;
                        Target = window.Serial;
                        autoRetried = window.AutoRetried;
                    }
                    bool interrupted;
                    message = Mirror(out interrupted);
                    if (String.IsNullOrEmpty(message)) break;
                    retrySerial = RetryTarget(Target, interrupted, autoRetried);
                    Target = null;
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (!check) MessageBox.Show(ex.Message, "DroidDeck", MessageBoxButton.OK, MessageBoxImage.Information);
                else Console.Error.WriteLine(ex);
                return 1;
            }
            finally { app.Shutdown(); }
        }
    }
}
