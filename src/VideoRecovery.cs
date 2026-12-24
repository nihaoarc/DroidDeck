using System;

// All decisions run on the UI thread, in the relay's monotonic time domain.
// Zero rendered FPS, a wake notification or a single input is never sufficient.
internal sealed class VideoRecovery
{
    long first = -1, last = -1, ignoreThrough = -1, nextAutomatic, nextManual;
    long deadline, sessionBefore;
    int resetsBefore;
    internal bool Pending { get { return deadline != 0; } }
    internal bool Silent { get; private set; }

    internal void ForgetMotion(long now)
    {
        first = last = -1;
        ignoreThrough = now;
    }

    internal bool Stalled(long now, long motion, long frame, PhoneProbe.Sample sample,
                          bool active, bool available, bool jittery)
    {
        if (!active || Pending || now < nextAutomatic ||
            sample == null || sample.Awake == false || sample.Locked == true ||
            (sample.Awake != true && sample.Locked != false) || !(sample.Milliseconds < 200))
        {
            ForgetMotion(now);
            return false;
        }
        if (frame >= first || now - last > 6000)
            first = last = -1;
        if (motion > Math.Max(frame, ignoreThrough) && motion > last && now - motion <= 6000)
        {
            if (first < 0) first = motion;
            last = motion;
        }
        // Allow transient network jitter more time to clear. A single stale
        // jitter reading must not disable recovery if frames stop completely.
        return available && first >= 0 && last - first >= 350 &&
            now - first >= (jittery ? 5000 : 3000);
    }

    internal bool CanBegin(long now, bool manual)
    {
        return !Pending && now >= (manual ? nextManual : nextAutomatic);
    }

    internal void Begin(long now, long session, int resets, bool onWake = false)
    {
        ForgetMotion(now);
        Silent = onWake;
        // Each new screen-on cycle is independent. Do not suppress a genuine
        // post-wake stall for 30 seconds after a routine video reset.
        if (!onWake) nextAutomatic = now + 30000;
        nextManual = now + (onWake ? 0 : 2000);
        deadline = now + 5000;
        sessionBefore = session;
        resetsBefore = resets;
    }

    internal string Progress(long now, bool connected, long readySession, int resets)
    {
        if (!Pending) return null;
        string result;
        if (!connected) result = "连接中断";
        else if (readySession > sessionBefore && resets > resetsBefore) result = "已恢复";
        else if (now >= deadline) result = "请稍后重试";
        else return null;
        deadline = 0;
        return result;
    }
}
