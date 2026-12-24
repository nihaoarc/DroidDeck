using System;
using System.Collections.Generic;

internal static class NavigationQueueTests
{
    const string Serial = "192.0.2.8:4321";
    const string ActionCommand = "cmd accessibility call-system-action ";
    const string Key = "input keyevent ";

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Navigation: " + message);
    }

    // Run exactly one scheduled callback at a time. The fake transport can
    // advance the clock or inject more clicks while a command is in flight.
    sealed class Pump
    {
        internal readonly NavigationQueue Queue;
        internal readonly Queue<Action> Workers = new Queue<Action>();
        internal long Now;
        internal Func<int, Func<bool>, string> Respond;
        readonly List<string> calls = new List<string>();

        internal Pump()
        {
            Queue = new NavigationQueue(Serial, () => Now, delegate(string command, Func<bool> expired)
            {
                calls.Add(command);
                return Respond == null ? "" : Respond(calls.Count, expired);
            }, Workers.Enqueue);
        }

        internal void Drain(params string[] expected)
        {
            Check(Workers.Count == 1 && calls.Count == 0, "schedule a single asynchronous consumer");
            Workers.Dequeue()();
            Check(Workers.Count == 0, "no second worker during delivery");
            Check(calls.Count == expected.Length, "unexpected commands: " + String.Join(", ", calls));
            for (int i = 0; i < expected.Length; ++i)
                Check(calls[i] == "-s " + Serial + " shell " + expected[i], "command order: " + calls[i]);
            calls.Clear();
        }
    }

    internal static void Run()
    {
        var p = new Pump();
        var q = p.Queue;
        q.Send(0);
        q.Send(4);
        Check(p.Workers.Count == 0, "reject unknown actions");
        q.Send(1);
        q.Send(1);
        q.Send(2);
        p.Drain(ActionCommand + 1, ActionCommand + 1, ActionCommand + 2);
        p.Respond = (n, expired) =>
        {
            if (n == 1) { q.Send(1); q.Send(2); q.Send(3); q.Send(1); }
            return "";
        };
        q.Send(3);
        p.Drain(ActionCommand + 3, ActionCommand + 2, ActionCommand + 3, ActionCommand + 1);
        Console.WriteLine("PASS single navigation consumer, repeated clicks, FIFO and three pending actions");

        p.Respond = null;
        q.Send(1);
        p.Now = 1;
        q.Send(2);
        p.Now = 650;
        p.Drain(ActionCommand + 2); // Exactly 650 ms expires. 649 ms is still valid.
        bool stale = false;
        p.Respond = (n, expired) =>
        {
            if (n != 1) return "";
            p.Now += 650;
            stale = expired();
            q.Send(3);
            return "Unknown command";
        };
        q.Send(1);
        q.Send(2);
        p.Drain(ActionCommand + 1, ActionCommand + 3);
        Check(stale, "blocked command expires, no fallback or replay of stale clicks");
        Console.WriteLine("PASS navigation deadlines before and during dispatch, fresh click after stall");

        p.Respond = null;
        q.Send(3);
        q.Cancel();
        p.Drain();
        bool canceled = false;
        p.Respond = (n, expired) =>
        {
            if (n != 1) return "";
            q.Cancel();
            canceled = expired();
            q.Send(2);
            return "not found";
        };
        q.Send(1);
        q.Send(3);
        p.Drain(ActionCommand + 1, ActionCommand + 2);
        Check(canceled, "cancel invalidates in-flight press and drops old generation");
        p.Respond = (n, expired) =>
        {
            q.Cancel(true);
            canceled = expired();
            return "Unknown command";
        };
        canceled = false;
        q.Send(2);
        q.Send(3);
        p.Drain(ActionCommand + 2);
        q.Cancel();
        q.Send(1);
        Check(canceled && p.Workers.Count == 0, "closure cannot be undone by cancellation or new clicks");
        Console.WriteLine("PASS navigation cancellation, reuse, in-flight invalidation and permanent close");

        p = new Pump();
        q = p.Queue;
        p.Respond = (n, expired) => n == 3 ? "cmd: accessibility NOT FOUND" : "UNKNOWN COMMAND";
        q.Send(1);
        q.Send(2);
        q.Send(3);
        p.Drain(ActionCommand + 1, Key + 4, ActionCommand + 2, Key + 3, ActionCommand + 3, Key + 187);
        p.Respond = (n, expired) => "adb: device 'offline' not found";
        q.Send(1);
        p.Drain(ActionCommand + 1);
        p.Respond = (n, expired) =>
        {
            if (n == 1) return "ADB timeout";
            if (n == 2) throw new TimeoutException();
            return "Permission denied";
        };
        q.Send(1);
        q.Send(2);
        q.Send(3);
        p.Drain(ActionCommand + 1, ActionCommand + 2, ActionCommand + 3);
        p.Respond = (n, expired) =>
        {
            if (n == 2) throw new InvalidOperationException("simulated fallback failure");
            return n == 1 ? "unknown command" : "";
        };
        q.Send(2);
        q.Send(1);
        p.Drain(ActionCommand + 2, Key + 3, ActionCommand + 1);
        Console.WriteLine("PASS keyevent fallbacks, no timeout retry and continued delivery after exceptions");
    }
}
