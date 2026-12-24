using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// Never infer sleep from low FPS: a perfectly still screen can legitimately be 0 FPS.
internal sealed class WakeRefresh
{
    long seen, previousWake = -1;
    bool pending, waitForUnlock, sawDark;
    long? handledSleep;
    int ready, missingLock;
    internal bool Inactive { get; private set; }
    internal bool Pending { get { return pending; } }

    // Return one pulse for the primary panel turning on, even on the lock
    // screen. Input readiness and stall detection have their own guards.
    internal bool Observe(PhoneProbe.Sample sample)
    {
        if (sample == null) { ready = missingLock = 0; return false; }
        if (sample.Sequence <= seen) return false;
        seen = sample.Sequence;
        bool timedWake = false;
        // Uptime timestamps cover a sleep/wake cycle between polls or a Wi-Fi stall.
        if (sample.LastWake.HasValue)
        {
            long wake = sample.LastWake.Value;
            if (previousWake >= 0 && wake > previousWake &&
                (!sample.LastSleep.HasValue || (sample.LastSleep > previousWake && sample.LastSleep <= wake)))
            {
                timedWake = !sample.LastSleep.HasValue || sample.LastSleep != handledSleep;
            }
            previousWake = wake;
        }
        // A ROM may expose keyguard but omit mWakefulness. Never let an
        // unlocked keyguard override explicit sleep or a newer sleep timestamp.
        bool sleeping = sample.Awake == false || (!sample.Awake.HasValue && sample.LastSleep > sample.LastWake);
        if (sleeping) sawDark = true;
        bool lit = !sleeping && (sample.Awake == true || timedWake) && (sawDark || timedWake);
        if (lit)
        {
            sawDark = false;
            handledSleep = sample.LastSleep;
            pending = true;
            ready = 0;
        }
        if (sample.Locked.HasValue)
        {
            waitForUnlock = sample.Locked.Value;
            missingLock = 0;
        }
        else if (sample.Awake != true) missingLock = 0;
        else if (waitForUnlock && ++missingLock >= 3)
        {
            // A previously available keyguard field can disappear mid-session.
            // Use the same screen-only fallback as devices without this field.
            waitForUnlock = false;
        }
        if (sleeping || sample.Locked == true)
        {
            pending = true;
            Inactive = true;
            ready = 0;
            return lit;
        }
        if (waitForUnlock || (sample.Awake != true && sample.Locked != false))
        {
            ready = 0;
            return lit;
        }
        Inactive = false;
        if (pending && ready < 2) ++ready;
        return lit;
    }

    // Two fresh samples establish a new input baseline without forcing a reset.
    internal bool Take(bool available)
    {
        if (!available || !pending || ready < 2) return false;
        pending = false;
        ready = 0;
        return true;
    }
}

internal sealed class WakeWindow
{
    internal readonly int X, Y, Width, Height;
    internal readonly bool Maximized;
    [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr window);

    internal WakeWindow(int x, int y, int width, int height, bool maximized)
    {
        X = x; Y = y; Width = width; Height = height; Maximized = maximized;
    }

    internal void Apply(ProcessStartInfo info)
    {
        // SDL must not activate a game or viewer in front of the user's current app.
        info.EnvironmentVariables["SDL_WINDOW_ACTIVATE_WHEN_SHOWN"] = "0";
        info.EnvironmentVariables["SDL_WINDOW_ACTIVATE_WHEN_RAISED"] = "0";
        info.Arguments += " --no-power-on";
        if (X < -32767 || X > 32767 || Y < -32767 || Y > 32767 ||
            Width < 10 || Height < 10 || Width > 32767 || Height > 32767) return;
        info.Arguments += String.Format(CultureInfo.InvariantCulture,
            " --window-x={0} --window-y={1} --window-width={2} --window-height={3}",
            X, Y, Width, Height);
    }
}
