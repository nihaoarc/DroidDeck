using System;
using System.Diagnostics;

internal static class StreamStatsTests
{
    private static void Expect(StreamStats stats, int? expected, string reason)
    {
        if (stats.Fps != expected) throw new InvalidOperationException("Stream stats: " + reason);
    }

    internal static void Run()
    {
        long now = 0;
        var stats = new StreamStats(() => now);
        stats.OnLine("INFO: FPS counter started");
        Expect(stats, null, "no measurement at startup");
        stats.OnLine("INFO: 59 fps (+7 frames skipped)");
        Expect(stats, 59, "exclude skipped frames");
        stats.OnLine("INFO: Texture: 1174x2560\r\nINFO: 120 fps\nINFO: 1 fps\r\n");
        Expect(stats, 1, "latest measurement, including low rates");
        stats.OnLine("INFO: 0 fps");
        Expect(stats, 0, "idle is measured zero");
        Console.WriteLine("PASS scrcpy rendered FPS, skipped frames, multiline output and idle screen");

        stats.OnLine("INFO: 88 fps");
        now += 2L * Stopwatch.Frequency;
        foreach (var line in new[] { "", "INFO: max 120 fps", "INFO: -1 fps", "INFO: 2147483648 fps",
            "INFO: 29.97 fps", "INFO: 30 fps extra", "WARN: 90 fps", "INFO: 60 fps (+5 frames" })
            stats.OnLine(line);
        Expect(stats, 88, "ignore unrelated or malformed messages");
        now += Stopwatch.Frequency;
        Expect(stats, null, "unrelated messages do not extend sample lifetime");
        stats.OnLine("INFO: 32 fps");
        Expect(stats, 32, "resume after missing samples");
        stats.OnLine("[server] INFO: Video capture reset");
        Expect(stats, null, "reset acknowledgement clears stale FPS");
        stats.Reset();
        Expect(stats, null, "clear on refresh");
        stats.OnLine("INFO: 101 fps\rINFO: FPS counter stopped");
        Expect(stats, null, "shortcut stopped the counter");
        stats.OnLine("INFO: 50 fps");
        stats.OnLine(null);
        Expect(stats, null, "end of stream");
        var next = new StreamStats();
        stats.OnLine("INFO: 99 fps");
        Expect(next, null, "late events from old viewer are isolated");
        Console.WriteLine("PASS FPS expiry, malformed logs, refresh, stream closure and viewer isolation");
    }
}
