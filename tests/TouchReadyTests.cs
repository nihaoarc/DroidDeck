using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

internal static class TouchReadyTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Gesture(TouchBridge touch, bool flood)
    {
        touch.Down(4, 1, 2);
        touch.Move(4, 3, 4);
        touch.Down(2, 5, 6);
        if (flood)
        {
            for (int i = 0; i < 4000; ++i)
            {
                touch.Move(4, 10 + i % 2, 11);
                touch.Move(2, 12, 13 + i % 2);
            }
        }
        touch.Move(2, 20, 21);
        touch.Move(4, 30, 31);
        touch.Up(4); // Slot 2 takes over the legacy axes at 20,21.
        touch.Move(2, 22, 23);
        touch.Down(2, 24, 25); // Reuse forces a separate UP and a fresh tracking ID.
        touch.Down(9, 26, 27);
        touch.ReleaseAll();
        touch.Down(4, 28, 29);
        touch.Move(4, 32, 33); // Dispose must still send the final release.
    }

    private static void Backpressure()
    {
        var expected = new List<string>();
        using (var direct = new TouchBridge(expected.Add)) Gesture(direct, false);
        var queue = new TouchFrames();
        using (var touch = new TouchBridge(queue))
        {
            Gesture(touch, true);
            Require(touch.Alive, "move flood must not exhaust queue capacity");
        }
        Require(queue.Take().Contains("\"command\":\"register\""), "queued registration goes first");
        for (int i = 1; i < expected.Count; ++i)
            Require(queue.Take() == expected[i], "gesture order and coordinates at frame " + i);
        Require(queue.Take() == null && !queue.TryAdd("late"), "release, EOF and no late events");
        Console.WriteLine("PASS stalled writer, interleaved moves, primary axes, slot reuse and release boundaries");

        queue = new TouchFrames();
        Require(queue.TryAdd("sent", 3) && queue.Take() == "sent", "first move consumed");
        Require(queue.TryAdd("next", 3), "move after consumption");
        for (int i = 1; i < TouchFrames.Capacity - 1; ++i)
            Require(queue.TryAdd("boundary"), "fill queue");
        Require(queue.TryAdd("old", 3) && queue.TryAdd("new", 3), "replace at exact capacity");
        queue.Complete(false);
        Require(queue.Take() == "next", "never replace an earlier gesture");
        for (int i = 1; i < TouchFrames.Capacity - 1; ++i)
            Require(queue.Take() == "boundary", "drain all boundaries");
        Require(queue.Take() == "new" && queue.Take() == null, "only latest move retained");

        queue = new TouchFrames();
        using (var touch = new TouchBridge(queue))
        {
            for (int i = 0; i < TouchFrames.Capacity; ++i)
            {
                touch.Down(1, 2);
                touch.Up();
            }
            Require(!touch.Alive, "unrecoverable saturation must stop touch input");
        }
        Require(queue.Take() == null && !queue.TryAdd("late"), "discard stale input after channel failure");
        Console.WriteLine("PASS bounded touch queue, replace at capacity and fail closed on boundary overflow");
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
        Backpressure();
    }
}
