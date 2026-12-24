using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

// One instance per viewer. scrcpy 5.1 reports rendered frames once per second
// on stdout, including a real zero on a still screen. Skipped frames are separate.
internal sealed class StreamStats
{
    private static readonly Regex Sample = new Regex(
        @"^(?:INFO:\s*)?([0-9]{1,10})\s+fps(?:\s+\(\+[0-9]{1,10} frames skipped\))?$",
        RegexOptions.CultureInvariant);
    private readonly object gate = new object();
    private readonly Func<long> timestamp;
    private int? fps;
    private long received;
    private int resets;
    internal int ResetCount { get { lock (gate) return resets; } }

    internal StreamStats() : this(Stopwatch.GetTimestamp) { }
    internal StreamStats(Func<long> timestamp) { this.timestamp = timestamp; }

    internal int? Fps
    {
        get
        {
            lock (gate)
                return fps.HasValue && timestamp() - received < 3L * Stopwatch.Frequency ? fps : null;
        }
    }

    internal void Reset()
    {
        lock (gate) fps = null;
    }

    internal void OnLine(string line)
    {
        if (line == null) { Reset(); return; } // End of redirected stdout.
        using (var lines = new StringReader(line))
        {
            string item;
            while ((item = lines.ReadLine()) != null)
            {
                item = item.Trim();
                if (item == "[server] INFO: Video capture reset")
                {
                    lock (gate) { ++resets; fps = null; }
                    continue;
                }
                if (item == "INFO: FPS counter stopped" || item == "INFO: FPS counter started")
                {
                    Reset();
                    continue;
                }
                var match = Sample.Match(item);
                int count;
                if (!match.Success || !Int32.TryParse(match.Groups[1].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out count)) continue;
                lock (gate)
                {
                    received = timestamp();
                    fps = count;
                }
            }
        }
    }
}
