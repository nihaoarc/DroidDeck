using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

public sealed partial class ScreenLayer
{
    // A real WPF text client gives the Windows IME somewhere to compose.
    // Its sole output is the committed text, never the candidate keystrokes.
    TextBox inputClient;
    TextBlock inputNotice;
    readonly DispatcherTimer noticeTimer = new DispatcherTimer();
    bool composing, directedCtrl, directedShift, shiftAlone;
    internal bool DesktopIme { get; private set; }
    readonly StringBuilder characters = new StringBuilder();
    readonly DispatcherTimer textDelay = new DispatcherTimer(DispatcherPriority.Input);
    Func<IntPtr, string> readPaste = WindowsClipboard.ReadPaste;

    bool KeyboardAvailable
    {
        get
        {
            return touch != null && !closed && !inGame && editor == null && toolDialog == null &&
                !toolMenu.IsOpen && IsEnabled && IsVisible && WindowState != WindowState.Minimized &&
                relay != null && relay.Connected && !Native.IsIconic(owner) &&
                Native.IsWindowVisible(owner);
        }
    }

    bool AcceptsTyping
    {
        get
        {
            var sample = probe == null ? null : probe.Latest;
            return !wake.Inactive && (sample == null || sample.Locked != true && sample.Awake != false) &&
                KeyboardAvailable;
        }
    }

    // A lit keyguard is still inactive for IME, clipboard, recovery and
    // window-directed typing. Accept only individual foreground key presses.
    static byte[] LockScreenKey(PhoneProbe.Sample sample, int vk, bool focused, ModifierKeys modifiers, bool repeat)
    {
        if (!focused || sample == null || sample.Awake != true || sample.Locked != true ||
            repeat || modifiers != ModifierKeys.None) return null;
        if (vk >= 0x60 && vk <= 0x69) vk = '0' + (vk - 0x60);
        if ((vk < '0' || vk > '9') && vk != 8 && vk != 13) return null;
        return KeyboardFrames.Tap(KeyboardFrames.Usage(vk, false));
    }

    void SetupKeyboard()
    {
        if (touch == null) return;
        inputNotice = View.Label("", 13, "#FFFFFF");
        inputNotice.Background = View.Ink("#22252C");
        inputNotice.Padding = new Thickness(12, 7, 12, 7);
        inputNotice.Margin = new Thickness(6, 0, 6, ViewerLayout.BarDip + 10);
        inputNotice.HorizontalAlignment = HorizontalAlignment.Center;
        inputNotice.VerticalAlignment = VerticalAlignment.Bottom;
        inputNotice.TextWrapping = TextWrapping.Wrap;
        inputNotice.IsHitTestVisible = false;
        inputNotice.Visibility = Visibility.Collapsed;
        root.Children.Add(inputNotice);
        noticeTimer.Interval = TimeSpan.FromSeconds(3);
        noticeTimer.Tick += delegate { noticeTimer.Stop(); inputNotice.Visibility = Visibility.Collapsed; };
        inputClient = new TextBox {
            Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, IsUndoEnabled = false,
            IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, AllowDrop = false
        };
        InputMethod.SetIsInputMethodEnabled(inputClient, DesktopIme);
        root.Children.Add(inputClient);
        TextCompositionManager.AddPreviewTextInputStartHandler(inputClient, delegate { composing = DesktopIme; });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(inputClient, delegate { composing = DesktopIme; });
        inputClient.PreviewTextInput += delegate(object sender, TextCompositionEventArgs args) {
            composing = false;
            args.Handled = true;
            if (!AcceptsTyping) return;
            if (!String.IsNullOrEmpty(args.Text) && args.Text[0] >= ' ') CommitText(args.Text);
        };
        DataObject.AddPastingHandler(inputClient, delegate(object sender, DataObjectPastingEventArgs args) {
            args.CancelCommand();
            if (AcceptsTyping) PasteFromComputer();
        });
        textDelay.Interval = TimeSpan.FromMilliseconds(32);
        textDelay.Tick += delegate { FlushCharacters(); };
        Activated += delegate { if (!Playing) FocusTyping(); };
        SourceInitialized += delegate { ComponentDispatcher.ThreadFilterMessage += FilterTyping; };
        Closed += delegate { noticeTimer.Stop(); ComponentDispatcher.ThreadFilterMessage -= FilterTyping; ResetTyping(); };
    }

    void SendInput(byte[] batch, bool paste = false)
    {
        if (relay != null && relay.SendKeyboard(batch)) return;
        // Never retry input into a different field or reveal the user's text.
        inputNotice.Text = batch == null ? "无法发送这段文字，请缩短或检查内容" :
            paste ? "粘贴未发送，请稍后重试" : "按键未发送，请稍后重试";
        inputNotice.Visibility = Visibility.Visible;
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    internal void UseDesktopIme(bool enabled)
    {
        if (inputClient == null || closed || DesktopIme == enabled) return;
        ResetTyping();
        DesktopIme = enabled;
        InputMethod.SetIsInputMethodEnabled(inputClient, enabled);
        UpdateButtons();
    }

    void FocusTyping()
    {
        if (!KeyboardAvailable) return;
        // Leave the Windows text client (and its IME) outside lock-screen entry.
        UIElement target = AcceptsTyping ? (UIElement)inputClient : this;
        if (target.IsKeyboardFocused) return;
        if (!IsActive) Activate();
        if (IsActive) Keyboard.Focus(target);
    }

    void ResetTyping()
    {
        textDelay.Stop();
        characters.Clear();
        directedCtrl = directedShift = shiftAlone = composing = false;
        if (inputClient != null && inputClient.Text.Length != 0) inputClient.Clear();
        if (relay != null) relay.CancelTyping();
    }

    void FlushCharacters()
    {
        textDelay.Stop();
        if (characters.Length == 0) return;
        string text = characters.ToString();
        characters.Clear();
        if (DesktopIme && AcceptsTyping) SendInput(KeyboardFrames.Paste(text), true);
    }

    void CommitText(string text)
    {
        // Character-only automation has no physical key event. In phone mode
        // send representable keys only. Never silently fall back to pasting.
        if (!DesktopIme)
        {
            if (AcceptsTyping) SendInput(KeyboardFrames.Characters(text));
            return;
        }
        // Opt-in Windows IME compatibility mode batches consecutive WM_CHAR units.
        if (characters.Length + text.Length > ClipboardFrames.MaxTextBytes) FlushCharacters();
        characters.Append(text);
        textDelay.Start();
    }

    void PasteFromComputer()
    {
        FlushCharacters();
        string text = readPaste(hwnd);
        if (!String.IsNullOrEmpty(text) && AcceptsTyping)
            SendInput(KeyboardFrames.Paste(text.Replace("\r\n", "\n")), true);
    }

    bool TypeKey(int vk, bool control, bool shift, bool extended, bool raw, bool repeat)
    {
        if (control && vk == 'V' || shift && vk == 0x2d)
        {
            if (!repeat) PasteFromComputer();
            return true;
        }
        if (DesktopIme && raw && !control)
        {
            char ch = KeyboardFrames.Printable(vk, shift);
            if (ch != 0) { CommitText(ch.ToString()); return true; }
        }
        // For a focused client, leave printable keys to Windows layout/IME.
        // Send editing keys here only when there is no unfinished composition.
        if (DesktopIme && !raw && !control && !(vk == 8 || vk == 9 || vk == 13 || vk == 27 ||
                vk >= 0x21 && vk <= 0x28 || vk == 0x2d || vk == 0x2e ||
                vk >= 0x70 && vk <= 0x7b)) return false;
        byte usage = KeyboardFrames.Usage(vk, extended);
        if (usage == 0) return false;
        FlushCharacters();
        SendInput(KeyboardFrames.Tap(usage, (byte)((control ? 1 : 0) | (shift ? 2 : 0))));
        return true;
    }

    void TypingKey(KeyEventArgs e)
    {
        if (!KeyboardAvailable) return;
        if (!AcceptsTyping)
        {
            if (e.Key == Key.System) return;
            e.Handled = true;
            var report = LockScreenKey(probe == null ? null : probe.Latest, KeyInterop.VirtualKeyFromKey(e.Key),
                IsActive && IsKeyboardFocusWithin && Native.GetForegroundWindow() == hwnd, Keyboard.Modifiers, e.IsRepeat);
            if (report != null) SendInput(report);
            return;
        }
        if (composing || e.Key == Key.ImeProcessed || e.Key == Key.DeadCharProcessed) return;
        var mods = Keyboard.Modifiers;
        if ((mods & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0 || e.Key == Key.System) return;
        e.Handled = TypeKey(KeyInterop.VirtualKeyFromKey(e.Key), directedCtrl || (mods & ModifierKeys.Control) != 0,
            directedShift || (mods & ModifierKeys.Shift) != 0, false, false, e.IsRepeat);
    }

    // Handle only messages addressed to our own controller HWND. Filter
    // queued keys before TranslateMessage can synthesize a second WM_CHAR.
    void FilterTyping(ref MSG message, ref bool handled)
    {
        if (handled || message.hwnd != hwnd) return;
        if (DirectedTyping(message.message, message.wParam, message.lParam)) handled = true;
    }

    bool DirectedTyping(int msg, IntPtr w, IntPtr l)
    {
        const int keyDown = 0x100, keyUp = 0x101, character = 0x102, unicode = 0x109, paste = 0x302;
        if (msg != keyDown && msg != keyUp && msg != character && msg != unicode && msg != paste) return false;
        if (!AcceptsTyping) return false;
        if (msg == paste) { PasteFromComputer(); return true; }
        int vk = unchecked((int)w.ToInt64());
        if (msg == unicode && vk == 0xffff) return true;
        bool focused = inputClient.IsKeyboardFocused && Native.GetForegroundWindow() == hwnd;
        bool pressed = msg == keyDown;
        if (pressed || msg == keyUp)
        {
            if (vk == 0x10 || vk == 0xa0 || vk == 0xa1)
            {
                // Some Android IMEs use a lone Shift tap to switch languages.
                if (pressed && !directedShift) shiftAlone = !DesktopIme && !directedCtrl;
                if (!pressed && directedShift && shiftAlone) SendInput(KeyboardFrames.ShiftTap());
                directedShift = pressed;
                return !focused;
            }
            if (pressed) shiftAlone = false;
            if (vk == 0x11 || vk == 0xa2 || vk == 0xa3) { directedCtrl = pressed; return !focused; }
        }
        if (msg != unicode && focused) return false;
        if (msg == character || msg == unicode)
        {
            if (vk == 0x16) { PasteFromComputer(); return true; }
            if (vk == 8 || vk == 13 || vk == 9) return TypeKey(vk, false, false, false, true, false);
            if (vk < 32 || vk > 0x10ffff) return false;
            CommitText(vk <= 0xffff ? ((char)vk).ToString() : Char.ConvertFromUtf32(vk));
            return true;
        }
        if (vk == 0xe7 || vk == 0xe5) return false; // VK_PACKET, VK_PROCESSKEY
        if (!pressed) return false;
        return TypeKey(vk, directedCtrl, directedShift, (l.ToInt64() & 0x1000000) != 0,
            true, (l.ToInt64() & 0x40000000) != 0);
    }
}
