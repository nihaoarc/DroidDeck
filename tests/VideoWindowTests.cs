using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class VideoWindowTests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("Video window: " + name);
    }

    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var element = root as T;
        if (element != null)
        {
            var text = element as TextBlock;
            if (text != null && text.Text == name) return element;
            var control = element as ContentControl;
            if (control != null && Object.Equals(control.Content, name)) return element;
        }
        foreach (object item in LogicalTreeHelper.GetChildren(root))
        {
            var child = item as DependencyObject;
            if (child == null) continue;
            var match = Find<T>(child, name);
            if (match != null) return match;
        }
        return null;
    }

    private static void Click(VideoWindow window, string name)
    {
        var button = Find<Button>(window, name);
        Check(button != null && button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Render(VideoWindow window, string path)
    {
        var content = (FrameworkElement)window.Content;
        int width = (int)window.Width - 14;
        content.Measure(new Size(width, Double.PositiveInfinity));
        int height = (int)Math.Ceiling(content.DesiredSize.Height);
        Check(height > 200 && height < 540, "settings fit a compact work area");
        var bounds = new Rect(0, 0, width, height);
        content.Arrange(bounds);
        content.UpdateLayout();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, bounds);
            dc.DrawRectangle(new VisualBrush(content) {
                AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds
            }, null, bounds);
        }
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using (var file = File.Create(path)) encoder.Save(file);
    }

    internal static void Run()
    {
        // DeckTests provides a fresh root. Never show a window or start a phone session.
        string root = Program.Root;
        try
        {
            Program.Root = Path.Combine(root, "video-window");
            string path = Path.Combine(Program.Root, "video.txt");
            var current = VideoSettings.Default;
            var window = new VideoWindow(current, true);
            var apply = Find<Button>(window, "保存并重启投屏");
            Check(apply.IsDefault && !apply.IsEnabled && Find<Button>(window, "取消").IsCancel,
                "keyboard actions and unchanged settings");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.Saved == null && !File.Exists(path), "no restart or write on unchanged settings");
            Find<RadioButton>(window, "高清").IsChecked = true;
            Check(apply.IsEnabled && Find<RadioButton>(window, "均衡").IsChecked == false &&
                Find<RadioButton>(window, "60 FPS").IsChecked == true &&
                Find<TextBlock>(window, new VideoSettings(2, 60).Details) != null, "independent quality and live details");
            Find<RadioButton>(window, "90 FPS").IsChecked = true;
            Check(Find<RadioButton>(window, "高清").IsChecked == true &&
                Find<RadioButton>(window, "60 FPS").IsChecked == false, "independent frame rate");
            Render(window, Path.Combine(root, "Video.png"));
            Click(window, "恢复默认");
            Check(!apply.IsEnabled && Find<RadioButton>(window, "均衡").IsChecked == true &&
                Find<RadioButton>(window, "60 FPS").IsChecked == true, "reset returns to unchanged draft");
            Find<RadioButton>(window, "30 FPS").IsChecked = true;
            Click(window, "取消");
            Check(window.Saved == null && !File.Exists(path), "cancel never saves");

            window = new VideoWindow(current, false);
            Find<RadioButton>(window, "流畅").IsChecked = true;
            Find<RadioButton>(window, "120 FPS").IsChecked = true;
            Click(window, "保存");
            var saved = VideoSettings.Load(Program.Root);
            Check(window.Saved != null && saved.QualityIndex == 0 && saved.Fps == 120 &&
                saved.Arguments == window.Saved.Arguments, "save before connection");
            window = new VideoWindow(saved, true);
            Click(window, "恢复默认");
            Check(VideoSettings.Load(Program.Root).Arguments == saved.Arguments, "reset stays in preview");
            Click(window, "保存并重启投屏");
            Check(window.Saved != null && window.Saved.Arguments == current.Arguments &&
                VideoSettings.Load(Program.Root).Arguments == current.Arguments, "apply default and request restart");

            Program.Root = Path.Combine(Program.Root, "blocked");
            Directory.CreateDirectory(Path.Combine(Program.Root, "video.txt"));
            window = new VideoWindow(current, true);
            bool closed = false;
            window.Closed += delegate { closed = true; };
            Find<RadioButton>(window, "原分辨率").IsChecked = true;
            Click(window, "保存并重启投屏");
            Check(window.Saved == null && !closed, "failed save keeps the window open without requesting a restart");
            Click(window, "取消");
            Console.WriteLine("PASS video dialog, independent controls, preview, reset, cancel, save and failure");
        }
        finally { Program.Root = root; }
    }
}
