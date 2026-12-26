using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;

internal static class DeckTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    static void Profiles()
    {
        DeviceScreen.Configure("Physical size: 1080x2400");
        Program.Video = 19200864;
        Program.Rotation = 1;
        var egg = GameMap.Load(true);
        Check(GameProfiles.CurrentId == "egg" && egg.Actions.Count == 6 &&
            String.Join(",", egg.Actions.ConvertAll(b => b.Key)) == "32,69,70,81,82,67", "six built-in controls");
        var created = GameProfiles.Create("练习场");
        var editor = new KeyEditor(egg, true);
        editor.SelectInTest(created);
        Check(editor.Draft.Actions.Count == 1 && GameProfiles.CurrentId == "egg", "load without activation");
        editor.Drag(0, .73, .36);
        editor.Draft.Actions[0].Key = 70;
        editor.SaveInTest();
        Check(editor.Saved && GameProfiles.CurrentId == created.Id && GameMap.Load(true).Actions[0].Key == 70,
            "save and activate");
        Check(GameMap.Load(false).Actions[0].Key == 32, "separate portrait mapping");
        GameProfiles.Select("egg");
        Check(GameProfiles.Same(egg, GameMap.Load(true)), "original preset preserved");
        GameProfiles.Select(created.Id);
        Check(GameMap.Load(true).Actions[0].X == .73, "other game's position preserved");
        string original = Program.Root;
        try
        {
            Program.Root = Directory.CreateDirectory(Path.Combine(original, "alternate")).FullName;
            Check(GameProfiles.CurrentId == "egg" && GameProfiles.All().Count == 1,
                "a new data directory has independent profiles");
            GameProfiles.Select(GameProfiles.Create("练习场").Id);
        }
        finally { Program.Root = original; }
        Check(GameProfiles.CurrentId == created.Id, "active profile follows the data directory");
        GameProfiles.Select("egg");
    }

    static void Screens()
    {
        var window = new ConnectWindow("");
        var body = (FrameworkElement)window.Content;
        var page = typeof(ConnectWindow).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic);
        var qr = (Image)typeof(ConnectWindow).GetField("code", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        foreach (string name in new[] {"Nearby","Scan","Pair","Connect"})
        {
            var type = page.GetParameters()[0].ParameterType;
            page.Invoke(window, new object[] {Enum.Parse(type, name), null});
            body.Measure(new Size(396, Double.PositiveInfinity));
            var size = new Size(396, Math.Ceiling(body.DesiredSize.Height));
            body.Arrange(new Rect(size));
            body.UpdateLayout();
            Check(size.Height > 100 && size.Height < 720 && (name == "Scan") == (qr.Source != null), "pairing page " + name);
            if (name == "Scan") continue; // Never export a temporary pairing secret.
            var picture = new RenderTargetBitmap(396, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(size));
                dc.DrawRectangle(new VisualBrush(body) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
            }
            picture.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var file = File.Create(Path.Combine(Program.Root, name + ".png"))) encoder.Save(file);
        }
        window.Close();
    }

    [STAThread] public static int Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Portable.Resolve;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            Program.Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Program.Root);
            PhoneLinkTests.Run();
            NavigationQueueTests.Run();
            PhoneProbeTests.Run();
            TouchReadyTests.Run();
            StreamStatsTests.Run();
            ControlFramesTests.Run();
            KeyboardFramesTests.Run();
            Console.WriteLine("PASS keyboard UHID states, editing keys, ASCII, Unicode and Ctrl+V");
            ClipboardFramesTests.Run();
            ClipboardSyncTests.Run();
            WindowsClipboard.TestWrites();
            ClipboardChannelTests.Run();
            VideoTimingTests.Run();
            ViewerRelayTests.Run();
            VideoRecoveryTests.Run();
            WakeRefreshTests.Run();
            VideoSettingsTests.Run();
            PhoneFilesTests.Run();
            TransferWindowTests.Run();
            Check(Program.ParseRotation("Viewport INTERNAL: orientation=3,") == 3 &&
                Program.ParseRotation("mCurrentOrientation=2") == 2 && Program.ParseRotation("") < 0, "rotation parsing");
            GeometryTests.Run();
            ViewerLayoutTests.Run();
            Profiles();
            VideoWindowTests.Run();
            ScreenLayer.TestTools();
            PresetTests.Run();
            ReconnectTests.Run();
            string original = "adb-example-demo._adb-tls-connect._tcp";
            Check(Program.RetryTarget(original, true, false) == original &&
                  Program.RetryTarget(original, true, true) == null &&
                  Program.RetryTarget(original, false, false) == null &&
                  Program.RetryTarget("192.0.2.1:37171", true, false) == null,
                  "one retry per interrupted session, no loop on startup failure");
            Screens();
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { app.Shutdown(); }
    }
}

internal sealed partial class KeyEditor
{
    internal void SelectInTest(GameProfile profile) { SelectProfile(profile); }
    internal void SaveInTest() { save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
}
