using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class TransferWindowTests
{
    internal static void Run()
    {
        TransferWindow.CheckBrowser();
        Console.WriteLine("PASS file browser navigation, mixed selection, layout and cancellation without ADB");
    }
}

internal sealed partial class TransferWindow
{
    internal static void CheckBrowser()
    {
        bool contacted = false;
        var backend = new PhoneFiles("192.0.2.1:37171", delegate { contacted = true; throw new InvalidOperationException(); });
        var window = new TransferWindow(backend);
        try
        {
            window.ShowFolder(PhoneFiles.Root, new List<PhoneFiles.Entry>());
            if (window.up.IsEnabled || window.receive.IsEnabled || window.empty.Text.Length == 0)
                throw new Exception("Root folder state");
            window.ShowFolder(Downloads, new List<PhoneFiles.Entry> {
                new PhoneFiles.Entry { Name = "DroidDeck", IsDirectory = true },
                new PhoneFiles.Entry { Name = "旅行照片", IsDirectory = true },
                new PhoneFiles.Entry { Name = "海边的日落.jpg", Size = 2638228 },
                new PhoneFiles.Entry { Name = "山间小路.mp4", Size = 79881216 },
                new PhoneFiles.Entry { Name = "行程安排.pdf", Size = 539733 },
                new PhoneFiles.Entry { Name = "出发清单.txt", Size = 324 }
            });
            window.list.SelectedIndex = 0;
            if (!window.up.IsEnabled || window.receive.IsEnabled) throw new Exception("Folder-only selection");
            window.list.SelectedItems.Add(window.list.Items[2]);
            window.list.SelectedItems.Add(window.list.Items[3]);
            if (!window.receive.IsEnabled || window.Selected.Count() != 2) throw new Exception("Multi-file selection");
            window.list.SelectedItems.Remove(window.list.Items[0]);
            window.CheckLayout(454, 340, false);
            window.CheckLayout(584, 568, true);
            var token = window.Begin(2);
            if (window.send.IsEnabled || window.receive.IsEnabled || !window.cancel.IsEnabled)
                throw new Exception("Busy transfer controls");
            window.Cancel();
            if (!token.IsCancellationRequested || window.cancel.IsEnabled) throw new Exception("Cancel transfer");
            window.End();
            if (!window.receive.IsEnabled || !window.send.IsEnabled) throw new Exception("Recovered transfer controls");
            token = window.Begin(0);
            window.Close();
            if (!token.IsCancellationRequested || contacted) throw new Exception("Cancel on close without ADB");
            window.End();
        }
        finally { if (!window.closed) window.Close(); }
    }

    void CheckLayout(int width, int height, bool render)
    {
        var body = (FrameworkElement)Content;
        var size = new Size(width, height);
        body.Measure(size); body.Arrange(new Rect(size)); body.UpdateLayout();
        if (list.ActualHeight < 40 || receive.TranslatePoint(new Point(0, receive.ActualHeight), body).Y > height)
            throw new Exception("Transfer controls clipped");
        if (!render) return;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
            dc.DrawRectangle(new VisualBrush(body) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(size) }, null, new Rect(size));
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(Program.Root, "Transfer.png"))) encoder.Save(stream);
    }
}
