using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

// Exercise the real selector on unshown windows. No timer, adb or phone input.
internal static class ReconnectTests
{
    private const string Original = "adb-test-ABC123._adb-tls-connect._tcp";
    private const string Other = "adb-test-ABC124._adb-tls-connect._tcp";
    private const string Address = "192.0.2.7:37077";

    private static List<PhoneLink.Device> Online(params string[] ids)
    {
        string rows = "";
        foreach (string id in ids) rows += id + " device model:Example\n";
        return PhoneLink.Devices(rows);
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("Reconnect: " + name);
    }

    private static void Click(ConnectWindow window, string caption)
    {
        var body = (StackPanel)((ScrollViewer)window.Content).Content;
        var row = (UniformGrid)body.Children[body.Children.Count - 1];
        foreach (Button button in row.Children)
        {
            if (!Object.Equals(button.Content, caption)) continue;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        throw new InvalidOperationException("Missing button " + caption);
    }

    internal static void Run()
    {
        string message;
        Check(Program.InitialTarget(Online(Original), out message) == Original, "immediate launch with one device");
        Check(Program.InitialTarget(Online(Original, Other), out message) == null, "multiple devices at launch");
        var window = new ConnectWindow(message);
        Check(window.TryAutoSelect(Online(Other)) == null, "no silent switch after the first scan");
        window.Close();
        Check(Program.InitialTarget(Online(), out message) == null, "empty startup");
        window = new ConnectWindow(message);
        Check(window.TryAutoSelect(Online()) == null, "wait when empty");
        Check(window.TryAutoSelect(Online(Original)) == Original && !window.AutoRetried,
            "single phone on initial launch");
        window.Close();

        window = new ConnectWindow("断线", Original);
        Check(window.TryAutoSelect(Online(Other)) == null, "no switch to a similar identifier");
        Check(window.TryAutoSelect(Online(Address)) == null, "no substitution by address");
        Check(window.TryAutoSelect(Online()) == null && !window.AutoRetried, "unused retry while offline");
        Check(window.TryAutoSelect(Online(Original + ".")) == Original + "." && window.AutoRetried,
            "original reappears with DNS root dot");
        Check(window.TryAutoSelect(Online(Original)) == null, "retry only once");
        window.Close();

        window = new ConnectWindow("重试失败");
        Check(window.TryAutoSelect(Online(Original)) == null && window.TryAutoSelect(Online(Other)) == null,
            "failed retry requires a deliberate selection");
        window.Close();

        window = new ConnectWindow("断线", Address);
        Check(window.TryAutoSelect(Online(Address)) == null, "same address is not a device identity");
        window.Close();

        window = new ConnectWindow("断线", Original);
        Check(window.TryAutoSelect(Online(Original, Other)) == null &&
              window.TryAutoSelect(Online(Original)) == null, "no auto-pick after multiple phones");
        window.Close();

        window = new ConnectWindow("断线", Original);
        Click(window, "手动连接");
        Check(window.TryAutoSelect(Online(Original)) == null, "ignore scan after switching pages");
        Click(window, "返回");
        Check(window.TryAutoSelect(Online(Original)) == null && !window.AutoRetried, "respect manual mode");
        window.Close();
        Console.WriteLine("PASS initial selection, original-only retry and manual recovery");
    }
}
