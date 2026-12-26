using System;
using System.Runtime.InteropServices;

public sealed partial class ScreenLayer
{
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.P point);
    [DllImport("user32.dll")] static extern IntPtr GetCapture();
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr window);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    // Window-targeted mouse messages carry client pixels. WPF can instead
    // hit-test against the physical desktop cursor, which may be elsewhere.
    // Consume only the video surface's left-button gesture, exactly once.
    const int MouseMoveMessage = 0x200, LeftDown = 0x201, LeftUp = 0x202, LeftDouble = 0x203;
    const int CancelMode = 0x1F, CaptureChanged = 0x215;

    // Windows can stop delivering mouse events outside a background
    // controller. Only watch a button that was physically down
    // at the start. Window-directed presses have their own release message.
    bool physicalPress;
    long releasedAt;
    void CheckPointerRelease()
    {
        if (!physicalPress) return;
        if (GetAsyncKeyState(1) < 0) releasedAt = 0;
        else if (releasedAt == 0) releasedAt = stamp.ElapsedMilliseconds;
        else if (stamp.ElapsedMilliseconds - releasedAt >= 40) EndTouch();
    }

    bool HandlePointer(int message, IntPtr buttons, IntPtr position)
    {
        if (message == CancelMode || message == CaptureChanged)
        {
            if (down) EndTouch();
            return false;
        }
        bool start = message == LeftDown || message == LeftDouble;
        if (!start && (!down || (message != MouseMoveMessage && message != LeftUp))) return false;
        long bits = position.ToInt64();
        int px = (short)bits, py = (short)(bits >> 16);
        if (start)
        {
            if (closed || !IsEnabled || !IsVisible || editor != null || toolDialog != null || toolMenu.IsOpen ||
                px < 0 || py < 0 || px >= cw || py >= ch || !Native.IsWindowVisible(owner) || Native.IsIconic(owner))
                return false;
            var screen = new Native.P { x = px, y = py };
            if (!Native.ClientToScreen(hwnd, ref screen) || WindowFromPoint(screen) != hwnd) return false;
            physicalPress = GetAsyncKeyState(1) < 0;
            releasedAt = 0;
            if (physicalPress || Playing || Native.GetForegroundWindow() == hwnd || Native.GetForegroundWindow() == owner)
            {
                if (!Playing) inputClient.Margin = new System.Windows.Thickness(px * 96.0 / scale, py * 96.0 / scale, 0, 0);
                FocusOwner();
            }
            EndTouch();
        }
        return VideoPointer(message, (buttons.ToInt64() & 1) != 0, px, py);
    }

    bool VideoPointer(int message, bool pressed, int px, int py)
    {
        int x, y;
        if (message == LeftDown || message == LeftDouble)
        {
            if (!Map(px, py, cw, ch, Program.Video, Program.Rotation, false, out x, out y)) return false;
            if (hwnd != IntPtr.Zero) SetCapture(hwnd);
            down = true;
            lastMove = 0;
            touch.Down(x, y);
            return true;
        }
        if (!down) return false;
        if (message == MouseMoveMessage)
        {
            if (!pressed) { EndTouch(); return true; }
            // Leave room for two pointer samples per video frame. TouchFrames
            // coalesces consecutive positions if the device falls behind.
            long now = stamp.ElapsedMilliseconds;
            if (now - lastMove < videoSettings.MoveIntervalMs) return true;
            lastMove = now;
            if (relay != null) relay.Motion();
        }
        if (Map(px, py, cw, ch, Program.Video, Program.Rotation, true, out x, out y)) touch.Move(x, y);
        if (message == LeftUp) EndTouch();
        return true;
    }
}
