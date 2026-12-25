using System;
using System.Windows;

public sealed partial class ScreenLayer
{
    ClipboardSync clipboard;
    IClipboardChannel clipboardChannel;
    Func<IntPtr, IClipboardPort> clipboardPort = window => new WindowsClipboard(window);
    Func<string, IClipboardChannel> openClipboard = serial => new ClipboardChannel(serial);
    bool clipboardStarting, clipboardFailed;
    internal bool SyncClipboard { get; private set; }

    void StartClipboard()
    {
        if (SyncClipboard) EnableClipboard(false);
    }

    void EnableClipboard(bool remember)
    {
        if (closed || relay == null || clipboardChannel != null) return;
        var channel = openClipboard(Program.Target);
        var sync = new ClipboardSync(clipboardPort(hwnd), relay.SendClipboard, () => relay.Connected);
        clipboardChannel = channel;
        clipboard = sync;
        SyncClipboard = clipboardStarting = true;
        clipboardFailed = false;
        UpdateButtons();
        // An old connection may finish starting after a rapid off/on. Never
        // attach it to the new listener, or let it change the menu state.
        channel.Start(
            () => Dispatcher.BeginInvoke(new Action(delegate {
                if (closed || clipboardChannel != channel) return;
                if (!sync.Start()) { ClipboardFailure(channel); return; }
                relay.StartClipboard();
                clipboardStarting = false;
                UpdateButtons();
                if (remember) SaveClipboardChoice();
            })),
            text => { if (!relay.IsTypingEcho(text)) sync.PhoneChanged(text); },
            () => Dispatcher.BeginInvoke(new Action(() => ClipboardFailure(channel))));
    }

    void ClipboardFailure(IClipboardChannel channel)
    {
        if (closed || clipboardChannel != channel) return;
        StopClipboard();
        SyncClipboard = false;
        clipboardFailed = true;
        UpdateButtons();
    }

    void StopClipboard()
    {
        var channel = clipboardChannel;
        clipboardChannel = null;
        clipboardStarting = false;
        if (clipboard != null)
        {
            relay.StopClipboard();
            clipboard.Dispose();
            clipboard = null;
        }
        if (channel != null) channel.Dispose();
    }

    void SaveClipboardChoice()
    {
        if (!ClipboardSettings.Save(Program.Root, Program.Target, SyncClipboard))
            MessageBox.Show(this, "无法保存设置，本次更改只对当前连接有效。下次连接会使用原来的设置。",
                "DroidDeck · 剪贴板同步", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void ToggleClipboard()
    {
        if (closed || editor != null || toolDialog != null || RestartWith != null || relay == null) return;
        if (!SyncClipboard) { EnableClipboard(true); return; }
        StopClipboard();
        SyncClipboard = clipboardFailed = false;
        UpdateButtons();
        SaveClipboardChoice();
    }
}
