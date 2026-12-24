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
        const string keyguard = "    KeyguardServiceDelegate\r\n      showing=";
        var awake = PhoneProbe.Parse(7, 16, power + keyguard + "false\r\n");
        Check(awake.Sequence == 7 && awake.Milliseconds == 16 && awake.Awake == true && awake.Locked == false &&
              awake.LastWake == 4300000123L && awake.LastSleep == 4294967296L, "wake times and keyguard");
        var locked = PhoneProbe.Parse(8, 12, power + keyguard + "true\n");
        Check(locked.Awake == true && locked.Locked == true, "screen on before unlock");
        foreach (string state in new[] { "Asleep", "Dozing" })
        {
            var idle = PhoneProbe.Parse(9, 24, "mWakefulness=" + state + "\n" + keyguard + "true\n");
            Check(idle.Awake == false && idle.Locked == true && idle.LastWake == null, state);
        }
        Console.WriteLine("PASS wake, doze, keyguard and 64-bit phone timestamps");
        Check(PhoneProbe.Parse(1, 4, power + " state OFF\r\n").Awake == false &&
            PhoneProbe.Parse(2, 4, power + " state DOZE_SUSPEND\n").Awake == false &&
            PhoneProbe.Parse(3, 4, " state ON\n" + keyguard + "true\n").Awake == true &&
            PhoneProbe.Parse(4, 4, " state UNKNOWN\n" + power).Awake == true &&
            PhoneProbe.Parse(5, 4, "mWakefulness=Dozing\n state ON\n").Awake == true, "physical screen signal and fallback");
        Console.WriteLine("PASS primary screen on, off and ambient mode independently of keyguard");

        string other = "    NotificationPanel:\n      showing=true\n";
        Check(PhoneProbe.Parse(1, 4, other + keyguard + "false\n" + other + "mKeyguardShowing=true\n").Locked == false,
            "keyguard state wins over unrelated panels and secondary flags");
        Check(PhoneProbe.Parse(2, 4, "KeyguardServiceDelegate:\n  secure=true\n" + other).Locked == null &&
              PhoneProbe.Parse(3, 4, "  showing=true\nKeyguardServiceDelegate\n  panel:\n    showing=true\n").Locked == null &&
              PhoneProbe.Parse(4, 4, "KeyguardServiceDelegate\n--\n  showing=true\n").Locked == null,
            "no guessing from anonymous, nested or different sections");
        Check(PhoneProbe.Parse(5, 4, "KeyguardStateMonitor:\n  secure=true\n  mShowing=false\n").Locked == false &&
              PhoneProbe.Parse(6, 4, "mKeyguardShowing=true\n").Locked == true &&
              PhoneProbe.Parse(7, 4, "isStatusBarKeyguard=false\n").Locked == false,
            "keyguard state monitor and explicit fallback flags");
        Console.WriteLine("PASS scoped keyguard fields and unrelated showing flags");

        Check(PhoneProbe.Parse(1, 4, power + "    Viewport INTERNAL: displayId=0, orientation=3, port=1\n").Rotation == 3 &&
              PhoneProbe.Parse(2, 4, "  SurfaceOrientation: 2\n").Rotation == 2 &&
              PhoneProbe.Parse(3, 4, " mCurrentOrientation=1\n").Rotation == 1 &&
              PhoneProbe.Parse(4, 4, "orientation=0\n  Viewport EXTERNAL: orientation=2\n").Rotation == -1 &&
              PhoneProbe.Parse(5, 4, " mCurrentOrientation=12\n").Rotation == -1,
            "input, legacy, display and unsupported orientation fields");
        Console.WriteLine("PASS orientation readings on the persistent probe");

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
