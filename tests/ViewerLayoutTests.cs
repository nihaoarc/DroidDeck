using System;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using ModifierKeys = System.Windows.Input.ModifierKeys;
using System.Windows.Media;

internal static class ViewerLayoutTests
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception("Viewer layout: " + reason);
    }

    static void Fit(Rectangle client, Rectangle area, int chrome, int dpi, bool maximized)
    {
        var result = ViewerLayout.Fit(client, area, chrome, dpi, maximized);
        Require(result.Bottom + ViewerLayout.BarPixels(dpi) <= area.Bottom, "toolbar off screen");
        Require(result.Top >= area.Top + chrome || maximized, "caption off screen");
        Require(result.Width <= client.Width && result.Height <= client.Height, "unexpected enlargement");
        Require(result.Width > 0 && result.Height > 0, "empty window");
        Require(result == ViewerLayout.Fit(result, area, chrome, dpi, maximized), "unstable position");
        if (client.Bottom + ViewerLayout.BarPixels(dpi) <= area.Bottom)
            Require(result == client, "moved a window with space");
        if (maximized)
            Require(result.Location == client.Location && result.Width == client.Width, "changed maximized origin");
        else if (client.Height + ViewerLayout.BarPixels(dpi) + chrome <= area.Height)
            Require(result.Size == client.Size, "could have moved without shrinking");
    }

    static Rectangle Client(IntPtr handle)
    {
        Native.R r;
        var p = new Native.P();
        Require(Native.GetClientRect(handle, out r) && Native.ClientToScreen(handle, ref p), "invalid client");
        return new Rectangle(p.x, p.y, r.right, r.bottom);
    }

    static void RestoreBounds()
    {
        var left = new Rectangle(-1920, 40, 1920, 1040);
        var original = new Rectangle(-1320, 100, 378, 825);
        var bounds = new ViewerBounds();
        bounds.Observe(original, left, 96, false, false);
        bounds.Observe(left, left, 96, true, false);
        bounds.Observe(new Rectangle(-32000, -32000, 160, 30), left, 96, false, true);
        Func<Rectangle> noLookup = delegate { throw new Exception("Lost cached normal bounds"); };
        var first = bounds.Restore(left, 96, true, noLookup);
        Require(first.Maximized && new Rectangle(first.X, first.Y, first.Width, first.Height) == original,
            "maximized or minimized size replaced normal bounds");
        var reopened = new ViewerBounds();
        reopened.Observe(original, left, 96, false, false);
        var second = reopened.Restore(left, 96, true, noLookup);
        Require(second.Maximized && second.Width == original.Width && second.Height == original.Height,
            "second wake before activation lost dimensions");
        var other = new Rectangle(0, 0, 2560, 1392);
        var system = new Rectangle(80, 100, 567, 1237);
        Require(bounds.Restore(left, 144, true, () => system).Width == system.Width,
            "DPI changed on same screen");
        Require(bounds.Restore(other, 96, true, () => system).X == system.X,
            "move between screens at same DPI");
        var early = new ViewerBounds();
        early.Observe(other, other, 144, true, false);
        Require(early.Restore(other, 144, true, () => system).Width == system.Width,
            "first sample maximized");
        Require(early.Restore(other, 144, true, () => Rectangle.Empty).Width == 0,
            "unavailable placement must not reuse fullscreen size");
        Console.WriteLine("PASS wake respects normal bounds, deferred maximization and DPI changes");
    }

    static void HiddenWindow()
    {
        // Create the native handle only. No phone, visible window or focus change.
        var window = new Window { Width = 400, Height = 760, ShowActivated = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            window.Title = Program.Title;
            Require(Native.ViewerWindow(System.Diagnostics.Process.GetCurrentProcess().Id) == IntPtr.Zero,
                "a hidden window must not be used as the viewer");
            var before = Client(handle);
            int dpi = (int)Native.GetDpiForWindow(handle);
            var work = new Rectangle(before.X - 100, before.Y - 60, before.Width + 200, before.Height + 60);
            Require(ViewerLayout.Reserve(handle, before, work, dpi), "native placement");
            var after = Client(handle);
            Require(after.Bottom + ViewerLayout.BarPixels(dpi) <= work.Bottom, "native client not fitted");
            var screen = System.Windows.Forms.Screen.FromHandle(handle);
            Require(Native.SetWindowPos(handle, IntPtr.Zero, screen.WorkingArea.Left + 32,
                screen.WorkingArea.Top + 32, 400, 580, 0x0014), "position hidden viewer");
            var placement = ViewerBounds.ReadNormal(handle, screen, (int)Native.GetDpiForWindow(handle));
            Require(placement.Width > 0 && placement.Width < 400 && placement.Height > 0 &&
                placement.Height < 580 && !Native.IsWindowVisible(handle), "native restore client from outer frame");
            var current = Client(handle);
            var pending = new ViewerBounds().Capture(handle, true);
            Require(pending.Maximized && new Rectangle(pending.X, pending.Y, pending.Width, pending.Height) == current,
                "deferred maximize keeps the actual normal client size");
        }
        finally { window.Close(); }
    }

    internal static void Run()
    {
        var desktop = new Rectangle(0, 0, 1920, 1032);
        Fit(new Rectangle(100, 120, 378, 825), desktop, 31, 96, false);
        Fit(new Rectangle(100, 206, 378, 825), desktop, 31, 96, false);
        Fit(new Rectangle(100, 31, 477, 1039), desktop, 31, 96, false);
        foreach (var dpi in new[] {96, 120, 144, 168, 192})
        foreach (var area in new[] {desktop, new Rectangle(-1366, 40, 1366, 728), new Rectangle(1920, -240, 2560, 1392)})
        {
            int chrome = 32 * dpi / 96;
            int h = area.Height - chrome;
            Fit(new Rectangle(area.Left + 40, area.Top + chrome, 445, h), area, chrome, dpi, false);
            Fit(new Rectangle(area.Left, area.Top + chrome, area.Width, h), area, chrome, dpi, true);
            Fit(new Rectangle(area.Left, area.Bottom - 350, 900, 460), area, chrome, dpi, false);
        }
        RestoreBounds();
        HiddenWindow();
        ControllerWindows();
        ScreenLayer.CheckPointerMessages();
        using (var sink = new TouchBridge(delegate(string _) {}))
        {
            var layer = new ScreenLayer(IntPtr.Zero, sink);
            try { Require(layer.CheckVideoBounds(), "control overlap or bottom row not clickable"); }
            finally { layer.Close(); }
        }
        Console.WriteLine("PASS toolbar at 5 DPI values, 3 work areas, native placement and last-row hit test");
    }

    static void ControllerWindows()
    {
        using (var sink = new TouchBridge(delegate(string _) {}))
        foreach (bool multi in new[] {false, true})
        {
            var layer = new ScreenLayer(IntPtr.Zero, multi ? sink : null);
            try
            {
                var handle = new WindowInteropHelper(layer).EnsureHandle();
                Require(!Native.IsWindowVisible(handle) && !layer.ShowActivated, "hidden controller check");
                Require(layer.AllowsTransparency && layer.WindowStyle == WindowStyle.None, "no second frame");
                Require(layer.CheckController(multi), "mouse target, title or window style");
            }
            finally { layer.Close(); }
        }
        Console.WriteLine("PASS selectable controller in normal and game modes, basic toolbar stays passive");
        Console.WriteLine("PASS controller keyboard activation, passive right click, IME client and game input cancellation");
    }
}

public sealed partial class ScreenLayer
{
    internal static void CheckPointerMessages()
    {
        foreach (int cap in VideoSettings.FrameRates)
        {
            int interval = new VideoSettings(2, cap).MoveIntervalMs;
            if (interval != (cap == 120 ? 4 : cap == 90 ? 5 : 7))
                throw new Exception("unexpected drag sampling interval");
        }
        var frames = new System.Collections.Generic.List<string>();
        int video = Program.Video, rotation = Program.Rotation;
        using (var sink = new TouchBridge(frames.Add))
        {
            var layer = new ScreenLayer(IntPtr.Zero, sink);
            try
            {
                int w = DeviceScreen.Width, h = DeviceScreen.Height;
                Program.Video = w * 10000 + h;
                Program.Rotation = 0;
                layer.cw = w + 40;
                layer.ch = h;
                layer.scale = 144;
                frames.Clear();
                if (layer.VideoPointer(LeftDown, true, 19, 0) || layer.VideoPointer(LeftDown, true, 20, h) ||
                    frames.Count != 0) throw new Exception("black bars and toolbar are outside the video");
                if (!layer.VideoPointer(LeftDown, true, 30, 24) || !layer.down ||
                    frames.Count != 1 || !frames[0].Contains("3,53,10,3,54,24,")) throw new Exception("client pixel mapping");
                layer.lastMove = -10;
                layer.HandlePointer(MouseMoveMessage, new IntPtr(1), new IntPtr((60 << 16) | 70));
                layer.HandlePointer(LeftUp, IntPtr.Zero, new IntPtr((h << 16) | 0xfffd));
                if (layer.down || frames.Count != 4 || !frames[1].Contains("3,53,50,3,54,60,") ||
                    !frames[2].Contains("3,53,0,3,54," + (h - 1) + ",") || !frames[3].Contains("3,57,-1") ||
                    layer.HandlePointer(LeftUp, IntPtr.Zero, IntPtr.Zero))
                    throw new Exception("drag, signed coordinates or single release");
                foreach (int message in new[] { CaptureChanged, CancelMode, MouseMoveMessage })
                {
                    frames.Clear();
                    layer.VideoPointer(LeftDouble, true, 70, 60);
                    layer.HandlePointer(message, IntPtr.Zero, IntPtr.Zero);
                    if (layer.down || frames.Count != 2 || !frames[1].Contains("3,57,-1"))
                        throw new Exception("cancel interrupted gesture");
                }
            }
            finally { layer.Close(); Program.Video = video; Program.Rotation = rotation; }
        }
        Console.WriteLine("PASS controller clicks, drag outside, double click, lost capture and cancellation");
    }

    internal bool CheckController(bool multi)
    {
        if (ShowInTaskbar != multi || pad.IsHitTestVisible != multi) return false;
        foreach (int mouse in new[] { LeftDown, 0x204, 0x207 })
        {
            bool handled = false;
            var result = Hook(hwnd, 0x21, IntPtr.Zero, new IntPtr(mouse << 16), ref handled);
            if (!handled || result.ToInt32() != (multi && mouse == LeftDown ? 1 : 3)) return false;
        }
        if ((inputClient != null) != multi) return false;
        if (!multi) return Title == "DroidDeck 导航" &&
            (Native.GetWindowLong(hwnd,-20) & (ToolWindow|NoActivate)) == (ToolWindow|NoActivate);
        if (!inputClient.Focusable || inputClient.IsHitTestVisible ||
            System.Windows.Input.InputMethod.GetIsInputMethodEnabled(inputClient)) return false;
        UseDesktopIme(true);
        // Hidden windows never read the real desktop clipboard or accept text.
        readPaste = delegate { throw new Exception("paste while inactive"); };
        if (DirectedTyping(0x302, IntPtr.Zero, IntPtr.Zero)) return false;
        foreach (bool play in new[] {false, true, false})
        {
            if (play) { CommitText("a中"); directedCtrl = composing = true; }
            Toggle(play, false);
            if (characters.Length != 0 || textDelay.IsEnabled || directedCtrl || composing) return false;
            if (Title != "DroidDeck 反控" || System.Windows.Automation.AutomationProperties.GetName(this) != Title ||
                Playing != play || GetWindow(hwnd,4) != IntPtr.Zero ||
                (Native.GetWindowLong(hwnd,-20) & (ToolWindow|NoActivate|8)) != 0) return false;
        }
        return true;
    }

    internal void CheckInputFailure(ViewerRelay viewer)
    {
        relay = viewer;
        SendInput(KeyboardFrames.Paste("private test"), true);
        if (inputNotice.Visibility != Visibility.Visible || !noticeTimer.IsEnabled ||
            !inputNotice.Text.Contains("粘贴未发送") || inputNotice.Text.Contains("private test") || inputNotice.IsHitTestVisible)
            throw new Exception("missing or unsafe keyboard failure notice");
    }

    internal void CheckDirectKeys(ViewerRelay viewer)
    {
        relay = viewer;
        readPaste = delegate { throw new Exception("clipboard read while typing"); };
        foreach (bool raw in new[] { false, true })
            foreach (char vk in "NIHAO ")
                if (!TypeKey(vk, false, false, false, raw, false) || characters.Length != 0 || textDelay.IsEnabled)
                    throw new Exception("ordinary key routed to clipboard compatibility path");
    }

    internal void CheckLockedKey(ViewerRelay viewer)
    {
        var lit = new PhoneProbe.Sample(1, 10, true, true, null, null);
        for (int i = 0; i < 10; i++)
        {
            byte usage = (byte)(i == 0 ? 0x27 : 0x1d + i);
            foreach (int vk in new[] { '0' + i, 0x60 + i })
            {
                byte[] frame = LockScreenKey(lit, vk, true, ModifierKeys.None, false);
                if (frame == null || frame.Length != 26 || frame[7] != usage || frame[20] != 0)
                    throw new Exception("lock screen digit HID press/release");
            }
        }
        foreach (var sample in new[] { null, new PhoneProbe.Sample(2, 10, false, true, null, null),
            new PhoneProbe.Sample(3, 10, true, false, null, null), new PhoneProbe.Sample(4, 10, null, true, null, null) })
            if (LockScreenKey(sample, '7', true, ModifierKeys.None, false) != null)
                throw new Exception("lock screen requires a lit keyguard");
        if (LockScreenKey(lit, '7', false, ModifierKeys.None, false) != null ||
            LockScreenKey(lit, '7', true, ModifierKeys.Shift, false) != null ||
            LockScreenKey(lit, '7', true, ModifierKeys.None, true) != null ||
            LockScreenKey(lit, 'V', true, ModifierKeys.Control, false) != null ||
            LockScreenKey(lit, 'A', true, ModifierKeys.None, false) != null ||
            LockScreenKey(lit, 8, true, ModifierKeys.None, false)[7] != 0x2a ||
            LockScreenKey(lit, 13, true, ModifierKeys.None, false)[7] != 0x28)
            throw new Exception("lock screen filtering");
        if (!viewer.SendKeyboard(LockScreenKey(lit, '7', true, ModifierKeys.None, false)))
            throw new Exception("lock screen keyboard queue");
    }

    internal bool CheckVideoBounds()
    {
        const int w = 378, h = 825;
        AlignControls(h, 96);
        var size = new System.Windows.Size(w, h + ViewerLayout.BarPixels(96));
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        // InputHitTest skips hidden windows. Test the rendered control boundaries directly.
        return pad.ActualHeight == h && layoutArea.Height == h &&
               VisualTreeHelper.GetOffset(bar).Y == h &&
               VisualTreeHelper.HitTest(root, new System.Windows.Point(w / 2, h - .5)).VisualHit == pad &&
               VisualTreeHelper.HitTest(root, new System.Windows.Point(w / 2, h + 10)).VisualHit != pad;
    }
}
