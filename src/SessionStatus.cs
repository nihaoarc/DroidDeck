using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;

public sealed partial class ScreenLayer
{
    readonly WakeRefresh wake = new WakeRefresh();
    readonly VideoRecovery recovery = new VideoRecovery();
    ViewerRelay relay;
    long statusUntil;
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

    internal void Monitor(StreamStats stats, PhoneProbe phone, bool maximized, ViewerRelay viewer, bool syncClipboard)
    {
        stream = stats;
        probe = phone;
        relay = viewer;
        SyncClipboard = viewer != null && syncClipboard;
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

    void ReportRecovery(string text)
    {
        ShowRecoveryStatus(text);
        statusUntil = stamp.ElapsedMilliseconds + 10000;
    }

    void RecoverVideo()
    {
        if (closed || editor != null || toolDialog != null || RestartWith != null) return;
        var sample = probe == null ? null : probe.Latest;
        if (wake.Inactive || (sample != null && (sample.Awake == false || sample.Locked == true)))
        {
            ReportRecovery("请先解锁");
            return;
        }
        RequestRecovery(true);
    }

    void RequestRecovery(bool manual, bool onWake = false)
    {
        if (relay == null || !relay.Connected) { if (!onWake) ReportRecovery("连接中断"); return; }
        long now = relay.Now;
        if (!onWake && !recovery.CanBegin(now, manual)) return;
        long session = relay.Video.Sessions;
        int resets = stream.ResetCount;
        if (!relay.RequestReset()) { if (!onWake) ReportRecovery("请稍后重试"); return; }
        recovery.Begin(now, session, resets, onWake);
        if (!onWake) ReportRecovery("恢复中…");
        else if (statusUntil != 0) { statusUntil = 0; ShowRecoveryStatus(null); }
    }

    void CheckSession()
    {
        if (probe == null || stamp.ElapsedMilliseconds < nextStatus) return;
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
        var sample = probe.Latest;
        bool screenOn = wake.Observe(sample);
        if (wake.Inactive && !wasInactive) { navigation.Cancel(); CancelInput(); }
        if (toolMenu.IsOpen) UpdateReadings();
        // Reset video on the screen-on edge. Unlocking later never sends a
        // second reset. Do not touch focus, window state, tools or input here.
        long now = relay.Now;
        if (screenOn && !closed && !Failed && RestartWith == null) RequestRecovery(false, true);
        if (wake.Take(true)) recovery.ForgetMotion(now);
        var video = relay.Video;
        string status = recovery.Progress(now, relay.Connected, video.ReadySession, stream.ResetCount);
        if (status != null && !recovery.Silent) ReportRecovery(status);
        else if (statusUntil != 0 && stamp.ElapsedMilliseconds >= statusUntil)
        {
            statusUntil = 0;
            ShowRecoveryStatus(null);
        }
        bool active = !wake.Pending && !wake.Inactive && relay.Connected && video.Valid && video.Sessions > 0 &&
            cw >= 10 && ch >= 10 && Native.IsWindowVisible(owner) && !Native.IsIconic(owner);
        if (recovery.Stalled(now, relay.LastMotion, video.LastFrameMs, sample, active, CanRestart(), video.Jittery))
            RequestRecovery(false);
    }
}
