using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

public sealed partial class ScreenLayer
{
    sealed class TestListener : IClipboardChannel
    {
        internal Action Ready, Failed;
        internal Action<string> Receive;
        internal bool Stopped;
        public void Start(Action ready, Action<string> receive, Action fail)
        {
            Ready = ready;
            Failed = fail;
            Receive = receive;
        }
        public void Dispose() { Stopped = true; }
    }

    sealed class TestPort : IClipboardPort
    {
        internal bool Active;
        public uint Sequence { get { return 0; } }
        public bool Start() { Active = true; return true; }
        public void Stop() { Active = false; }
        public bool TryRead(uint expected, out string value) { throw new Exception("read at startup"); }
        public bool TryWrite(uint expected, string value) { throw new Exception("late write"); }
    }

    static void VerifyTool(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException("Tools: " + detail);
    }

    // Render the controls unshown so no popup or focus change is needed in a test.
    void ArrangeTools(int width)
    {
        AlignControls(330, 96);
        var bounds = new Size(width, 330 + ViewerLayout.BarPixels(96));
        root.Measure(bounds);
        root.Arrange(new Rect(bounds));
        root.UpdateLayout();
        var grid = (Grid)bar.Child;
        VerifyTool(grid.ColumnDefinitions.Count == 2 && grid.Children.Count == 3 &&
            grid.Children[1] is Border && grid.Children[2] == toolsButton && Grid.GetColumn(toolsButton) == 1,
            "toolbar contains only navigation, separator and tools with no metrics column");
        VerifyTool(((UniformGrid)grid.Children[0]).Children.Count == 3 && toolsButton.ActualWidth >= 38,
            "navigation keys and tools must fit");
        var pt = toolsButton.TranslatePoint(new Point(toolsButton.ActualWidth/2, 16), root);
        var hit = VisualTreeHelper.HitTest(root, pt);
        VerifyTool(pt.Y >= 330 && hit != null && toolsButton.IsAncestorOf(hit.VisualHit), "tool hit target");
    }

    void DrawToolsExample()
    {
        toolMenu.Measure(new Size(toolMenu.Width, Double.PositiveInfinity));
        toolMenu.Arrange(new Rect(toolMenu.DesiredSize));
        toolMenu.UpdateLayout();
        var readings = (TextBlock)toolMenu.Template.FindName("measurements", toolMenu);
        VerifyTool(readings != null && readings.Text == (string)toolMenu.Tag &&
            readings.Text.Contains("87 FPS") && readings.Text.Contains("ADB 延迟 14 ms") &&
            !bar.IsAncestorOf(readings), "only the tools menu renders live readings");
        var version = (TextBlock)toolMenu.Template.FindName("version", toolMenu);
        VerifyTool(version != null && version.Text == "DroidDeck " + Program.VersionLabel &&
            version.ActualHeight > 0 && !bar.IsAncestorOf(version), "visible version in tools only");
        VerifyTool(Math.Abs(toolMenu.ActualWidth - 268) < 1 && toolMenu.ActualHeight > 358 && toolMenu.ActualHeight < 408 &&
            gameItem.ActualWidth > 236 && editorItem.ActualHeight >= 40 && recoveryItem.ActualHeight >= 40 &&
            ((TextBlock)recoveryItem.Tag).ActualWidth >= 72, "visible menu layout");
        int width = (int)bar.ActualWidth;
        int height = (int)Math.Ceiling(toolMenu.ActualHeight) + 20 + ViewerLayout.BarDip;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(View.Ink("#111319"), null, new Rect(0,0,width,height));
            dc.DrawRectangle(new VisualBrush(toolMenu) { AutoLayoutContent = false }, null,
                new Rect(width - toolMenu.Width - 8, 10, toolMenu.Width, toolMenu.ActualHeight));
            dc.DrawRectangle(new VisualBrush(bar) { AutoLayoutContent = false }, null,
                new Rect(0, height - ViewerLayout.BarDip, width, ViewerLayout.BarDip));
        }
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(picture));
        using (var file = File.Create(System.IO.Path.Combine(Program.Root, "Tools.png"))) png.Save(file);
    }

    void CheckMouseNavigation()
    {
        var strip = (UniformGrid)((Grid)bar.Child).Children[0];
        var buttons = new[] { MouseButton.Middle, MouseButton.XButton2, MouseButton.XButton1, MouseButton.Right, MouseButton.Left };
        int[] expected = { 3, 2, 1, 1, 0 };
        for (int i = 0; i < buttons.Length; i++)
        {
            int calls = 0, action = 0;
            foreach (var edge in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
            {
                var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, buttons[i]) { RoutedEvent = edge };
                bool handled = HandleMouseNavigation(e, id => { calls++; action = id; });
                bool shortcut = expected[i] != 0;
                VerifyTool(handled == shortcut && e.Handled == shortcut && calls == (shortcut ? 1 : 0) &&
                    action == expected[i], "mouse navigation on press only " + buttons[i]);
            }
            if (i < 3) VerifyTool((int)((Button)strip.Children[i]).Tag == action, "same action as toolbar " + buttons[i]);
        }
        Console.WriteLine("PASS mouse X1 back, X2 home, middle recents, right back and left passthrough");
    }

    void CheckGameShortcuts()
    {
        using (var source = new HwndSource(new HwndSourceParameters("Game keys") { WindowStyle = 0 }))
        {
            foreach (var modifier in new[] { ModifierKeys.Alt, ModifierKeys.Control, ModifierKeys.Windows,
                ModifierKeys.Control | ModifierKeys.Shift })
            {
                var shortcut = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                DispatchKey(shortcut, true, modifier);
                VerifyTool(!shortcut.Handled && Playing, "intercepted " + modifier + "+Esc");
            }
            var release = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.W)
                { RoutedEvent = Keyboard.PreviewKeyUpEvent };
            DispatchKey(release, false, ModifierKeys.Control);
            VerifyTool(release.Handled, "lost key release with Ctrl held");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            DispatchKey(escape, true, ModifierKeys.None);
            VerifyTool(escape.Handled && !Playing, "plain Esc must exit game mode");
        }
        Console.WriteLine("PASS game mode preserves system Esc shortcuts, key releases and plain Esc exit");
    }

    void CheckWheelScroll()
    {
        // Use the unshown game layer and its offline touch sink, never the desktop pointer.
        VerifyTool(Playing && !IsVisible, "hidden game layer");
        cw = Program.Video / 10000;
        ch = Program.Video % 10000;
        scale = 96;
        foreach (int delta in new[] { 120, -120 })
        {
            var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = Mouse.MouseWheelEvent };
            pad.RaiseEvent(e);
            VerifyTool(e.Handled && scrolling && scroll.IsEnabled && (wheelTo - wheelY) * delta > 0,
                "wheel still scrolls in both directions");
            EndTouch();
        }
        Console.WriteLine("PASS wheel rotation scrolls independently of middle click");
    }

    internal static void TestTools()
    {
        var connection = new ConnectWindow("");
        try
        {
            var body = (StackPanel)((ScrollViewer)connection.Content).Content;
            var header = (DockPanel)body.Children[0];
            header.Measure(new Size(320, Double.PositiveInfinity));
            header.Arrange(new Rect(0, 0, 320, header.DesiredSize.Height));
            var version = (TextBlock)header.Children[0];
            var build = typeof(Program).Assembly.GetName().Version;
            VerifyTool(Program.VersionLabel == "v" + (build.Revision == 0 ? build.ToString(3) : build.ToString()) &&
                version.Text == Program.VersionLabel && version.ActualWidth > 0 && header.ActualHeight < 45 &&
                connection.Title == ConnectWindow.WindowTitle, "version beside connection title, unchanged window identity");
        }
        finally { connection.Close(); }

        var chosen = new VideoSettings(2, 90);
        var basic = new ScreenLayer(IntPtr.Zero, null, chosen);
        try
        {
            basic.recoveryItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            basic.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
            VerifyTool(basic.recoveryItem.IsEnabled && basic.recoveryItem.StaysOpenOnClick &&
                ((TextBlock)basic.recoveryItem.Tag).Text == "连接中断" && basic.RestartWith == null,
                "recovery reports a missing connection in place without scheduling a restart");
        }
        finally { basic.Close(); }
        string savedTarget = Program.Target;
        try
        {
            Program.Target = "adb-test-viewer._adb-tls-connect._tcp";
            foreach (int cap in VideoSettings.FrameRates)
            {
                string options = Program.ViewerStartInfo(true, new VideoSettings(2, cap)).Arguments;
                VerifyTool(cap >= 90 ? options.Contains(" --video-buffer=16 ") : !options.Contains("--video-buffer"),
                    "timestamp buffer only for high refresh rates");
            }
            foreach (bool multi in new[] {false, true})
            {
                string args = Program.ViewerStartInfo(multi, chosen).Arguments;
                VerifyTool(args.StartsWith("-s " + Program.Target + " ") && args.Contains(" " + chosen.Arguments + " ") &&
                    args.Contains("--print-fps") && args.Contains("--no-clipboard-autosync") && args.Contains("--mouse=disabled") == multi &&
                    !args.Contains("--max-fps=60"), "selected stream and original control mode");
                VerifyTool(multi ? !args.Contains("--mouse-bind") : args.Contains(" --mouse-bind=bsbh:+sbh "),
                    "only basic mode delegates mouse navigation to scrcpy");

            }
        }
        finally { Program.Target = savedTarget; }
        try
        {
            Program.Target = "adb-menu-test._adb-tls-connect._tcp";
            foreach (bool enabled in new[] {false, true})
            using (var channel = new ViewerRelay())
            using (var sink = new TouchBridge(delegate(string packet) {}))
            {
                var toggle = new ScreenLayer(IntPtr.Zero, enabled ? sink : null, chosen);
                TestListener listener = null;
                var port = new TestPort();
                toggle.openClipboard = serial => listener = new TestListener();
                toggle.clipboardPort = window => port;
                Action flush = () => toggle.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
                Action click = delegate {
                    toggle.clipboardItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    flush();
                    VerifyTool(!toggle.closed && toggle.RestartWith == null && toggle.WakePosition == null &&
                        toggle.relay == channel && toggle.videoSettings == chosen && toggle.inGame == enabled,
                        "clipboard toggle must preserve session and game mode");
                };
                try
                {
                    toggle.Monitor(null, null, false, channel, enabled);
                    toggle.Toggle(enabled, false);
                    toggle.StartClipboard();
                    toggle.UpdateButtons();
                    VerifyTool(toggle.clipboardItem.StaysOpenOnClick && toggle.clipboardItem.IsEnabled &&
                        toggle.SyncClipboard == enabled && toggle.clipboardStarting == enabled, "clipboard status");
                    if (!enabled) click();
                    var stale = listener;
                    click(); // Disable while the Android helper is still starting.
                    VerifyTool(stale.Stopped && !toggle.SyncClipboard && !port.Active, "cancel starting listener");
                    click();
                    stale.Ready(); stale.Failed(); stale.Receive("ignore"); flush();
                    VerifyTool(toggle.clipboardStarting && !port.Active && !toggle.clipboardFailed, "stale callbacks");
                    listener.Ready(); flush();
                    VerifyTool(port.Active && !toggle.clipboardStarting && toggle.SyncClipboard &&
                        ((TextBlock)toggle.clipboardItem.Tag).Text.Contains("双向") &&
                        ClipboardSettings.Load(Program.Root, Program.Target), "live enable and persist");
                    listener.Receive("pending");
                    click();
                    VerifyTool(listener.Stopped && !port.Active && !toggle.SyncClipboard &&
                        !ClipboardSettings.Load(Program.Root, Program.Target), "live disable and persist");
                    click(); listener.Failed(); flush();
                    VerifyTool(!toggle.SyncClipboard && toggle.clipboardFailed && !port.Active, "listener failure isolated");
                    click(); listener.Ready(); flush();
                    VerifyTool(port.Active && !toggle.clipboardFailed, "retry without restart");
                }
                finally { toggle.Close(); }
                VerifyTool(listener.Stopped && !port.Active, "stop listener on window close");
            }
        }
        finally { Program.Target = savedTarget; }
        Console.WriteLine("PASS clipboard toggle preserves viewer, game and video settings across cancellation, retry and reopen");
        using (var sink = new TouchBridge(delegate(string packet) {}))
        {
            var layer = new ScreenLayer(IntPtr.Zero, sink, chosen);
            try
            {
                layer.ArrangeTools(174);
                layer.UpdateReadings();
                VerifyTool(((string)layer.toolMenu.Tag).Contains("— FPS"), "unavailable measurements");
                layer.ArrangeTools(260);
                layer.SetReadings(0, 1234);
                VerifyTool(((string)layer.toolMenu.Tag).Contains("0 FPS") && ((string)layer.toolMenu.Tag).Contains("1234 ms"),
                    "zero frames and high delay in tools");
                layer.ArrangeTools(820);
                layer.ArrangeTools(378);
                layer.SetReadings(87, 14);
                VerifyTool(AutomationProperties.GetHelpText(layer.toolMenu) == (string)layer.toolMenu.Tag,
                    "accessible readings on the menu");
                VerifyTool(layer.CanRestart(), "refresh when idle");
                layer.toolDialog = new Window();
                VerifyTool(!layer.CanRestart(), "never interrupt a transfer or a settings dialog");
                layer.toolDialog.Close();
                layer.toolDialog = null;
                Console.WriteLine("PASS metrics only in tools, compact and wide navigation, protected transfers");
                layer.CheckMouseNavigation();
                VerifyTool(layer.gameItem.IsEnabled && layer.editorItem.IsEnabled &&
                    layer.toolLabel.Visibility == Visibility.Visible && layer.videoItem.IsEnabled &&
                    layer.recoveryItem.IsEnabled && AutomationProperties.GetName(layer.recoveryItem) == "恢复画面" &&
                    layer.toolMenu.Items.IndexOf(layer.recoveryItem) == layer.toolMenu.Items.IndexOf(layer.videoItem) + 1 &&
                    layer.transferItem.IsEnabled && ((TextBlock)layer.videoItem.Tag).Text == chosen.Summary,
                    "available tools and active settings");
                VerifyTool(layer.clipboardItem.IsEnabled && ((TextBlock)layer.clipboardItem.Tag).Text == "已关闭" &&
                    AutomationProperties.GetName(layer.clipboardItem) == "剪贴板同步" &&
                    layer.toolMenu.Items.IndexOf(layer.clipboardItem) == layer.toolMenu.Items.IndexOf(layer.transferItem) + 1,
                    "clipboard opt-in grouped with file transfer");
                VerifyTool(layer.typingItem.StaysOpenOnClick && !layer.DesktopIme &&
                    ((TextBlock)layer.typingItem.Tag).Text == "手机输入法", "phone typing by default");
                foreach (bool computer in new[] { true, false })
                {
                    layer.typingItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    layer.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
                    VerifyTool(layer.DesktopIme == computer && InputMethod.GetIsInputMethodEnabled(layer.inputClient) == computer &&
                        !layer.SyncClipboard && layer.RestartWith == null && !layer.closed &&
                        ((TextBlock)layer.typingItem.Tag).Text.Contains("剪贴板") == computer, "separate typing and sync");
                }
                Console.WriteLine("PASS phone keyboard default and optional desktop IME without reconnect or sync change");
                layer.DrawToolsExample();
                var detail = (TextBlock)layer.recoveryItem.Tag;
                string idle = detail.Text;
                layer.ShowRecoveryStatus("恢复中…");
                layer.UpdateButtons();
                VerifyTool(detail.Text == "恢复中…" && AutomationProperties.GetHelpText(layer.recoveryItem) == detail.Text,
                    "recovery status survives menu refresh");
                layer.ShowRecoveryStatus("");
                VerifyTool(idle.Length > 0 && detail.Text == idle, "clear recovery status");
                Console.WriteLine("PASS app version, compact tools layout and recovery status in both control modes");
                foreach (bool enable in new[] {true, false})
                {
                    layer.gameItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    layer.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
                    VerifyTool(layer.Playing == enable && layer.ResumeGame == enable && layer.typingItem.IsEnabled != enable &&
                        AutomationProperties.GetName(layer.toolsButton).Contains("工具"), "toggle game mode");
                    if (enable) layer.CheckWheelScroll();
                }
                layer.Toggle(true, false);
                layer.CheckGameShortcuts();
                layer.editor = new KeyEditor(GameMap.Load(true), true);
                VerifyTool(!layer.CanRestart(), "never discard a key layout draft");
                layer.UpdateButtons();
                VerifyTool(!layer.videoItem.IsEnabled && !layer.recoveryItem.IsEnabled && !layer.gameItem.IsEnabled &&
                    !layer.clipboardItem.IsEnabled && layer.editorItem.IsEnabled && layer.transferItem.IsEnabled, "protect draft keys during editing");
            }
            finally { layer.Close(); }
        }
        Console.WriteLine("PASS viewer arguments, compact toolbar, tools menu, game mode and draft protection");
    }
}
