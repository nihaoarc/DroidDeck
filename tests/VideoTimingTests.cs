using System;

internal static class VideoTimingTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Video timing: " + reason);
    }

    static byte[] Join(params byte[][] parts)
    {
        int size = 0;
        foreach (var part in parts) size += part.Length;
        var bytes = new byte[size];
        int offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, bytes, offset, part.Length);
            offset += part.Length;
        }
        return bytes;
    }

    static byte[] Word(uint value)
    {
        return new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
    }

    static byte[] Frame(long ptsUs, bool key = false)
    {
        return Join(Word((uint)(ptsUs >> 32) | (key ? 0x20000000U : 0U)),
            Word((uint)ptsUs), Word(3), new byte[] { 0x80, 0x40, 0x20 });
    }

    static void Send(VideoTiming timing, byte[] bytes, long ms)
    {
        timing.Feed(bytes, bytes.Length, ms);
    }

    internal static void Run()
    {
        var codec = Join(new byte[64], Word(0x68323634));
        var start = Join(codec, Word(0x80000000), Word(720), Word(1600));
        var resize = Join(Word(0x80000001), Word(1600), Word(720));
        var config = Join(Word(0x40000000), Word(0), Word(1), new byte[] { 0 });
        var stream = Join(start, config, Frame(0, true), Frame(16000), resize, config, Frame(0, true));
        for (int split = 0; split <= stream.Length; ++split)
        {
            var parser = new VideoTiming();
            parser.Feed(stream, split, 1);
            var tail = new byte[stream.Length - split];
            Buffer.BlockCopy(stream, split, tail, 0, tail.Length);
            Send(parser, tail, 2);
            Check(parser.Valid && parser.Sessions == 2 && parser.ReadySession == 2 &&
                parser.Frames == 3 && parser.DelayMs == 0, "split at byte " + split);
        }
        var t = new VideoTiming();
        foreach (byte b in Join(start, config)) Send(t, new byte[] { b }, 10);
        Check(t.Sessions == 1 && t.Frames == 0 && t.ReadySession == 0 && t.LastFrameMs == -1,
            "configuration is not a frame");
        var key = Frame(0, true);
        t.Feed(key, key.Length - 1, 20);
        Check(t.Frames == 0 && t.LastFrameMs == -1, "partial frame");
        Send(t, new byte[] { key[key.Length - 1] }, 21);
        Send(t, Join(resize, config), 22);
        Check(t.Sessions == 2 && t.ReadySession == 1 && t.Frames == 1 && t.LastFrameMs == 21,
            "restarted encoder waits for complete data");
        Send(t, key, 25);
        Check(t.ReadySession == 2 && t.Frames == 2 && t.LastFrameMs == 25, "new encoder ready");
        Console.WriteLine("PASS fragmented video, codec config, keyframes, resize and encoder readiness");

        // A coalesced read has one arrival time, even if it contains many
        // presentation timestamps. Its final frame anchors the next sample.
        t = new VideoTiming();
        Send(t, Join(start, Frame(0, true)), 0);
        Send(t, Join(Frame(16000), Frame(32000), Frame(48000), Frame(64000), Frame(80000)), 80);
        Check(t.Frames == 6 && t.LastFrameMs == 80 && !t.Jittery && t.DelayMs == 0, "five stable frames together");
        for (int i = 1; i <= 10; ++i)
        {
            int ms = 80 + i * 65;
            Send(t, Join(Frame((ms - 49) * 1000), Frame((ms - 16) * 1000)), ms - 16);
            Send(t, Frame(ms * 1000), ms);
            Check(!t.Jittery && t.DelayMs == 0, "mixed reads with variable source frame rate");
        }
        // A complete header for a later, unfinished frame must not become
        // the baseline for the preceding batch.
        var next = Frame(778000);
        var batch = Join(Frame(746000), Frame(762000), next);
        t.Feed(batch, batch.Length - 1, 762);
        Send(t, new byte[] { next[next.Length - 1] }, 792);
        Send(t, Frame(794000), 794);
        Send(t, Frame(810000), 824);
        Check(!t.Jittery, "three errors after a clean batch");
        Send(t, Frame(826000), 826);
        Check(t.Jittery && t.DelayMs == 12, "first single frame after batch is scored");
        Send(t, Frame(842000), 856);
        Send(t, Join(Frame(858000), Frame(874000)), 888);
        Send(t, Frame(890000), 890);
        Check(t.Jittery && t.DelayMs == 0, "batch clears stale late-frame compensation");
        Send(t, Join(Frame(906000), Frame(922000)), 60922);
        Check(!t.Jittery && t.DelayMs == 0, "idle gap before batch resets pacing");
        Console.WriteLine("PASS coalesced frames preserve the last completed timestamp without inflating jitter");

        long now = 0, pts = (1L << 32) - 10000;
        t = new VideoTiming();
        Send(t, Join(start, Frame(pts, true)), now);
        for (int i = 0; i < 40; ++i)
        {
            int delta = i % 2 == 0 ? 16 : 33;
            Send(t, Frame(pts += delta * 1000, i % 3 == 0), now += delta);
            Check(!t.Jittery && t.DelayMs == 0, "variable source frame rate");
        }
        for (int i = 0; i < 10; ++i)
        {
            Send(t, Frame(pts += 16000), now += i % 2 == 0 ? 30 : 2);
            Check(t.Jittery == (i >= 3), "require repeated timing errors");
            Check(t.DelayMs == (i >= 3 && i % 2 == 1 ? 12 : 0), "bounded catch-up pacing");
        }
        Send(t, Join(Frame(pts += 16000), Frame(pts += 16000)), now += 32);
        Check(t.Jittery && t.DelayMs == 0, "never delay batched frames");
        for (int i = 0; i < 20; ++i)
        {
            Send(t, Frame(pts += 16000), now += 16);
            Check(t.DelayMs == 0, "no pacing debt");
        }
        Check(!t.Jittery, "stable timing clears jitter");
        for (int i = 0; i < 10; ++i)
            Send(t, Frame(pts += 16000), now += i % 2 == 0 ? 30 : 2);
        Send(t, Frame(pts += 16000), now += 60000);
        Check(!t.Jittery && t.DelayMs == 0, "idle gap resets pacing");
        for (int i = 0; i < 10; ++i) Send(t, Frame(pts += 1000000), now += 950);
        Check(!t.Jittery && t.DelayMs == 0, "static display is not jitter");
        Console.WriteLine("PASS source PTS, bounded jitter pacing, batched reads, stable and idle display");

        foreach (var bad in new[] { Join(new byte[64], Word(0)), Join(codec, Frame(0)),
            Join(codec, Word(0x80000000), Word(0), Word(100)),
            Join(start, Word(0), Word(0), Word(0)), Join(start, Word(0), Word(0), Word(0xffffffff)) })
        {
            t = new VideoTiming();
            Send(t, bad, 10);
            Send(t, stream, 20);
            Check(!t.Valid && t.Frames == 0 && !t.Jittery && t.DelayMs == 0, "stop after invalid header");
        }
        Console.WriteLine("PASS malformed codec, session and payload sizes stop timing only");
    }
}
