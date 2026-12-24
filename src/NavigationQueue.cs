using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

// One FIFO per viewer. A short burst of Back presses is intentional, but
// replaying old commands after a blocked wireless connection is not.
internal sealed class NavigationQueue
{
    struct Press
    {
        internal int Action, Generation;
        internal long Expires;
    }

    readonly Queue<Press> queue = new Queue<Press>();
    readonly string shell;
    readonly Func<long> now;
    readonly Func<string, Func<bool>, string> run;
    readonly Action<Action> schedule;
    int generation;
    bool running, closed;

    internal NavigationQueue(string serial, Func<long> now)
        : this(serial, now, PhoneLink.Navigate, action => Task.Run(action)) { }

    internal NavigationQueue(string serial, Func<long> now,
        Func<string, Func<bool>, string> run, Action<Action> schedule)
    {
        shell = "-s " + serial + " shell ";
        this.now = now;
        this.run = run;
        this.schedule = schedule;
    }

    internal void Send(int action)
    {
        lock (queue)
        {
            if (closed || action < 1 || action > 3) return;
            if (queue.Count >= 3) queue.Dequeue();
            queue.Enqueue(new Press { Action = action, Generation = generation, Expires = now() + 650 });
            if (running) return;
            running = true;
        }
        schedule(Drain);
    }

    internal void Cancel(bool close = false)
    {
        lock (queue)
        {
            closed |= close;
            ++generation;
            queue.Clear();
        }
    }

    bool Expired(Press p)
    {
        lock (queue) return p.Generation != generation || now() >= p.Expires;
    }

    void Drain()
    {
        while (true)
        {
            Press p;
            lock (queue)
            {
                if (queue.Count == 0) { running = false; return; }
                p = queue.Dequeue();
            }
            if (Expired(p)) continue;
            try
            {
                Func<bool> expired = () => Expired(p);
                string result = run(shell + "cmd accessibility call-system-action " + p.Action, expired);
                // An ambiguous timeout may already have been delivered to the phone.
                // Retry only on a definitive unsupported command response.
                if (!expired() && (result.IndexOf("unknown command", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    result.IndexOf("accessibility not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    result.IndexOf("cmd: not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    result.IndexOf("can't find service: accessibility", StringComparison.OrdinalIgnoreCase) >= 0))
                    run(shell + "input keyevent " + (p.Action == 1 ? 4 : p.Action == 2 ? 3 : 187), expired);
            }
            catch (Exception error) { Trace.WriteLine("Navigation: " + error.GetType().Name); }
        }
    }
}
