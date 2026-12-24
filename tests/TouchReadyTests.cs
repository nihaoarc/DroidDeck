using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

internal static class TouchReadyTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var current = new TouchRegistration();
        var previous = new TouchRegistration();
        Require(previous.Name != current.Name, "unique touch device per session");
        current.Receive("ready " + previous.Name);
        current.Receive("Device 91: " + current.Name);
        current.Receive("ready " + current.Name + " extra");
        current.End();
        Require(!current.Wait(0), "ignore stale devices and unrelated output before exit");

        var ready = new TouchRegistration();
        ready.Receive("ready " + ready.Name);
        Require(ready.Wait(0), "keep readiness even before the caller starts waiting");
        foreach (string line in new string[] { null, "unavailable" })
        {
            var failed = new TouchRegistration();
            failed.Receive(line);
            failed.Receive("ready " + failed.Name);
            Require(!failed.Wait(0), "registration failure or EOF wins over late readiness");
        }
        var timeout = new TouchRegistration();
        Require(!timeout.Wait(0), "no readiness without confirmation");
        timeout.Receive("ready " + timeout.Name);
        Require(!timeout.Wait(0), "timeout cannot re-enable a failed device");

        if (DeviceScreen.Width == 0) DeviceScreen.Configure("Physical size: 1080x2400");
        var frames = new List<string>();
        var bridge = new TouchBridge(frames.Add);
        using (bridge)
        {
            Require(bridge.WaitUntilReady() && frames.Count == 1 &&
                Regex.IsMatch(frames[0], "\"name\":\"DroidDeck Touch [a-f0-9]{12}\","),
                "single registration before any touch events");
        }
        Require(!bridge.WaitUntilReady(), "closed bridge is never ready");
        Console.WriteLine("PASS touch registration, stale devices, exit, EOF and timeout");
    }
}
