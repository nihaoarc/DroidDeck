using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

internal sealed class VideoWindow : Window
{
    private static readonly ControlTemplate Segment = (ControlTemplate)XamlReader.Parse(@"
        <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                         xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RadioButton'>
          <Border x:Name='tile' Background='Transparent' BorderBrush='Transparent' BorderThickness='2' CornerRadius='7'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
              <Path x:Name='check' Visibility='Collapsed' Data='M1,5 L4,8 L10,1' Stroke='#FFFFFF'
                    StrokeThickness='1.8' StrokeLineJoin='Round' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <ContentPresenter VerticalAlignment='Center'/>
            </StackPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='tile' Property='Background' Value='#373A43'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='tile' Property='Background' Value='#4D586A'/>
              <Setter TargetName='check' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='tile' Property='Background' Value='#384964'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='tile' Property='BorderBrush' Value='#9CCFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>");

    private readonly RadioButton[] quality = new RadioButton[VideoSettings.QualityCount];
    private readonly RadioButton[] rates = new RadioButton[VideoSettings.FrameRates.Length];
    private readonly TextBlock details = View.Label("", 13, "#CCD4E1");
    private readonly TextBlock error = View.Label("", 13, "#FFC097");
    private readonly Button save, reset;
    private readonly VideoSettings initial;
    private VideoSettings draft;
    internal VideoSettings Saved { get; private set; }

    internal VideoWindow(VideoSettings current, bool mirroring)
    {
        initial = current;
        Title = "DroidDeck · 画面设置";
        Width = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Background = View.Ink("#18191E");
        Foreground = Brushes.White;

        var body = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
        Content = new ScrollViewer {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body
        };
        var header = new DockPanel();
        header.Children.Add(View.Label("画质", 16, "#FFFFFF", true));
        details.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(details);
        body.Children.Add(header);
        for (int i = 0; i < quality.Length; ++i)
        {
            var preset = new VideoSettings(i, current.Fps);
            quality[i] = Option("画质", preset.QualityName, preset.Details);
        }
        body.Children.Add(Choices(quality));

        var cap = View.Label("帧率上限", 16, "#FFFFFF", true);
        cap.Margin = new Thickness(0, 20, 0, 0);
        body.Children.Add(cap);
        for (int i = 0; i < rates.Length; ++i)
        {
            int fps = VideoSettings.FrameRates[i];
            rates[i] = Option("帧率上限", fps + " FPS", "每秒最多 " + fps + " 帧");
        }
        body.Children.Add(Choices(rates));
        var note = View.Label("实际帧率受手机性能和网络状况影响。", 13, "#C2CBD8");
        note.Margin = new Thickness(0, 8, 0, 0);
        note.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(note);
        if (mirroring)
        {
            var warning = View.Label("保存后会重启投屏，画面会短暂中断。", 13, "#A9D5FF");
            warning.Margin = new Thickness(0, 6, 0, 0);
            warning.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(warning);
        }
        error.Margin = new Thickness(0, 10, 0, 0);
        error.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(error);

        var footer = new DockPanel { Margin = new Thickness(0, 22, 0, 0) };
        reset = View.ActionButton("恢复默认", delegate { Select(VideoSettings.Default); });
        reset.ToolTip = VideoSettings.Default.Summary;
        reset.Width = 88;
        footer.Children.Add(reset);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = View.ActionButton("取消", Close);
        cancel.IsCancel = true;
        cancel.Width = 76;
        actions.Children.Add(cancel);
        save = View.ActionButton(mirroring ? "保存并重启投屏" : "保存", Commit, true);
        save.IsDefault = true;
        save.Width = mirroring ? 132 : 76;
        save.Margin = new Thickness(10, 0, 0, 0);
        actions.Children.Add(save);
        footer.Children.Add(actions);
        body.Children.Add(footer);

        Select(current);
        Loaded += delegate { quality[current.QualityIndex].Focus(); };
    }

    private RadioButton Option(string group, string label, string tip)
    {
        var option = new RadioButton {
            Content = label, ToolTip = tip, Template = Segment, Height = 38,
            Foreground = Brushes.White, FontSize = 14, Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(option, group + " " + label);
        AutomationProperties.SetHelpText(option, tip);
        option.Checked += delegate { Refresh(); };
        return option;
    }

    private static Border Choices(RadioButton[] buttons)
    {
        // Siblings in the same panel form a native WPF radio group.
        var row = new UniformGrid { Rows = 1 };
        foreach (var button in buttons) row.Children.Add(button);
        KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Once);
        row.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            int delta = e.Key == Key.Left || e.Key == Key.Up ? -1 :
                        e.Key == Key.Right || e.Key == Key.Down ? 1 : 0;
            if (delta == 0) return;
            int index = Array.FindIndex(buttons, b => b.IsKeyboardFocused);
            if (index < 0) return;
            var next = buttons[(index + delta + buttons.Length) % buttons.Length];
            next.IsChecked = true;
            next.Focus();
            e.Handled = true;
        };
        return new Border {
            Child = row, Background = View.Ink("#282B32"), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3), Margin = new Thickness(0, 9, 0, 0)
        };
    }

    private void Select(VideoSettings value)
    {
        quality[value.QualityIndex].IsChecked = true;
        rates[Array.IndexOf(VideoSettings.FrameRates, value.Fps)].IsChecked = true;
    }

    private void Refresh()
    {
        int q = Array.FindIndex(quality, b => b.IsChecked == true);
        int r = Array.FindIndex(rates, b => b.IsChecked == true);
        if (q < 0 || r < 0) return;
        draft = new VideoSettings(q, VideoSettings.FrameRates[r]);
        details.Text = draft.Details;
        error.Visibility = Visibility.Collapsed;
        save.IsEnabled = draft.QualityIndex != initial.QualityIndex || draft.Fps != initial.Fps;
        var defaults = VideoSettings.Default;
        reset.IsEnabled = draft.QualityIndex != defaults.QualityIndex || draft.Fps != defaults.Fps;
    }

    private void Commit()
    {
        if (!save.IsEnabled) return;
        try { draft.Save(Program.Root); }
        catch (InvalidOperationException ex)
        {
            error.Text = ex.Message;
            error.Visibility = Visibility.Visible;
            error.BringIntoView();
            return;
        }
        Saved = draft;
        Close();
    }
}
