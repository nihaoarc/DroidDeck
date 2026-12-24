using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

public sealed class ConnectWindow : Window
{
    public const string WindowTitle = "DroidDeck · 连接手机";
    public string Serial { get; private set; }
    public bool AutoRetried { get; private set; }
    private enum Page { Nearby, Scan, Pair, Connect }
    private Page page;
    private readonly DispatcherTimer timer = new DispatcherTimer();
    private readonly StackPanel body = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
    private readonly StackPanel devices = new StackPanel();
    private readonly TextBlock status = Text("", 13, "#98CAFF", 12);
    private readonly TextBox address = new TextBox { MaxLength = 32 };
    private readonly PasswordBox pin = new PasswordBox { MaxLength = 6 };
    private readonly Image code = new Image { Width = 210, Height = 210, Stretch = Stretch.Uniform };
    private readonly string reason, retrySerial;
    private string instance, secret, pairedEndpoint, lastList;
    private int revision;
    private DateTime expires;
    private bool working, closed, selectExplicitly;

    private bool WaitingForOriginal { get { return retrySerial != null && !selectExplicitly; } }

    public ConnectWindow(string message) : this(message, null) { }

    public ConnectWindow(string message, string retrySerial)
    {
        reason = message;
        if (PhoneLink.IsMdnsId(retrySerial)) this.retrySerial = retrySerial.TrimEnd('.');
        else selectExplicitly = retrySerial != null || !String.IsNullOrWhiteSpace(reason);
        Title = WindowTitle;
        Width = 410;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        Background = View.Ink("#18191E");
        FontFamily = new FontFamily("Microsoft YaHei UI");
        UseLayoutRounding = true;
        Content = new ScrollViewer {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body
        };
        RenderOptions.SetBitmapScalingMode(code, BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(code, "无线调试配对二维码");
        SetupInput(address, "IP 地址和端口");
        SetupInput(pin, "六位配对码");
        address.CaretBrush = pin.CaretBrush = Brushes.White;
        timer.Interval = TimeSpan.FromSeconds(1.8);
        timer.Tick += delegate { Search(); };
        Loaded += delegate { timer.Start(); Search(); };
        Closed += delegate { closed = true; timer.Stop(); ClearSecret(); };
        PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.Key != Key.Escape || !body.IsEnabled) return;
            e.Handled = true;
            if (page == Page.Nearby) Close(); else ShowPage(Page.Nearby);
        };
        ShowPage(Page.Nearby);
    }

    private static TextBlock Text(string value, double size, string color, double gap)
    {
        var label = View.Label(value, size, color, size >= 18);
        label.TextWrapping = TextWrapping.Wrap;
        label.LineHeight = Math.Ceiling(size * 1.55);
        label.Margin = new Thickness(0, gap, 0, 0);
        return label;
    }

    private static void SetupInput(Control field, string label)
    {
        field.Height = 38;
        field.Padding = new Thickness(9, 0, 9, 0);
        field.Margin = new Thickness(0, 5, 0, 0);
        field.VerticalContentAlignment = VerticalAlignment.Center;
        field.Background = View.Ink("#30343D");
        field.Foreground = Brushes.White;
        field.BorderBrush = View.Ink("#616775");
        field.FontSize = 15;
        InputMethod.SetIsInputMethodEnabled(field, false);
        AutomationProperties.SetName(field, label);
    }

    private void Buttons(params Button[] actions)
    {
        var row = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 18, -4, 0) };
        foreach (Button button in actions)
        {
            button.Margin = new Thickness(4, 0, 4, 0);
            button.Height = 38;
            row.Children.Add(button);
        }
        body.Children.Add(row);
    }

    private void ClearSecret()
    {
        instance = null;
        secret = null;
        code.Source = null;
        pin.Clear();
    }

    private Button Back() { return View.ActionButton("返回", delegate { ShowPage(Page.Nearby); }); }

    private Button VideoOptions()
    {
        var settings = VideoSettings.Load(Program.Root);
        var summary = View.Label(settings.Summary, 13, "#BCD7F9");
        var button = View.ActionButton("画质与帧率", delegate {
            // Do not let an in-flight discovery close the owner behind the dialog.
            revision++;
            timer.Stop();
            try
            {
                var dialog = new VideoWindow(settings, false) { Owner = this };
                dialog.ShowDialog();
                if (dialog.Saved != null)
                {
                    settings = dialog.Saved;
                    summary.Text = settings.Summary;
                }
            }
            finally { if (!closed && IsLoaded) { timer.Start(); Search(); } }
        });
        button.Margin = new Thickness(0, 14, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(View.Label("画质与帧率", 13, "#FFFFFF", true));
        summary.Margin = new Thickness(13, 0, 9, 0);
        row.Children.Add(summary);
        row.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M1,1 L5,5 L1,9"),
            Stroke = summary.Foreground, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center });
        button.Content = row;
        button.SetBinding(AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding("Text") { Source = summary });
        return button;
    }

    private void ShowPage(Page next, string endpoint = null)
    {
        revision++;
        page = next;
        if (next != Page.Nearby) selectExplicitly = true;
        pairedEndpoint = endpoint;
        ClearSecret();
        body.Children.Clear();
        devices.Children.Clear();
        lastList = null;
        status.Text = "";
        string title = next == Page.Nearby ? "连接安卓手机" : next == Page.Scan ? "扫码配对" :
            next == Page.Pair ? "使用配对码" : "手动连接";
        var heading = new DockPanel();
        var version = View.Label(Program.VersionLabel, 13, "#B7C1D0");
        version.Name = "version";
        AutomationProperties.SetName(version, "DroidDeck 版本 " + Program.VersionLabel);
        DockPanel.SetDock(version, Dock.Right);
        heading.Children.Add(version);
        heading.Children.Add(Text(title, 22, "#FFFFFF", 0));
        body.Children.Add(heading);
        if (page == Page.Nearby)
        {
            if (!String.IsNullOrWhiteSpace(reason)) body.Children.Add(Text(reason, 13, "#FFC097", 6));
            body.Children.Add(Text("手机和电脑接入同一局域网，在手机「开发者选项」里打开「无线调试」。", 14, "#D4DBE6", 9));
            body.Children.Add(VideoOptions());
            status.Text = WaitingForOriginal ? "正在查找原手机，找到后会自动重连一次。" : "正在查找已授权的手机…";
            body.Children.Add(status);
            body.Children.Add(devices);
            Buttons(View.ActionButton("手动连接", delegate { ShowPage(Page.Connect); }),
                View.ActionButton("使用配对码", delegate { ShowPage(Page.Pair); }),
                View.ActionButton("扫码配对", delegate { ShowPage(Page.Scan); }, true));
            if (IsLoaded) Search();
        }
        else if (page == Page.Scan)
        {
            body.Children.Add(Text("在手机「无线调试」里点「使用二维码配对设备」，扫码授权本机控制手机。", 14, "#D4DBE6", 9));
            body.Children.Add(code);
            code.Margin = new Thickness(0, 16, 0, 0);
            body.Children.Add(status);
            Buttons(Back(), View.ActionButton("刷新二维码", Generate, true));
            Generate();
        }
        else
        {
            bool pairing = page == Page.Pair;
            string prompt = pairing
                ? "在手机「无线调试」里点「使用配对码配对设备」，输入弹窗中的地址和配对码，授权本机控制手机。"
                : "输入手机「无线调试」主页上的 IP 地址和端口。连接端口与配对弹窗中的端口不同。";
            body.Children.Add(Text(prompt, 14, "#D4DBE6", 9));
            body.Children.Add(Text("IP 地址和端口  ·  用英文冒号分隔", 13, "#C6CEDB", 14));
            address.Text = endpoint == null ? "" : endpoint.Split(':')[0] + ":";
            body.Children.Add(address);
            if (pairing)
            {
                body.Children.Add(Text("六位配对码", 13, "#C6CEDB", 12));
                body.Children.Add(pin);
            }
            if (endpoint != null) status.Text = "配对成功。正在连接，也可以手动填写连接端口。";
            body.Children.Add(status);
            var submit = View.ActionButton(pairing ? "配对" : "连接", Submit, true);
            submit.IsDefault = true;
            Buttons(Back(), submit);
            address.Focus();
            address.CaretIndex = address.Text.Length;
        }
        if (IsLoaded)
        {
            UpdateLayout();
            var area = SystemParameters.WorkArea;
            if (Top + ActualHeight > area.Bottom && Top >= area.Top && Top < area.Bottom)
                Top = Math.Max(area.Top, area.Bottom - ActualHeight - 12);
        }
    }

    private static string RandomString(int length)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var value = new char[length];
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create())
        {
            int at = 0;
            while (at < length)
            {
                rng.GetBytes(bytes);
                foreach (byte b in bytes)
                {
                    if (b >= 248) continue;
                    value[at++] = chars[b % chars.Length];
                    if (at == length) break;
                }
            }
        }
        return new string(value);
    }
    internal static BitmapImage MakeCode(string payload)
    {
        using (var data = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M))
        using (var png = new PngByteQRCode(data))
        using (var stream = new MemoryStream(png.GetGraphic(8)))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
    }
    private void Generate()
    {
        revision++;
        ClearSecret();
        try
        {
            instance = "studio-" + RandomString(10);
            secret = RandomString(16);
            code.Source = MakeCode("WIFI:T:ADB;S:" + instance + ";P:" + secret + ";;");
            expires = DateTime.UtcNow.AddMinutes(3);
            status.Text = "等待扫码，二维码 3 分钟内有效。";
        }
        catch
        {
            ClearSecret();
            status.Text = "无法生成二维码，请返回后选择「使用配对码」。";
        }
    }

    private void Accept(string serial)
    {
        if (closed || String.IsNullOrEmpty(serial)) return;
        Serial = serial;
        DialogResult = true;
    }

    // Once a choice is needed, a later scan with fewer devices must not
    // silently act on the user's behalf. Switching to manual pairing also
    // disables automatic selection for the rest of this dialog.
    internal string TryAutoSelect(List<PhoneLink.Device> list)
    {
        if (list.Count > 1) selectExplicitly = true;
        if (closed || page != Page.Nearby || selectExplicitly || list.Count != 1) return null;
        string id = list[0].Serial;
        if (retrySerial != null && !String.Equals(retrySerial, id.TrimEnd('.'), StringComparison.Ordinal))
            return null;
        AutoRetried = retrySerial != null;
        selectExplicitly = true;
        return id;
    }

    private void Present(List<PhoneLink.Device> list)
    {
        string selection = TryAutoSelect(list);
        if (selection != null) { Accept(selection); return; }
        string identity = String.Join("\n", list.ConvertAll(d => d.Serial));
        if (identity == lastList) return;
        lastList = identity;
        devices.Children.Clear();
        if (WaitingForOriginal)
            status.Text = list.Count == 0 ? "原手机上线后会自动重连一次。也可以手动连接。" :
                "未识别到原手机。要连接下方设备，请手动选择。";
        else if (list.Count > 0) status.Text = "选择要控制的手机";
        else status.Text = String.IsNullOrWhiteSpace(reason) ? "还没找到手机。首次使用请选择配对方式。" :
            "等待手机上线后选择设备，或点「手动连接」。";
        foreach (var device in list)
        {
            var item = device;
            var button = View.ActionButton(item.Label, delegate { Accept(item.Serial); });
            button.Content = new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis };
            button.ToolTip = item.Label;
            button.Padding = new Thickness(10, 0, 10, 0);
            button.Margin = new Thickness(0, 8, 0, 0);
            devices.Children.Add(button);
        }
    }

    private async void Submit()
    {
        string endpoint = address.Text.Trim();
        bool pairing = page == Page.Pair;
        if (!PhoneLink.IsEndpoint(endpoint))
        {
            status.Text = "请输入有效的 IPv4 地址和端口，例如 192.0.2.1:37001。";
            address.Focus();
            return;
        }
        string password = pin.Password;
        if (pairing && !Regex.IsMatch(password, @"\A[0-9]{6}\z"))
        {
            status.Text = "请输入六位数字配对码。";
            pin.Focus();
            return;
        }
        revision++;
        pairedEndpoint = null;
        body.IsEnabled = false;
        status.Text = pairing ? "正在配对…" : "正在连接…";
        pin.Clear();
        try
        {
            if (pairing)
            {
                bool ok = await Task.Run(() => PhoneLink.Pair(endpoint, password));
                if (closed) return;
                if (ok) ShowPage(Page.Connect, endpoint);
                else status.Text = "配对失败，请核对配对弹窗里的地址和六位配对码。";
            }
            else
            {
                var serial = await Task.Run(() => PhoneLink.Connect(endpoint));
                if (closed) return;
                if (serial != null) Accept(serial);
                else status.Text = "连接失败，请核对主页上的连接端口，确认已配对且网络互通。";
            }
        }
        catch { if (!closed) status.Text = "无法连接，请检查无线调试是否已打开。"; }
        finally { if (!closed) body.IsEnabled = true; }
    }

    private async void Search()
    {
        if (closed || working || !body.IsEnabled || page == Page.Pair ||
            (page == Page.Connect && pairedEndpoint == null)) return;
        int version = revision;
        working = true;
        try
        {
            if (page == Page.Nearby)
            {
                var list = await Task.Run(() => PhoneLink.Online());
                if (!closed && version == revision) Present(list);
            }
            else if (page == Page.Connect)
            {
                string paired = pairedEndpoint;
                string serial = await Task.Run(() => PhoneLink.FindPaired(paired));
                if (!closed && version == revision) Accept(serial);
            }
            else if (page == Page.Scan && secret != null)
            {
                string services = await Task.Run(() => PhoneLink.Adb("mdns services"));
                if (closed || version != revision) return;
                if (DateTime.UtcNow >= expires)
                {
                    ClearSecret();
                    status.Text = "二维码已过期，请刷新。";
                    return;
                }
                string endpoint = PhoneLink.PairAddress(services, instance);
                if (endpoint == null) return;
                string password = secret;
                ClearSecret();
                body.IsEnabled = false;
                status.Text = "正在配对…";
                bool ok = await Task.Run(() => PhoneLink.Pair(endpoint, password));
                if (closed) return;
                if (ok) ShowPage(Page.Connect, endpoint);
                else status.Text = "配对失败，请刷新二维码或返回后使用配对码。";
            }
        }
        catch { if (!closed && version == revision) status.Text = "请确认无线调试已打开。"; }
        finally
        {
            working = false;
            if (!closed && (page == Page.Scan || page == Page.Connect && pairedEndpoint != null))
                body.IsEnabled = true;
        }
    }
}
