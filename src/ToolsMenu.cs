using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

public sealed partial class ScreenLayer
{
    readonly VideoSettings videoSettings;
    readonly ContextMenu toolMenu = new ContextMenu();
    readonly TextBlock toolLabel = View.Label("工具", 13, "#F3F5FA", true);
    Button toolsButton;
    MenuItem gameItem, editorItem, videoItem, recoveryItem, transferItem, clipboardItem, typingItem;
    string recoveryStatus;
    Window toolDialog;
    internal VideoSettings RestartWith { get; private set; }
    internal bool ResumeGame { get { return inGame; } }

    static Path ToolIcon(string data, double size, string color)
    {
        return new Path { Data = Geometry.Parse(data), Stroke = View.Ink(color), StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, Width = size, Height = size, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center };
    }

    static readonly ControlTemplate ItemStyle = (ControlTemplate)XamlReader.Parse(@"
        <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
          xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'>
          <Border x:Name='row' Background='Transparent' CornerRadius='8' Padding='11,0' Height='44'>
            <ContentPresenter ContentSource='Header' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='row' Property='Background' Value='#3C424D'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.55'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>");

    MenuItem AddTool(string label, string drawing, Action action)
    {
        var row = new DockPanel();
        var icon = ToolIcon(drawing, 18, "#BBD8FF");
        icon.Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(icon);
        row.Children.Add(View.Label(label, 14, "#F8F9FC"));
        var detail = View.Label("", 12, "#C1CAD8");
        detail.TextAlignment = TextAlignment.Right;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.Margin = new Thickness(10, 0, 0, 0);
        row.Children.Add(detail);
        var item = new MenuItem { Header = row, Template = ItemStyle, Tag = detail, Cursor = Cursors.Hand };
        AutomationProperties.SetName(item, label);
        item.Click += delegate {
            // Let the menu release capture and restore focus before opening another window.
            if (!item.StaysOpenOnClick) toolMenu.IsOpen = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate {
                if (!closed && toolDialog == null && item.IsEnabled) action();
            }));
        };
        toolMenu.Items.Add(item);
        return item;
    }

    void SetupTools(UniformGrid strip)
    {
        bar.Child = null;
        var tools = new Grid { Margin = new Thickness(5, 0, 6, 0), MaxWidth = 540 };
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star), MaxWidth = 102 });
        strip.Margin = new Thickness(0, 2, 5, 3);
        tools.Children.Add(strip);
        tools.Children.Add(new Border { Width = 1, Height = 20, Background = View.Ink("#454750"),
            HorizontalAlignment = HorizontalAlignment.Right });

        var caption = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        caption.Children.Add(ToolIcon("M2,2H8V8H2Z M13,2H19V8H13Z M2,13H8V19H2Z M13,13H19V19H13Z", 17, "#F3F5FA"));
        toolLabel.Margin = new Thickness(7, 0, 0, 0);
        caption.Children.Add(toolLabel);
        toolsButton = View.ActionButton("工具", OpenTools);
        toolsButton.Content = caption;
        toolsButton.FontFamily = new FontFamily("Microsoft YaHei UI");
        toolsButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        toolsButton.Focusable = false;
        toolsButton.Height = 38;
        toolsButton.Margin = new Thickness(5, 0, 0, 0);
        toolsButton.SizeChanged += delegate { FitToolsLabel(); };
        // WPF dismisses a captured ContextMenu before redispatching the same
        // mouse-down to the button. Do not reopen on that press's mouse-up.
        int? dismissal = null;
        toolMenu.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent,
            new MouseButtonEventHandler(delegate(object sender, MouseButtonEventArgs e) {
                if (e.ChangedButton == MouseButton.Left) dismissal = e.Timestamp;
            }), true);
        toolsButton.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
            if (dismissal == e.Timestamp) { toolMenu.IsOpen = false; e.Handled = true; }
            dismissal = null;
        };
        Grid.SetColumn(toolsButton, 1);
        tools.Children.Add(toolsButton);
        bar.Child = tools;

        toolMenu.PlacementTarget = toolsButton;
        toolMenu.Placement = PlacementMode.Custom;
        toolMenu.CustomPopupPlacementCallback = (popup, target, offset) => new[] {
            new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height - 9), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 9), PopupPrimaryAxis.Horizontal)
        };
        toolMenu.FontFamily = toolsButton.FontFamily;
        toolMenu.Width = 268;
        toolMenu.DataContext = "DroidDeck " + Program.VersionLabel;
        toolMenu.Template = (ControlTemplate)XamlReader.Parse(@"
          <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ContextMenu'>
            <Border Background='#22252C' BorderBrush='#4B505B' BorderThickness='1' CornerRadius='13' Padding='5'>
              <DockPanel>
                <TextBlock Name='measurements' DockPanel.Dock='Top' Text='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'
                  ToolTip='FPS 为电脑端实际渲染帧率。ADB 延迟为电脑与手机的往返时间，不含视频编解码和显示耗时。'
                  Foreground='#BED4ED' FontSize='12' TextAlignment='Center' Margin='3,5,3,8'/>
                <Border DockPanel.Dock='Bottom' BorderBrush='#424650' BorderThickness='0,1,0,0'
                  Margin='10,3,10,0' Padding='0,7,0,3'>
                  <TextBlock Name='version' Text='{Binding}' Foreground='#B7C1D0' FontSize='12' TextAlignment='Center'/>
                </Border>
                <ItemsPresenter/>
              </DockPanel>
            </Border>
          </ControlTemplate>");
        videoItem = AddTool("画质与帧率", "M4,3H20Q22,3 22,5V16Q22,18 20,18H4Q2,18 2,16V5Q2,3 4,3Z M12,18V22 M7,22H17", EditVideo);
        recoveryItem = AddTool("恢复画面", "M21,4V10H15 M21,10A9,9 0 1 0 20,16", RecoverVideo);
        recoveryItem.StaysOpenOnClick = true;
        transferItem = AddTool("文件互传", "M3,7H21L16,2 M21,17H3L8,22", OpenTransfer);
        clipboardItem = AddTool("剪贴板同步", "M8,4H6Q4,4 4,6V20Q4,22 6,22H18Q20,22 20,20V6Q20,4 18,4H16 M8,2H16V6H8Z M8,11H16 M8,16H14", ToggleClipboard);
        clipboardItem.StaysOpenOnClick = true;
        typingItem = AddTool("键盘输入", "M3,5H21Q23,5 23,7V17Q23,19 21,19H3Q1,19 1,17V7Q1,5 3,5Z M5,9H6 M9,9H10 M13,9H14 M17,9H18 M5,12H6 M9,12H10 M13,12H14 M17,12H18 M8,15H16",
            delegate { UseDesktopIme(!DesktopIme); });
        typingItem.StaysOpenOnClick = true;
        toolMenu.Items.Add(new Separator { Margin = new Thickness(10, 3, 10, 3), Height = 1,
            Template = (ControlTemplate)XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Separator'><Border Background='#424650'/></ControlTemplate>") });
        gameItem = AddTool("游戏模式", "M7,5H17Q21,5 22,12L23,18Q22,23 16,17H8Q2,23 1,18L2,12Q3,5 7,5Z M5,11H10 M7.5,8.5V13.5 M16,12H16.5 M18.5,10H19",
            delegate { Toggle(!inGame); });
        editorItem = AddTool("游戏键位", "M3,4H21Q23,4 23,6V18Q23,20 21,20H3Q1,20 1,18V6Q1,4 3,4Z M5,9H6 M10,9H11 M15,9H16 M19,9H19.5 M7,15H17", OpenEditor);
        toolMenu.Opened += delegate { UpdateButtons(); };
        toolMenu.Closed += delegate { if (!closed) UpdateButtons(); };
        UpdateButtons();
    }

    void FitToolsLabel()
    {
        toolLabel.Visibility = toolsButton.ActualWidth >= (inGame ? 70 : 56) ? Visibility.Visible : Visibility.Collapsed;
    }

    static void SetDetail(MenuItem item, string text, string help, bool enabled)
    {
        ((TextBlock)item.Tag).Text = text;
        item.IsEnabled = enabled;
        item.ToolTip = help;
        ToolTipService.SetShowOnDisabled(item, true);
        AutomationProperties.SetHelpText(item, help);
    }

    void ShowRecoveryStatus(string text)
    {
        recoveryStatus = text;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        bool basic = touch == null, editing = editor != null;
        const string noTouch = "基础反控模式下，手机未开启多点触控通道。";
        const string finish = "请先保存或取消当前键位编辑。";
        toolLabel.Text = inGame ? "游戏中" : "工具";
        FitToolsLabel();
        toolsButton.Background = inGame ? View.Ink("#096BCD") :
            toolMenu.IsOpen ? View.Ink("#343944") : Brushes.Transparent;
        toolsButton.ToolTip = inGame ? "工具  ·  按 Esc 退出游戏模式" : "工具  ·  画面、文件互传、剪贴板同步、键盘输入、游戏与键位";
        AutomationProperties.SetName(toolsButton, inGame ? "工具，游戏模式已开启" : "工具");
        SetDetail(videoItem, videoSettings.Summary, editing ? finish : videoSettings.Details, !editing);
        bool hasStatus = !String.IsNullOrWhiteSpace(recoveryStatus);
        SetDetail(recoveryItem, hasStatus ? recoveryStatus : "卡顿时使用",
            editing ? finish : hasStatus ? recoveryStatus : "画面卡住或掉帧时，尝试恢复投屏画面。", !editing);
        SetDetail(transferItem, "发送与接收", "在电脑和手机之间传送文件", true);
        string scope = PhoneLink.IsMdnsId(Program.Target) ? "仅为这台手机记住选择。" : "仅本次连接有效。";
        SetDetail(clipboardItem, clipboardFailed ? "点击重试" : clipboardStarting ? "开启中…" : SyncClipboard ? "双向  ✓" : "已关闭",
            editing ? finish : (clipboardFailed ? "未能开启同步，点击重试。" : SyncClipboard ? "点击关闭。" : "点击开启。") +
            "电脑和手机自动同步新复制的文字，可能包含密码或验证码。" + scope, !editing);
        SetDetail(typingItem, basic ? "不可用" : inGame ? "游戏键位" : DesktopIme ? "电脑 · 用剪贴板" : "手机输入法",
            basic ? noTouch : editing ? finish : inGame ? "退出游戏模式后可切换输入方式。" :
            DesktopIme ? "电脑选词会覆盖手机剪贴板。点击改用手机输入法。" :
            "按键直达手机，打字不占用剪贴板。点击切换到电脑选词，会覆盖手机剪贴板。",
            !basic && !editing && !inGame);
        SetDetail(gameItem, basic ? "不可用" : inGame ? "已开启  ✓" : "已关闭",
            basic ? noTouch : editing ? finish : inGame ? "退出游戏模式 (Esc)" : "启用游戏键位", !basic && !editing);
        SetDetail(editorItem, basic ? "不可用" : GameProfiles.CurrentName,
            basic ? noTouch : "切换或调整键位  ·  " + GameProfiles.CurrentName, !basic);
    }

    void OpenTools()
    {
        if (closed || toolDialog != null) return;
        if (toolMenu.IsOpen) { toolMenu.IsOpen = false; return; }
        CancelInput();
        UpdateReadings();
        toolMenu.IsOpen = true;
    }

    void ShowTool(Window dialog)
    {
        CancelInput();
        toolDialog = dialog;
        try
        {
            dialog.Owner = this;
            dialog.ShowDialog();
        }
        finally { toolDialog = null; }
    }

    void OpenTransfer()
    {
        ShowTool(new TransferWindow(Program.Target));
        if (Playing) FocusGame();
    }

    void EditVideo()
    {
        if (editor != null) return;
        var dialog = new VideoWindow(videoSettings, true);
        ShowTool(dialog);
        if (closed || Failed) return;
        if (dialog.Saved == null) { if (Playing) FocusGame(); return; }
        WakePosition = viewerBounds.Capture(owner, maximizeOnActivate);
        RestartWith = dialog.Saved;
        Close();
    }
}
