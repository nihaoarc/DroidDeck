using System;

internal static class VideoRecoveryTests
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException("Video recovery: " + why);
    }

    internal static void Run()
    {
        var live = new PhoneProbe.Sample(1, 8, true, false, null, null);
        var asleep = new PhoneProbe.Sample(2, 8, false, true, null, null);
        var slow = new PhoneProbe.Sample(3, 260, true, false, null, null);
        var recovery = new VideoRecovery();
        Check(!recovery.Stalled(60000,-1,100,live,true,true,false), "static picture");
        Check(!recovery.Stalled(61000,60900,100,asleep,true,true,false), "locked");
        recovery.ForgetMotion(62000);
        Check(!recovery.Stalled(68000,61999,100,live,true,true,false), "stale pre-unlock input");
        Check(!recovery.Stalled(69000,68800,100,live,true,true,false), "first input");
        Check(!recovery.Stalled(73000,68800,100,live,true,true,false), "single input");
        Check(!recovery.Stalled(73200,73100,71000,live,true,true,false), "frame cancels first input");
        Check(!recovery.Stalled(73600,73500,71000,live,true,true,false), "wait for video");
        Check(!recovery.Stalled(76200,73500,71000,live,true,true,true), "network jitter grace");
        Check(!recovery.Stalled(76400,73500,71000,live,true,false,false), "defer while busy");
        Check(recovery.Stalled(76500,73500,71000,live,true,true,false), "confirmed stall");
        Console.WriteLine("PASS static frames, input, jitter and busy guards for stall recovery");
        var pulse = new VideoRecovery();
        pulse.Begin(3000,1,0,true);
        Check(pulse.Silent && pulse.Pending && pulse.Progress(3200,true,2,1)=="已恢复" &&
            pulse.CanBegin(3250,false), "routine wake does not suppress genuine stall recovery");
        pulse.Begin(5100,2,1,true);
        Check(pulse.Progress(5500,true,3,2)=="已恢复" && pulse.Silent, "a new cycle bypasses stall cooldown");
        pulse.Begin(6000,3,2);
        Check(!pulse.Silent && pulse.Pending, "manual result visible after a silent wake");

        recovery.Begin(76500,1,0);
        Check(!recovery.CanBegin(76600,true) && recovery.Progress(76900,true,2,0)==null, "rotation alone");
        Check(recovery.Progress(77000,true,1,1)==null, "server message alone");
        Check(recovery.Progress(77100,true,2,1)=="已恢复" && !recovery.Pending, "server and first frame");
        Check(!recovery.CanBegin(78000,true) && recovery.CanBegin(79000,true) &&
              !recovery.CanBegin(79000,false), "manual debounce and auto cooldown");
        recovery.Begin(79000,2,1);
        Check(recovery.Progress(84000,true,2,1)=="请稍后重试" && !recovery.Pending, "bounded timeout");
        recovery.Begin(85000,2,1);
        Check(recovery.Progress(85100,false,2,1)=="连接中断", "disconnect");
        var stats = new StreamStats();
        stats.OnLine("[server] INFO: Video capture reset\r\nINFO: 17 fps");
        Check(stats.ResetCount==1 && stats.Fps==17, "server reset confirmation");
        Console.WriteLine("PASS video reset requires a new session frame and acknowledgement, timeout, debounce");

        foreach (var invalid in new[] { asleep, slow, null, new PhoneProbe.Sample(4,1,null,null,null,null) })
        {
            recovery = new VideoRecovery();
            recovery.Stalled(100,99,0,live,true,true,false);
            Check(!recovery.Stalled(3500,3400,0,invalid,true,true,false), "stale or unreliable phone");
            Check(!recovery.Stalled(3800,3400,0,live,true,true,false), "discard unsafe input");
        }
        Console.WriteLine("PASS automatic recovery requires active phone and healthy ADB samples");
        recovery = new VideoRecovery();
        Check(!recovery.Stalled(3000,2900,-1,live,true,true,false) &&
            !recovery.Stalled(3500,3450,-1,live,true,true,false) &&
            recovery.Stalled(6100,3450,-1,live,true,true,false), "stalled before the first frame");
        Check(!recovery.Stalled(6200,3450,6160,live,true,true,false), "first valid video frame clears the alarm");
        Console.WriteLine("PASS stalled session before its first video frame and late first frame");
    }
}
