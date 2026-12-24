using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// scrcpy takes a normal client rectangle in screen pixels. Maximization is
// applied separately on activation and must never change the restore size.
internal sealed class ViewerBounds
{
    Rectangle normal, workArea;
    int normalDpi;

    internal void Observe(Rectangle client, Rectangle work, int dpi, bool maximized, bool minimized)
    {
        if (maximized || minimized || client.Width < 10 || client.Height < 10) return;
        normal = client;
        workArea = work;
        normalDpi = dpi;
    }

    internal WakeWindow Capture(IntPtr window, bool maximizeOnActivate)
    {
        bool zoomed = WakeWindow.IsZoomed(window);
        var screen = Screen.FromHandle(window);
        int dpi = (int)Native.GetDpiForWindow(window);
        if (dpi < 72) dpi = 96;
        // A settings change can run before the next layout tick after a move.
        Native.R rect;
        var origin = new Native.P();
        if (!zoomed && !Native.IsIconic(window) && Native.GetClientRect(window, out rect) &&
            Native.ClientToScreen(window, ref origin))
            Observe(new Rectangle(origin.x, origin.y, rect.right, rect.bottom), screen.WorkingArea, dpi, false, false);

        return Restore(screen.WorkingArea, dpi, zoomed || maximizeOnActivate,
            () => ReadNormal(window, screen, dpi));
    }

    internal WakeWindow Restore(Rectangle work, int dpi, bool maximized, Func<Rectangle> readNormal)
    {
        // If the viewer started maximized, or moved to a new display while
        // maximized, get the system's restore rectangle instead of stale pixels.
        var bounds = normalDpi == dpi && workArea == work && !normal.IsEmpty ? normal : readNormal();
        // Empty means scrcpy chooses a fresh normal size, never the fullscreen one.
        return new WakeWindow(bounds.X, bounds.Y, bounds.Width, bounds.Height, maximized);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        internal int length, flags, show;
        internal Native.P minimum, maximum;
        internal Native.R normal;
    }

    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] static extern bool AdjustWindowRectExForDpi(
        ref Native.R rect, int style, bool hasMenu, int extendedStyle, uint dpi);

    internal static Rectangle ReadNormal(IntPtr window, Screen screen, int dpi)
    {
        var placement = new Placement { length = Marshal.SizeOf(typeof(Placement)) };
        if (!GetWindowPlacement(window, ref placement)) return Rectangle.Empty;
        var r = placement.normal;
        const int minimized = 0x20000000, maximized = 0x01000000, toolWindow = 0x80;
        int style = Native.GetWindowLong(window, -16) & ~(minimized | maximized);
        int extended = Native.GetWindowLong(window, -20);
        var frame = new Native.R();
        if (!AdjustWindowRectExForDpi(ref frame, style, false, extended, (uint)dpi)) return Rectangle.Empty;
        // WINDOWPLACEMENT uses workspace coordinates for ordinary top-level windows.
        int dx = (extended & toolWindow) == 0 ? screen.WorkingArea.X - screen.Bounds.X : 0;
        int dy = (extended & toolWindow) == 0 ? screen.WorkingArea.Y - screen.Bounds.Y : 0;
        var client = Rectangle.FromLTRB(r.left + dx - frame.left, r.top + dy - frame.top,
                                        r.right + dx - frame.right, r.bottom + dy - frame.bottom);
        if (client.Width < 10 || client.Height < 10 || !screen.WorkingArea.IntersectsWith(client))
            return Rectangle.Empty;
        return client;
    }
}
