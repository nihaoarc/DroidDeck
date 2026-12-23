using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

public sealed partial class ScreenLayer
{
    readonly WakeRefresh wake = new WakeRefresh();
    StreamStats stream;
    PhoneProbe probe;
    bool maximizeOnActivate;
    long nextStatus;
    internal WakeWindow WakePosition { get; private set; }

    readonly Grid readings = new Grid { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock fpsValue = Metric(), rttValue = Metric();
    readonly TextBlock fpsLabel = View.Label("FPS", 11, "#BFC7D5");
    readonly TextBlock rttLabel = View.Label("延迟 ms", 11, "#BFC7D5");
    bool compact;

    static TextBlock Metric()
    {
        return new TextBlock { Text = "—", FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold, Foreground = View.Ink("#F0F5FF"),
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    void AddReadings(Grid tools)
    {
        readings.ColumnDefinitions.Add(new ColumnDefinition());
        readings.ColumnDefinitions.Add(new ColumnDefinition());
        readings.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        readings.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        fpsLabel.HorizontalAlignment = rttLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(fpsLabel, 1);
        Grid.SetRow(rttLabel, 1);
        Grid.SetColumn(rttLabel, 1);
        readings.Children.Add(fpsValue);
        readings.Children.Add(fpsLabel);
        readings.Children.Add(rttValue);
        readings.Children.Add(rttLabel);
        Grid.SetColumn(readings, 1);
        tools.Children.Add(readings);
        const string help = "电脑端实际渲染帧率，静止画面可能为 0。延迟为电脑与手机之间的 ADB 往返时间，不含编解码和显示耗时。";
        readings.Background = Brushes.Transparent;
        readings.ToolTip = help;
        AutomationProperties.SetHelpText(readings, help);
        tools.SizeChanged += delegate { FitReadings(tools.ActualWidth); };
        FitReadings(0);
    }

    void FitReadings(double width)
    {
        readings.Visibility = width >= 231 ? Visibility.Visible : Visibility.Collapsed;
        compact = width < 334;
        readings.Width = compact ? 72 : 112;
        fpsValue.FontSize = rttValue.FontSize = compact ? 12 : 15;
        fpsLabel.Visibility = rttLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(rttValue, compact ? 0 : 1);
        Grid.SetRow(rttValue, compact ? 1 : 0);
        Grid.SetColumnSpan(fpsValue, compact ? 2 : 1);
        Grid.SetColumnSpan(rttValue, compact ? 2 : 1);
        UpdateReadings();
    }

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
        fpsValue.Text = rate + (compact ? " FPS" : "");
        rttValue.Text = delay + (compact ? " ms" : "");
        string summary = "实测 " + rate + " FPS     ·     ADB 延迟 " + delay + " ms";
        toolMenu.Tag = summary;
        AutomationProperties.SetName(readings, summary);
    }

    internal void Monitor(StreamStats stats, PhoneProbe phone, bool maximized)
    {
        stream = stats;
        probe = phone;
        maximizeOnActivate = maximized;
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
        UpdateReadings();
        if (!wake.Pending || !wake.Take(CanRestart() && cw >= 10 && ch >= 10 &&
            Native.IsWindowVisible(owner) && !Native.IsIconic(owner))) return false;
        WakePosition = new WakeWindow(x0, y0, cw, ch, maximizeOnActivate || WakeWindow.IsZoomed(owner));
        RestartWith = videoSettings;
        Close();
        return true;
    }
}
