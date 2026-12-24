using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

internal sealed partial class TransferWindow : Window, Forms.IWin32Window
{
    const string Downloads = PhoneFiles.Root + "/Download";
    readonly PhoneFiles phone;
    readonly ListBox list = new ListBox { SelectionMode = SelectionMode.Extended };
    readonly TextBlock location = View.Label(Downloads, 13, "#E2E8F2");
    readonly TextBlock status = View.Label("", 13, "#A9D3FF");
    readonly TextBlock empty = View.Label("", 14, "#BBC5D3");
    readonly ProgressBar progress = new ProgressBar { Height = 4, Visibility = Visibility.Hidden };
    readonly Button send, up, refresh, receive, cancel;
    string folder = Downloads, localFolder;
    CancellationTokenSource operation;
    bool closed;

    IntPtr Forms.IWin32Window.Handle { get { return new WindowInteropHelper(this).Handle; } }

    internal TransferWindow(string serial) : this(new PhoneFiles(serial)) { }

    TransferWindow(PhoneFiles backend)
    {
        phone = backend;
        Title = "DroidDeck · 文件互传";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 600; Height = Math.Min(610, SystemParameters.WorkArea.Height - 12);
        MinWidth = 470; MinHeight = Math.Min(380, Height);
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Background = View.Ink("#18191E");
        UseLayoutRounding = true;

        var body = new DockPanel { Background = Background, LastChildFill = true };
        Content = body;
        var top = new StackPanel { Margin = new Thickness(22, 18, 22, 10) };
        DockPanel.SetDock(top, Dock.Top); body.Children.Add(top);
        var header = new DockPanel();
        send = View.ActionButton("选择文件发送…", Send, true);
        send.Width = 124; send.Height = 38;
        DockPanel.SetDock(send, Dock.Right); header.Children.Add(send);
        var target = new StackPanel();
        target.Children.Add(View.Label("发送到手机", 17, "#FFFFFF", true));
        var inbox = View.Label(DisplayPath(PhoneFiles.Inbox), 13, "#BCC5D4");
        inbox.ToolTip = PhoneFiles.Inbox;
        inbox.Margin = new Thickness(0, 4, 0, 0);
        target.Children.Add(inbox); header.Children.Add(target); top.Children.Add(header);
        top.Children.Add(new Border { Height = 1, Background = View.Ink("#393C45"), Margin = new Thickness(0, 16, 0, 14) });
        var caption = new DockPanel();
        caption.Children.Add(View.Label("从手机接收", 17, "#FFFFFF", true));
        var help = View.Label("双击打开文件夹，按住 Ctrl 或 Shift 多选", 12, "#BCC5D4");
        help.HorizontalAlignment = HorizontalAlignment.Right;
        caption.Children.Add(help); top.Children.Add(caption);
        var navigation = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        up = View.ActionButton("上一级", GoUp); up.Width = 68;
        refresh = View.ActionButton("刷新", delegate { Browse(folder); }); refresh.Width = 60;
        DockPanel.SetDock(refresh, Dock.Right);
        navigation.Children.Add(up); navigation.Children.Add(refresh);
        location.Margin = new Thickness(12, 0, 12, 0);
        location.TextTrimming = TextTrimming.CharacterEllipsis;
        navigation.Children.Add(location); top.Children.Add(navigation);

        var footer = new StackPanel { Margin = new Thickness(22, 8, 22, 16) };
        DockPanel.SetDock(footer, Dock.Bottom); body.Children.Add(footer);
        AutomationProperties.SetName(progress, "文件传输进度");
        progress.Foreground = View.Ink("#73B4FF");
        footer.Children.Add(progress);
        var actions = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        receive = View.ActionButton("接收到电脑…", Receive, true);
        cancel = View.ActionButton("取消", Cancel);
        foreach (var button in new[] { receive, cancel })
        {
            button.Width = 136; button.Height = 38;
            DockPanel.SetDock(button, Dock.Right); actions.Children.Add(button);
        }
        status.TextWrapping = TextWrapping.Wrap; status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.LineHeight = 19; status.MaxHeight = 57; status.Margin = new Thickness(0, 0, 12, 0);
        actions.Children.Add(status); footer.Children.Add(actions);
        SetupList();
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.IsHitTestVisible = false;
        var browser = new Grid { Margin = new Thickness(22, 0, 22, 0) };
        browser.Children.Add(list); browser.Children.Add(empty); body.Children.Add(browser);
        Loaded += delegate { Browse(Downloads); };
        Closed += delegate { closed = true; Cancel(); };
        PreviewKeyDown += Keys;
        Message("同名文件会自动改名，保留两份。");
        UpdateActions();
    }

    // Bind lightweight rows so large directories can use WPF's virtualizing list.
    sealed class Row
    {
        internal PhoneFiles.Entry Item;
        public string Name { get { return Item.Name; } }
        public string Drawing { get { return Item.IsDirectory ?
            "M2,6 L2,18 Q2,20 4,20 L20,20 Q22,20 22,18 L22,8 Q22,6 20,6 H11 L9,4 H4 Q2,4 2,6 Z M2,9 H22" :
            "M5,4 Q5,2 7,2 H14 L19,7 V20 Q19,22 17,22 H7 Q5,22 5,20 Z M14,2 V7 H19 M9,12 H15 M9,16 H14";
        } }
        public string Detail
        {
            get
            {
                if (Item.IsDirectory) return "文件夹";
                long n = Item.Size;
                if (n < 1024) return n + " B";
                if (n < 1048576) return (n / 1024.0).ToString("0.#") + " KB";
                if (n < 1073741824) return (n / 1048576.0).ToString("0.#") + " MB";
                return (n / 1073741824.0).ToString("0.##") + " GB";
            }
        }
    }

    void SetupList()
    {
        list.Background = View.Ink("#22242B"); list.BorderBrush = View.Ink("#434750");
        list.Foreground = Brushes.White; list.FontSize = 13;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "手机文件");
        AutomationProperties.SetHelpText(list, "回车打开文件夹，Alt 加上箭头返回上一级，按 Ctrl 或 Shift 多选文件。");
        list.ItemContainerStyle = (Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
            <Setter Property='AutomationProperties.Name' Value='{Binding Name}'/>
            <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
                <Border x:Name='row' CornerRadius='5' Background='Transparent' Margin='2,1' BorderThickness='1' Padding='10,7'>
                    <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='row' Property='Background' Value='#333844'/></Trigger>
                    <Trigger Property='IsSelected' Value='True'><Setter TargetName='row' Property='Background' Value='#174F8D'/></Trigger>
                    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='row' Property='BorderBrush' Value='#98CAFF'/></Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter></Style>");
        list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
            <DockPanel ToolTip='{Binding Name}'>
                <Path Data='{Binding Drawing}' Stroke='#A9D3FF' StrokeThickness='1.5' StrokeLineJoin='Round'
                      Stretch='Uniform' VerticalAlignment='Center' Width='17' Height='17' Margin='0,0,10,0'/>
                <TextBlock DockPanel.Dock='Right' Text='{Binding Detail}' Foreground='#CCD6E4' Margin='12,0,0,0'/>
                <TextBlock Text='{Binding Name}' TextTrimming='CharacterEllipsis'/>
            </DockPanel></DataTemplate>");
        list.SelectionChanged += delegate { UpdateActions(); };
        list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var container = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (container != null) Open((Row)container.Content);
        };
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { if (operation == null) Close(); else Cancel(); }
        else if (e.Key == Key.F5 && refresh.IsEnabled) Browse(folder);
        else if (e.SystemKey == Key.Up && up.IsEnabled) GoUp();
        else if (e.Key == Key.Enter && list.IsKeyboardFocusWithin && list.SelectedItems.Count == 1)
            Open((Row)list.SelectedItem);
        else return;
        e.Handled = true;
    }

    void Open(Row row) { if (row.Item.IsDirectory) Browse(folder + "/" + row.Name); }
    void GoUp() { if (folder != PhoneFiles.Root) Browse(folder.Substring(0, folder.LastIndexOf('/'))); }

    IEnumerable<Row> Selected { get { return list.SelectedItems.Cast<Row>().Where(r => !r.Item.IsDirectory); } }

    void UpdateActions()
    {
        bool busy = operation != null;
        send.IsEnabled = refresh.IsEnabled = list.IsEnabled = !busy;
        up.IsEnabled = !busy && folder != PhoneFiles.Root;
        cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        cancel.IsEnabled = busy && !operation.IsCancellationRequested;
        receive.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        var count = Selected.Count();
        receive.IsEnabled = !busy && count > 0;
        var title = count > 0 ? "接收 " + count + " 个文件…" : "接收到电脑…";
        receive.Content = title;
        AutomationProperties.SetName(receive, title);
        progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
    }

    void Message(string text, bool error = false)
    {
        status.Foreground = View.Ink(error ? "#FFBBA0" : "#A9D3FF");
        status.Text = text; status.ToolTip = text;
    }

    CancellationToken Begin(int count)
    {
        operation = new CancellationTokenSource();
        progress.IsIndeterminate = count <= 1;
        progress.Value = 0; progress.Maximum = Math.Max(1, count);
        UpdateActions();
        return operation.Token;
    }

    void End()
    {
        operation.Dispose(); operation = null;
        if (!closed) { progress.IsIndeterminate = false; UpdateActions(); }
    }

    void Cancel()
    {
        if (operation == null) return;
        operation.Cancel();
        if (!closed) { cancel.IsEnabled = false; Message("正在取消…"); }
    }

    static string DisplayPath(string path)
    {
        return "手机存储" + path.Substring(PhoneFiles.Root.Length).Replace("/", "  ›  ");
    }

    void ShowFolder(string path, List<PhoneFiles.Entry> entries)
    {
        folder = path;
        location.Text = DisplayPath(folder); location.ToolTip = folder;
        list.ItemsSource = entries.Select(item => new Row { Item = item }).ToList();
        empty.Text = entries.Count == 0 ? "此文件夹为空" : "";
        UpdateActions();
    }

    async void Browse(string path, bool keepResult = false)
    {
        if (closed || operation != null) return;
        var token = Begin(0);
        if (!keepResult) Message("正在读取手机文件…");
        try
        {
            var entries = await Task.Run(() => phone.List(path, token), token);
            token.ThrowIfCancellationRequested();
            ShowFolder(path, entries);
            if (!keepResult) Message("同名文件会自动改名，保留两份。");
        }
        catch (OperationCanceledException) { if (!closed) Message("已取消读取。"); }
        catch (Exception ex) { if (!closed) Message(keepResult ? "文件已发送，手机目录未能刷新。" :
            "无法打开 " + DisplayPath(path) + "。 " + ex.Message, true); }
        finally { End(); }
    }

    void Send()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择要发送到手机的文件", Multiselect = true };
        if (dialog.ShowDialog(this) != true || closed) return;
        string[] paths = dialog.FileNames;
        Copy(paths.Select(Path.GetFileName).ToArray(), PhoneFiles.Inbox, (i, token) => phone.Send(paths[i], token));
    }

    void Receive()
    {
        var files = Selected.ToArray();
        if (files.Length == 0) return;
        using (var dialog = new Forms.FolderBrowserDialog { Description = "选择电脑上的保存位置。同名文件会自动改名。", ShowNewFolderButton = true })
        {
            dialog.SelectedPath = localFolder ?? new[] { @"E:\Downloads", @"D:\Downloads",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }.FirstOrDefault(Directory.Exists) ?? "";
            if (dialog.ShowDialog(this) != Forms.DialogResult.OK || closed) return;
            localFolder = dialog.SelectedPath;
        }
        string source = folder;
        Copy(files.Select(r => r.Name).ToArray(), localFolder, (i, token) => phone.Receive(source, files[i].Item, localFolder, token));
    }

    async void Copy(string[] names, string destination, Func<int, CancellationToken, string> transfer)
    {
        if (closed || operation != null) return;
        var token = Begin(names.Length);
        var completed = new List<string>();
        string current = "";
        try
        {
            for (int i = 0; i < names.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                current = names[i];
                Message("正在传输 " + (i + 1) + " / " + names.Length + "   " + current);
                string path = await Task.Run(() => transfer(i, token), token);
                completed.Add(path);
                if (closed) return;
                progress.Value = completed.Count;
            }
            Message("已传输 " + completed.Count + " 个文件\n" + (completed.Count == 1 ? completed[0] : destination));
            status.ToolTip = String.Join("\n", completed);
        }
        catch (OperationCanceledException ex)
        {
            string warning = PhoneFiles.PartialWarning(ex);
            if (!closed) Message("已取消，已完成 " + completed.Count + " / " + names.Length + "。" +
                (warning.Length == 0 ? "\n" + destination : warning), warning.Length > 0);
        }
        catch (Exception ex)
        {
            if (!closed) Message("传输停止，已完成 " + completed.Count + " / " + names.Length + "。 " +
                ex.Message + PhoneFiles.PartialWarning(ex) + "\n" + current, true);
        }
        finally { End(); }
        if (completed.Count == names.Length && destination == PhoneFiles.Inbox &&
            (folder == Downloads || folder == PhoneFiles.Inbox)) Browse(folder, true);
    }
}
