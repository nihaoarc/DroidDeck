using System;
using System.Drawing;
using System.Runtime.InteropServices;

// Window, client and work area are all in screen pixels. A toolbar must never
// take pixels away from the touch plane while scrcpy still paints them.
internal static class ViewerLayout
{
    internal const int BarDip = 50;

    internal static int BarPixels(int dpi)
    {
        return (int)Math.Ceiling((double)BarDip * dpi / 96);
    }

    internal static Rectangle Fit(Rectangle client, Rectangle work, int topFrame, int dpi, bool maximized)
    {
        int limit = work.Bottom - BarPixels(dpi);
        if (client.Bottom <= limit) return client;
        // Preserve the title bar. A maximized window's invisible frame can
        // extend above the work area, so keep its existing client origin.
        int y = maximized ? client.Top : Math.Max(work.Top + topFrame, limit - client.Height);
        int height = Math.Min(client.Height, limit - y);
        if (height < 10) return client;
        int width = client.Width;
        if (!maximized && height < client.Height)
        {
            // Keep the source shape. On short displays let scrcpy letterbox
            // rather than shrink the five controls below a usable width.
            int scaled = (int)Math.Round((double)client.Width * height / client.Height);
            width = Math.Min(client.Width, Math.Max(scaled, (int)Math.Ceiling(260.0 * dpi / 96)));
        }
        return new Rectangle(client.X + (client.Width - width) / 2, y, width, height);
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Native.R rect);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        internal int size, flags;
        internal IntPtr active, focus, capture, menu, moving, caret;
        internal Native.R caretRect;
    }

    // Never fight the user's drag, take focus, or wait on another process.
    // Read back the actual client rectangle on the next overlay tick.
    internal static bool Reserve(IntPtr window, Rectangle client, Rectangle work, int dpi)
    {
        if (client.Bottom + BarPixels(dpi) <= work.Bottom) return true;
        Native.R outer;
        if (!GetWindowRect(window, out outer)) return false;
        var info = new GuiThreadInfo { size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        uint tid = GetWindowThreadProcessId(window, IntPtr.Zero);
        if (tid == 0 || (GetGUIThreadInfo(tid, ref info) && info.moving == window)) return false;
        var target = Fit(client, work, Math.Max(0, client.Y - outer.top), dpi, IsZoomed(window));
        if (target == client) return true;
        const uint noZOrder = 4, noActivate = 16, noOwnerZOrder = 0x200, asyncPosition = 0x4000;
        return Native.SetWindowPos(window, IntPtr.Zero,
            outer.left + target.X - client.X, outer.top + target.Y - client.Y,
            outer.right - outer.left + target.Width - client.Width,
            outer.bottom - outer.top + target.Height - client.Height,
            noZOrder | noActivate | noOwnerZOrder | asyncPosition);
    }
}
