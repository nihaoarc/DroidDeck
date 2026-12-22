using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

public sealed partial class ScreenLayer
{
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
        VerifyTool(toolMenu.ActualHeight > 170 && toolMenu.ActualHeight < 240 &&
            gameItem.ActualWidth > 236 && editorItem.ActualHeight >= 40, "visible menu layout");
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

    internal static void TestTools()
    {
        var chosen = new VideoSettings(2, 90);
        string savedTarget = Program.Target;
        try
        {
            Program.Target = "adb-test-viewer._adb-tls-connect._tcp";
            foreach (bool multi in new[] {false, true})
            {
                string args = Program.ViewerStartInfo(multi, chosen).Arguments;
                VerifyTool(args.StartsWith("-s " + Program.Target + " ") && args.Contains(" " + chosen.Arguments + " ") &&
                    args.Contains("--no-clipboard-autosync") && args.Contains("--mouse=disabled") == multi &&
                    !args.Contains("--max-fps=60"), "selected stream and original control mode");
            }
        }
        finally { Program.Target = savedTarget; }
        using (var sink = new TouchBridge(delegate(string packet) {}))
        {
            var layer = new ScreenLayer(IntPtr.Zero, sink, chosen);
            try
            {
                layer.ArrangeTools(174);
                layer.ArrangeTools(378);
                VerifyTool(layer.gameItem.IsEnabled && layer.editorItem.IsEnabled &&
                    layer.toolLabel.Visibility == Visibility.Visible && layer.videoItem.IsEnabled &&
                    layer.transferItem.IsEnabled && ((TextBlock)layer.videoItem.Tag).Text == chosen.Summary,
                    "four available tools and active settings");
                layer.DrawToolsExample();
                foreach (bool enable in new[] {true, false})
                {
                    layer.gameItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    layer.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
                    VerifyTool(layer.Playing == enable && layer.ResumeGame == enable &&
                        AutomationProperties.GetName(layer.toolsButton).Contains("工具"), "toggle game mode");
                }
                layer.editor = new KeyEditor(GameMap.Load(true), true);
                layer.UpdateButtons();
                VerifyTool(!layer.videoItem.IsEnabled && !layer.gameItem.IsEnabled && layer.editorItem.IsEnabled &&
                    layer.transferItem.IsEnabled, "protect draft keys during editing");
            }
            finally { layer.Close(); }
        }
        Console.WriteLine("PASS viewer arguments, compact toolbar, tools menu, game mode and draft protection");
    }
}
