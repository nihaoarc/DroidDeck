using System;

internal static class WakeRefreshTests
{
    static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException("Wake refresh: " + message);
    }

    static PhoneProbe.Sample State(long n, bool? awake, bool? locked, long wake, long sleep)
    {
        return new PhoneProbe.Sample(n, 10, awake, locked, wake, sleep);
    }

    internal static void Run()
    {
        var panel = new WakeRefresh();
        Check(!panel.Observe(State(1,true,true,20,10)) && !panel.Observe(State(2,true,false,20,10)),
            "starting on the lock screen and merely unlocking are not wake events");
        Check(!panel.Observe(State(3,false,true,20,35)) && !panel.Observe(null), "screen off is not a wake");
        var lit = State(4,true,true,45,35);
        Check(panel.Observe(lit) && panel.Inactive && !panel.Observe(lit), "one pulse before unlocking");
        Check(!panel.Observe(State(5,true,true,45,35)) && !panel.Observe(State(6,true,false,45,35)) &&
            !panel.Observe(State(7,true,false,45,35)), "no pulse on continued light or unlock");
        Check(!panel.Observe(State(8,false,true,45,50)) && panel.Observe(State(9,true,true,45,50)) &&
            !panel.Observe(State(10,true,true,55,50)), "second wake, lagging wake timestamp");
        Check(panel.Observe(State(11,true,false,80,70)) && !panel.Observe(State(12,true,false,80,70)),
            "timestamp recovers a short missed dark interval once");
        var lost = new WakeRefresh();
        lost.Observe(State(1,false,true,100,150));
        Check(lost.Observe(State(2,true,null,200,150)) && !lost.Observe(State(3,true,null,200,150)) &&
            lost.Inactive, "short loss preserves the locked state");
        lost.Observe(State(4,true,null,200,150));
        lost.Observe(State(5,true,null,200,150));
        Check(!lost.Inactive && lost.Take(true), "persistent missing lock flag falls back to live screen state");
        Console.WriteLine("PASS one silent pulse per screen-on edge, before unlock, missing keyguard fallback");
        var session = new WakeRefresh();
        session.Observe(State(1, true, false, 40, 20));
        session.Observe(State(2, true, false, 40, 20));
        Check(!session.Pending && !session.Take(true), "initial state must not restart");
        session.Observe(State(3, false, true, 40, 70));
        session.Observe(null);
        session.Observe(State(4, true, true, 80, 70));
        session.Observe(State(5, true, null, 80, 70));
        Check(session.Inactive && !session.Take(true), "stay idle until unlock confirmed");
        var ready = State(6, true, false, 80, 70);
        session.Observe(ready);
        session.Observe(ready);
        Check(!session.Take(true), "same sample cannot confirm readiness twice");
        session.Observe(State(7, true, false, 80, 70));
        Check(!session.Take(false) && session.Pending, "defer refresh when busy");
        session.Observe(null);
        Check(!session.Take(true), "no refresh on stale data");
        session.Observe(State(8, true, false, 80, 70));
        session.Observe(State(9, true, false, 80, 70));
        Check(session.Take(true) && !session.Take(true), "one new input baseline on unlock");
        session.Observe(State(10, true, false, 80, 70));
        Check(!session.Pending, "do not loop after refresh");
        Console.WriteLine("PASS wake, unlock, stale samples and one stable input baseline");

        session.Observe(State(11, true, false, 110, 100));
        session.Observe(State(12, true, false, 110, 100));
        Check(session.Take(true), "wake during gap in sampling");
        session.Observe(State(13, true, false, 115, 100));
        Check(!session.Pending, "no intervening sleep");
        session.Observe(State(14, false, false, 115, 116));
        session.Observe(State(15, true, false, 120, 116));
        session.Observe(State(16, false, true, 120, 121));
        Check(!session.Take(true), "second lock during stabilization");
        var asleep = new WakeRefresh();
        asleep.Observe(State(1, false, null, 200, 220));
        asleep.Observe(State(2, true, null, 250, 220));
        asleep.Observe(State(3, true, null, 250, 220));
        Check(asleep.Take(true), "ROM without keyguard field");
        asleep.Observe(State(4, true, false, 270, 260));
        asleep.Observe(State(5, true, false, 270, 260));
        Check(!asleep.Take(false), "defer first cycle");
        asleep.Observe(State(6, true, false, 290, 280));
        Check(!asleep.Take(true), "new wake needs its own confirmation");
        asleep.Observe(State(7, true, false, 290, 280));
        Check(asleep.Take(true), "resume after second stable sample");
        Console.WriteLine("PASS missed sleep, repeated lock and power-only detection");

        var keyguard = new WakeRefresh();
        keyguard.Observe(new PhoneProbe.Sample(1, 9, null, true, null, null));
        keyguard.Observe(new PhoneProbe.Sample(2, 9, null, null, null, null));
        Check(keyguard.Inactive && !keyguard.Take(true), "unknown keyguard cannot unlock");
        keyguard.Observe(new PhoneProbe.Sample(3, 9, null, false, null, null));
        Check(!keyguard.Inactive && !keyguard.Take(true), "first unlock without wakefulness restores input");
        keyguard.Observe(new PhoneProbe.Sample(4, 9, null, false, null, null));
        Check(keyguard.Take(true) && !keyguard.Take(true), "keyguard-only ROM refreshes exactly once");
        keyguard.Observe(State(5, null, false, 200, 220));
        keyguard.Observe(State(6, null, false, 200, 220));
        Check(keyguard.Inactive && !keyguard.Take(true), "newer sleep time keeps phone inactive");
        keyguard.Observe(State(7, null, false, 240, 220));
        keyguard.Observe(State(8, null, false, 240, 220));
        Check(keyguard.Take(true), "resume without wakefulness after newer wake time");

        var wakeOnly = new WakeRefresh();
        wakeOnly.Observe(new PhoneProbe.Sample(1, 9, true, false, 80, null));
        Check(!wakeOnly.Pending, "initial wake time is only a baseline");
        wakeOnly.Observe(new PhoneProbe.Sample(2, 9, true, false, 180, null));
        Check(wakeOnly.Pending && !wakeOnly.Take(true), "missing sleep time still requires confirmation");
        wakeOnly.Observe(new PhoneProbe.Sample(3, 9, true, false, 180, null));
        Check(wakeOnly.Take(true), "new wake without sleep timestamp");
        wakeOnly.Observe(new PhoneProbe.Sample(4, 9, true, false, 180, null));
        Check(!wakeOnly.Pending, "same wake time is not a new cycle");
        Console.WriteLine("PASS missing wakefulness, keyguard-only unlock and missing sleep time");

        var pos = new WakeWindow(-1200, 90, 378, 825, false);
        var si = Program.ViewerStartInfo(true, new VideoSettings(2,120), pos);
        Check(si.Arguments.Contains("--no-power-on") && si.Arguments.Contains("--print-fps") &&
            si.Arguments.Contains("--window-x=-1200 --window-y=90 --window-width=378 --window-height=825") &&
            si.Arguments.Contains("--max-fps=120") && si.EnvironmentVariables["SDL_WINDOW_ACTIVATE_WHEN_SHOWN"] == "0",
            "reuse position and video choices without waking phone");
        Console.WriteLine("PASS refresh arguments, negative monitor origin and no wake on start");
    }
}
