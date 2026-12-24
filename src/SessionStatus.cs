using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;

public sealed partial class ScreenLayer
{
    readonly WakeRefresh wake = new WakeRefresh();
    StreamStats stream;
    PhoneProbe probe;
    bool maximizeOnActivate;
    readonly ViewerBounds viewerBounds = new ViewerBounds();
    long nextStatus;
    internal WakeWindow WakePosition { get; private set; }

    static string Display(int? value)
    {
        return value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "—";
    }

    void UpdateReadings()
    {
        var sample = probe == null ? null : probe.Latest;
        SetReadings(stream == null ? null : stream.Fps, sample == null ? null : sample.Milliseconds);
    }

    void SetReadings(int? fps, int? milliseconds)
    {
        string rate = Display(fps), delay = Display(milliseconds);
        string summary = "实测 " + rate + " FPS     ·     ADB 延迟 " + delay + " ms";
        toolMenu.Tag = summary;
        AutomationProperties.SetHelpText(toolMenu, summary);
    }

    internal void Monitor(StreamStats stats, PhoneProbe phone, bool maximized)
    {
        stream = stats;
        probe = phone;
        maximizeOnActivate = maximized;
    }

    void RememberNormalBounds(System.Drawing.Rectangle client, System.Drawing.Rectangle work, int dpi)
    {
        viewerBounds.Observe(client, work, dpi, WakeWindow.IsZoomed(owner), Native.IsIconic(owner));
    }

    bool CanRestart()
    {
        return !closed && !Failed && RestartWith == null && editor == null && toolDialog == null &&
            !toolMenu.IsOpen && !down && !scrolling && (gameKeys == null || !gameKeys.HasPressedKeys);
    }

    bool CheckSession()
    {
        if (probe == null || stamp.ElapsedMilliseconds < nextStatus) return false;
        nextStatus = stamp.ElapsedMilliseconds + 250;
        // SW_MAXIMIZE activates the window. Never run it over another application.
        if (maximizeOnActivate && !Native.IsIconic(owner))
        {
            IntPtr foreground = Native.GetForegroundWindow();
            if (foreground == owner || foreground == hwnd)
            {
                maximizeOnActivate = false;
                Native.ShowWindow(owner, 3);
            }
        }
        bool wasInactive = wake.Inactive;
        wake.Observe(probe.Latest);
        if (wake.Inactive && !wasInactive) CancelInput();
        if (toolMenu.IsOpen) UpdateReadings();
        if (!wake.Pending || !wake.Take(CanRestart() && cw >= 10 && ch >= 10 &&
            Native.IsWindowVisible(owner) && !Native.IsIconic(owner))) return false;
        WakePosition = viewerBounds.Capture(owner, maximizeOnActivate);
        RestartWith = videoSettings;
        Close();
        return true;
    }
}
