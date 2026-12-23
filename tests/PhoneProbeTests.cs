using System;

internal static class PhoneProbeTests
{
    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException("Phone probe: " + detail);
    }

    internal static void Run()
    {
        const string power = "  mWakefulness=Awake\r\n  mLastWakeTime=4300000123 (95 ms ago)\r\n" +
            "  mLastSleepTime=4294967296 (12345 ms ago)\r\nmWakefulness=1\r\n";
        var awake = PhoneProbe.Parse(7, 16, power + "      showing=false\r\n");
        Check(awake.Sequence == 7 && awake.Milliseconds == 16 && awake.Awake == true && awake.Locked == false &&
              awake.LastWake == 4300000123L && awake.LastSleep == 4294967296L, "wake times and keyguard");
        var locked = PhoneProbe.Parse(8, 12, power + " showing=true\n");
        Check(locked.Awake == true && locked.Locked == true, "screen on before unlock");
        foreach (string state in new[] { "Asleep", "Dozing" })
        {
            var idle = PhoneProbe.Parse(9, 24, "mWakefulness=" + state + "\n  showing=true\n");
            Check(idle.Awake == false && idle.Locked == true && idle.LastWake == null, state);
        }
        Console.WriteLine("PASS wake, doze, keyguard and 64-bit phone timestamps");

        var unknown = PhoneProbe.Parse(10, 9, "mWakefulness=1\nmWakefulness=AwakeImpossible\n" +
            "mLastWakeTime=not available\nmLastSleepTime=9223372036854775808\nnotshowing=false\n");
        Check(unknown.Awake == null && unknown.Locked == null && unknown.LastWake == null &&
            unknown.LastSleep == null && unknown.Milliseconds == 9, "unsupported dumps retain measured round trip only");
        foreach (string bad in new[] { null, "", "adb-other", "192.0.2.1:5555 -s other", "192.0.2.1:5555\n" })
        {
            try { using (new PhoneProbe(bad)) { } }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Unexpected probe target accepted");
        }
        foreach (string id in new[] { "192.0.2.1:5555", "adb-demo._adb-tls-connect._tcp" })
        {
            using (var probe = new PhoneProbe(id))
            {
                Check(probe.Latest == null, "no fabricated initial reading");
                probe.Dispose();
                Check(probe.Latest == null, "no stale reading after disposal");
            }
        }
        Console.WriteLine("PASS unknown phone state, pinned target and inactive monitor");
    }
}
