using System;
using System.Threading;

// Observe the scrcpy 5.1 video stream after its handshake byte (app/src/demuxer.c).
// The relay remains responsible for forwarding every byte. Never buffer video payloads.
internal sealed class VideoTiming
{
    readonly byte[] header = new byte[12];
    int skipName = 64, headerSize = 4, filled, remaining;
    long sessions, frames, readySession, lastFrameMs = -1;
    long ptsUs, previousPtsUs = -1;
    int jitterScore, previousLateMs;
    volatile int delayMs;
    volatile bool jittery, invalid;

    internal long Sessions { get { return Volatile.Read(ref sessions); } }
    internal long Frames { get { return Volatile.Read(ref frames); } }
    internal long LastFrameMs { get { return Volatile.Read(ref lastFrameMs); } }
    internal long ReadySession { get { return Volatile.Read(ref readySession); } }
    internal bool Valid { get { return !invalid; } }
    internal bool Jittery { get { return jittery; } }
    internal int DelayMs { get { return delayMs; } }

    // Single writer. A socket read can contain a fragment, a whole packet or a batch.
    internal void Feed(byte[] data, int count, long nowMs)
    {
        delayMs = 0;
        if (invalid || count == 0) return;
        if (data == null || count < 0 || count > data.Length) { Stop(); return; }
        int offset = Math.Min(skipName, count);
        skipName -= offset;
        int completed = 0;
        long previousMs = lastFrameMs, completedPtsUs = -1;
        while (offset < count)
        {
            if (remaining > 0)
            {
                int skip = Math.Min(remaining, count - offset);
                offset += skip;
                remaining -= skip;
                if (remaining == 0 && ptsUs >= 0)
                {
                    ++completed;
                    completedPtsUs = ptsUs;
                    Volatile.Write(ref lastFrameMs, nowMs);
                    Interlocked.Increment(ref frames);
                    Volatile.Write(ref readySession, sessions);
                }
                continue;
            }

            int take = Math.Min(headerSize - filled, count - offset);
            Buffer.BlockCopy(data, offset, header, filled, take);
            filled += take;
            offset += take;
            if (filled == headerSize)
            {
                filled = 0;
                if (!ReadHeader()) { Stop(); return; }
            }
        }
        // A new session without a complete frame must keep its fresh baseline.
        if (completed == 0 || readySession != sessions) return;
        // A batch provides no individual arrival times. Anchor on its last
        // completed frame without scoring artificial zero-length intervals.
        long elapsed = nowMs - previousMs;
        if (completed > 1)
        {
            if (elapsed < 0 || elapsed > 180) ResetPacing();
            previousPtsUs = completedPtsUs;
            previousLateMs = 0;
            return;
        }
        int delay = Pace(completedPtsUs, elapsed);
        if (filled == 0 && remaining == 0) delayMs = delay;
    }

    uint Word(int index)
    {
        return (uint)header[index] << 24 | (uint)header[index + 1] << 16 |
            (uint)header[index + 2] << 8 | header[index + 3];
    }

    bool ReadHeader()
    {
        uint flags = Word(0);
        if (headerSize == 4)
        {
            headerSize = 12;
            // h264, h265, av1, vp8, vp9. Disabled/error streams use 0 or 1.
            return flags == 0x68323634 || flags == 0x68323635 || flags == 0x00617631 ||
                   flags == 0x00767038 || flags == 0x00767039;
        }
        uint size = Word(8);
        if ((flags & 0x80000000) != 0)
        {
            // A session header carries dimensions, no payload. Bit 0 is client resize.
            if ((flags & 0x7ffffffe) != 0 || Word(4) == 0 || size == 0) return false;
            ResetPacing();
            previousPtsUs = -1;
            Interlocked.Increment(ref sessions);
            return true;
        }
        if (sessions == 0 || size == 0 || size > 64 * 1024 * 1024) return false;
        remaining = (int)size;
        // Config has no presentation time. Ignore the key-frame bit for timing.
        ptsUs = (flags & 0x40000000) != 0 ? -1 : ((long)(flags & 0x1fffffff) << 32) | Word(4);
        return true;
    }

    void Stop()
    {
        invalid = true;
        ResetPacing();
    }

    void ResetPacing()
    {
        jitterScore = previousLateMs = 0;
        jittery = false;
    }

    int Pace(long completedPtsUs, long elapsed)
    {
        long sourceUs = completedPtsUs - previousPtsUs;
        bool first = previousPtsUs < 0;
        previousPtsUs = completedPtsUs;
        // Long pauses, idle repeats and timestamp discontinuities start a new baseline.
        if (first || sourceUs < 4000 || sourceUs > 65000 || elapsed < 0 || elapsed > 180)
        {
            ResetPacing();
            return 0;
        }

        int error = (int)elapsed - (int)((sourceUs + 500) / 1000);
        jitterScore = Math.Abs(error) >= 12 ? Math.Min(18, jitterScore + 3) : Math.Max(0, jitterScore - 1);
        if (jitterScore >= 12) jittery = true;
        else if (jitterScore == 0) jittery = false;

        // An early frame immediately following a late one can absorb part of the
        // gap. Base this on the two real arrival times, never a running deadline.
        int delay = jittery && previousLateMs >= 8 && error <= -4
            ? Math.Min(12, Math.Min(previousLateMs, -error)) : 0;
        previousLateMs = Math.Max(0, error);
        return delay;
    }
}
