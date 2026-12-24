using System;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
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
        using (var sink = new TouchBridge(delegate(string _) {}))
        {
            var layer = new ScreenLayer(IntPtr.Zero, sink);
            try { Require(layer.CheckVideoBounds(), "control overlap or bottom row not clickable"); }
            finally { layer.Close(); }
        }
        Console.WriteLine("PASS toolbar at 5 DPI values, 3 work areas, native placement and last-row hit test");
    }
}

public sealed partial class ScreenLayer
{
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
