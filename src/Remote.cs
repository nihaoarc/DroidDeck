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
[assembly:AssemblyVersion("1.0.1.0")]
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
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int msg,IntPtr wp, IntPtr lp);
 public static void Restore(IntPtr h) {
   if(h==IntPtr.Zero)return;
   if(IsIconic(h))ShowWindow(h,9);
   SetForegroundWindow(h);
 }
}

static class Program
{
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

    public static int ReadRotation()
    {
        string prefix = "-s " + Target + " shell ";
        int angle = ParseRotation(PhoneLink.Adb(prefix + "\"dumpsys input | grep -m1 -E 'Viewport INTERNAL:|SurfaceOrientation:'\""));
        return angle >= 0 ? angle : ParseRotation(PhoneLink.Adb(prefix + "\"dumpsys display | grep -m1 mCurrentOrientation\""));
    }

    private static bool ConfigureDisplay()
    {
        if (!DeviceScreen.Configure(PhoneLink.Adb("-s " + Target + " shell wm size"))) return false;
        Rotation = Math.Max(ReadRotation(), 0);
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

    private static Process StartPhone(bool multi)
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
        si.Arguments = "-s " + Target + (multi ? " --mouse=disabled --keyboard=uhid" : "") +
            " --max-size=1920 --max-fps=60 --no-clipboard-autosync --window-title=\"" + Title + "\"" +
            (land ? " --window-width=" : " --window-height=") + length;
        var p = new Process { StartInfo = si };
        p.OutputDataReceived += ReadLog;
        p.ErrorDataReceived += ReadLog;
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    private static string Mirror(out bool interrupted)
    {
        interrupted = false;
        if (!ConfigureDisplay()) return "无法读取屏幕尺寸，请确认手机已授权并保持连接。";
        using (var bridge = new TouchBridge(Target))
        {
            Thread.Sleep(620);
            bool multi = bridge.Alive;
            using (var p = StartPhone(multi))
            {
                IntPtr handle = IntPtr.Zero;
                for (int i = 0; i < 140 && !p.HasExited; i++)
                {
                    Thread.Sleep(95);
                    p.Refresh();
                    if (p.MainWindowHandle != IntPtr.Zero && Native.IsWindowVisible(p.MainWindowHandle))
                    {
                        handle = p.MainWindowHandle;
                        break;
                    }
                }
                if (handle == IntPtr.Zero || p.HasExited)
                {
                    if (!p.HasExited) p.CloseMainWindow();
                    return "暂时无法打开手机画面，请检查无线调试。";
                }
                var overlay = new ScreenLayer(handle, multi ? bridge : null);
                var frame = new DispatcherFrame();
                overlay.Closed += delegate { frame.Continue = false; };
                try
                {
                    overlay.Begin();
                    Dispatcher.PushFrame(frame);
                }
                finally
                {
                    if (!p.HasExited && Native.IsWindow(handle))
                        Native.PostMessage(handle, 16, IntPtr.Zero, IntPtr.Zero);
                }
                if (p.WaitForExit(1800) && p.ExitCode == 2)
                {
                    interrupted = true;
                    return "连接已断开。";
                }
                if (!p.HasExited) p.CloseMainWindow();
                if (overlay.Failed)
                {
                    interrupted = true;
                    return "触控连接中断。";
                }
            }
        }
        return "";
    }

    // Permit a single automatic attempt per user selection, only for an
    // interrupted live session. An IP address alone can be reassigned.
    internal static string RetryTarget(string serial, bool interrupted, bool autoRetried)
    {
        return interrupted && !autoRetried && PhoneLink.IsMdnsId(serial) ? serial : null;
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
        using (var mutex = new Mutex(true, @"Local\DroidDeck_Main_v1", out created))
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
                Target = PhoneLink.Find();
                string message = "", retrySerial = null;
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
