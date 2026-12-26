using System;
using System.Security.Cryptography;
using System.Windows.Threading;

internal interface IClipboardPort
{
    uint Sequence { get; }
    bool Start();
    void Stop();
    bool TryRead(uint expected, out string text);
    bool TryWrite(uint expected, string text);
}

// All clipboard I/O stays on the owning STA. The network thread only posts
// notifications and snapshots the sequence number, never clipboard contents.
internal sealed class ClipboardSync : IDisposable
{
    readonly IClipboardPort port;
    readonly Func<byte[], bool> send;
    readonly Func<bool> connected;
    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer retry = new DispatcherTimer(DispatcherPriority.Background);
    readonly object gate = new object();
    volatile bool active;
    string incoming, pending;
    uint arrival, observed, expected, sentAt;
    byte[] sentDigest;
    int attempts;

    internal ClipboardSync(IClipboardPort port, Func<byte[], bool> send, Func<bool> connected)
    {
        this.port = port;
        this.send = send;
        this.connected = connected;
        retry.Interval = TimeSpan.FromMilliseconds(40);
        retry.Tick += delegate { Pump(); };
    }

    internal bool Start()
    {
        if (active) return true;
        if (!port.Start()) return false;
        observed = port.Sequence; // Never export the clipboard at connect time.
        active = true;
        return true;
    }

    internal void LocalChanged()
    {
        if (!active) return;
        uint sequence = port.Sequence;
        if (sequence == observed) return;
        observed = sequence;
        Schedule(sequence, null);
    }

    // Coalesce bursts before dispatch. A phone event queued behind a more
    // recent Windows copy may not overwrite that newer local clipboard.
    internal void PhoneChanged(string text)
    {
        if (!active || String.IsNullOrEmpty(text)) return;
        lock (gate)
        {
            if (!active) return;
            bool scheduled = incoming != null;
            incoming = text;
            arrival = port.Sequence;
            if (!scheduled) dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Receive));
        }
    }

    void Receive()
    {
        string text;
        uint sequence;
        lock (gate)
        {
            text = incoming;
            incoming = null;
            sequence = arrival;
        }
        if (!active || text == null || sequence != port.Sequence) return;
        text = text.Replace("\r\n", "\n");
        if (sentDigest != null && sequence == sentAt)
        {
            // A late Android callback must not strip rich formats from
            // the original Windows clipboard. Keep only a digest.
            var frame = ClipboardFrames.Encode(text);
            if (frame == null) return;
            using (var hash = SHA256.Create())
                if (System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(
                    sentDigest, hash.ComputeHash(frame))) return;
        }
        observed = sequence;
        Schedule(sequence, text.Replace("\n", "\r\n"));
    }

    void Schedule(uint sequence, string text)
    {
        expected = sequence;
        pending = text;
        attempts = 0;
        retry.Interval = TimeSpan.FromMilliseconds(40);
        retry.Start();
    }

    internal void Pump()
    {
        if (!retry.IsEnabled) return;
        uint sequence = expected;
        string value = pending;
        bool done = true;
        if (active && connected() && port.Sequence == sequence)
        {
            if (value != null) done = port.TryWrite(sequence, value);
            else
            {
                string text;
                done = port.TryRead(sequence, out text);
                if (done && !String.IsNullOrEmpty(text) && active && sequence == port.Sequence)
                {
                    var frame = ClipboardFrames.Encode(text.Replace("\r\n", "\n"));
                    if (frame != null)
                    {
                        if (!send(frame))
                        {
                            // Keep only the sequence, never stale clipboard text.
                            // A newer copy or disposal supersedes this retry.
                            if (active && sequence == expected && pending == null)
                                retry.Interval = TimeSpan.FromMilliseconds(Math.Min(1000, retry.Interval.TotalMilliseconds * 2));
                            return;
                        }
                        sentAt = sequence;
                        using (var hash = SHA256.Create()) sentDigest = hash.ComputeHash(frame);
                    }
                }
            }
        }
        if (sequence == expected && value == pending && (done || ++attempts >= 12))
        {
            retry.Stop();
            pending = null;
        }
    }

    public void Dispose()
    {
        lock (gate) { active = false; incoming = null; }
        retry.Stop();
        pending = null;
        sentDigest = null;
        port.Stop();
    }
}
