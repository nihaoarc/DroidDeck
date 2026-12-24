using System;
using System.Collections.Generic;
using System.Threading;

// One writer drains this queue. Producers never wait for space or perform I/O.
internal sealed class TouchFrames
{
    internal const int Capacity = 128;
    private readonly LinkedList<string> pending = new LinkedList<string>();
    private readonly LinkedListNode<string>[] moves = new LinkedListNode<string>[TouchBridge.SlotCount];
    private bool closed;

    internal bool TryAdd(string frame, int moveSlot = -1)
    {
        lock (pending)
        {
            if (closed) return false;
            if (moveSlot >= 0)
            {
                var previous = moves[moveSlot];
                if (previous != null && previous.List == pending)
                {
                    // Keep the relative order of the latest moves, e.g. A B A -> B A.
                    pending.Remove(previous);
                    previous.Value = frame;
                    pending.AddLast(previous);
                    return true;
                }
            }
            if (pending.Count == Capacity)
            {
                // No replaceable move. Never drop a boundary and resume mid-gesture.
                Complete(true);
                return false;
            }
            var node = pending.AddLast(frame);
            if (moveSlot >= 0) moves[moveSlot] = node;
            else Array.Clear(moves, 0, moves.Length); // Registration, DOWN, UP or release-all.
            Monitor.Pulse(pending);
            return true;
        }
    }

    internal string Take()
    {
        lock (pending)
        {
            while (!closed && pending.Count == 0) Monitor.Wait(pending);
            if (pending.Count == 0) return null;
            string frame = pending.First.Value;
            pending.RemoveFirst();
            return frame;
        }
    }

    internal void Complete(bool abort)
    {
        lock (pending)
        {
            closed = true;
            Array.Clear(moves, 0, moves.Length);
            if (abort) pending.Clear();
            Monitor.PulseAll(pending);
        }
    }
}
