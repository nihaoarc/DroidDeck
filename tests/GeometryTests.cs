using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

// Offline only. The synchronous sink records uinput packets, never contacts a phone.
internal static class GeometryTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void TestStick(int angle, bool landscape, GameMap map, List<string> data, TouchBridge touch)
    {
        var pad = new GamePad(touch, map, angle);
        touch.Down(20, 30);
        Require(pad.Apply('W', true), "W");
        Require(pad.Apply('D', true), "D");
        string diagonal = data[data.Count - 1];
        var pos = Regex.Match(diagonal, @"3,47,1,3,53,(\d+),3,54,(\d+)");
        Require(pos.Success, "joystick motion on separate slot");
        int x = Int32.Parse(pos.Groups[1].Value, CultureInfo.InvariantCulture);
        int y = Int32.Parse(pos.Groups[2].Value, CultureInfo.InvariantCulture);
        int cx, cy;
        GamePad.Project(map.X, map.Y, angle, out cx, out cy);
        double expected = map.Radius * Math.Min(DeviceScreen.Width, DeviceScreen.Height) / Math.Sqrt(2);
        Require(Math.Abs(Math.Abs(x - cx) - expected) <= 1.01 &&
                Math.Abs(Math.Abs(y - cy) - expected) <= 1.01, "round joystick");
        Require((x > cx) == (angle == 0 || angle == 1) &&
                (y > cy) == (angle == 1 || angle == 2), "rotation signs");
        pad.Apply(0x20, true);
        Require(data[data.Count - 1].Contains("3,47,2,3,57,"), "jump while moving");
        int n = data.Count;
        pad.Apply(0x20, true);
        Require(data.Count == n, "ignore key repeat");
        pad.Apply(0x20, false);
        Require(data[data.Count - 1].Contains("3,47,2,3,57,-1") &&
                !data[data.Count - 1].Contains("1,330,0"), "release jump only");
        pad.Cancel();
        Require(data[data.Count - 1].Contains("3,47,1,3,57,-1") &&
                !data[data.Count - 1].Contains("1,330,0"), "release stick only");
        touch.Up();
        Require(data[data.Count - 1].Contains("1,330,0"), "release last finger");
        map.FitStick(landscape, 0, 1);
        Require(map.Error(landscape) == null, "edge fit");
    }

    private static void TestScreen(int width, int height)
    {
        Require(DeviceScreen.Configure("Physical size: " + width + "x" + height + "\r\n"), "parse size");
        Require(DeviceScreen.Width == width && DeviceScreen.Height == height, "preserve natural axes");
        Require(ScreenLayer.MapTest(), "touch corners, letterbox and zoom");
        var data = new List<string>();
        using (var touch = new TouchBridge(data.Add))
        {
            foreach (int axis in new[] { 0, 1, 53, 54 })
            {
                string field = "\"code\":" + axis + ",\"info\":{\"minimum\":0,\"maximum\":";
                int limit = (axis == 0 || axis == 53 ? width : height) - 1;
                Require(data[0].Contains(field + limit + ","), "raw axis range");
            }
            for (int angle = 0; angle < 4; angle++)
            {
                int w = (angle & 1) == 0 ? width : height;
                int h = (angle & 1) == 0 ? height : width;
                bool landscape = w > h;
                Require(DeviceScreen.Landscape(angle) == landscape, "orientation");
                Require(DeviceScreen.ResolveRotation(angle, w * 10000 + h) == angle, "rotation");
                if (w != h)
                    Require(DeviceScreen.Landscape(DeviceScreen.ResolveRotation(angle ^ 1, w * 10000 + h))
                            == landscape, "stale orientation recovery");
                var map = GameMap.Default(landscape);
                Require(map.Error(landscape) == null, "valid defaults");
                TestStick(angle, landscape, map, data, touch);
            }
            for (int i = 0; i < 10; i++) touch.Down(i, width + 1, -1);
            Require(data[data.Count - 1].Contains("3,53," + (width - 1) + ",3,54,0"), "limit axes");
            touch.ReleaseAll();
            Require(Regex.Matches(data[data.Count - 1], @"3,57,-1").Count == 10, "release all ten slots");
        }
        Console.WriteLine("PASS " + width + "x" + height + " / four rotations");
    }

    public static void Run()
    {
        Require(!DeviceScreen.Configure("error: no devices"), "reject missing size");
        Require(!DeviceScreen.Configure("Physical size: 0x0"), "reject invalid size");
        Require(DeviceScreen.Configure("Physical size: 1440x3200\r\nOverride size: 1080x2400\r\n")
                && DeviceScreen.Width == 1080 && DeviceScreen.Height == 2400, "user resolution override");
        TestScreen(720, 1280);
        TestScreen(1080, 2400);
        TestScreen(1440, 3200);
        TestScreen(2560, 1600);
        TestScreen(2160, 2160);
        TestScreen(1081, 2321);
        var layer = new ScreenLayer(IntPtr.Zero, null);
        Require(layer.BasicModeTest(), "basic mouse passthrough and three navigation keys");
        layer.Close();
        Console.WriteLine("PASS basic mode control state");
    }

    [STAThread] public static int Main()
    {
        try { Run(); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}

public sealed partial class ScreenLayer
{
    internal bool BasicModeTest()
    {
        var tools = (System.Windows.Controls.Grid)bar.Child;
        var strip = (System.Windows.Controls.Primitives.UniformGrid)tools.Children[0];
        return !pad.IsHitTestVisible && pad.Background == null && !Playing &&
            toolsButton.IsEnabled && videoItem.IsEnabled && transferItem.IsEnabled &&
            !gameItem.IsEnabled && !editorItem.IsEnabled &&
            gameItem.ToolTip != null && editorItem.ToolTip != null &&
            strip.Children.Count == 3 && strip.IsEnabled;
    }
}
