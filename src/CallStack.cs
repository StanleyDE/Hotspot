using System.Collections.Generic;
using System.Threading;

namespace Hotspot
{
    // Timed calls run inside each other: a handler that calls a deep-timed patch method, or a
    // coroutine step that raises an event. Each probe still sees its full time, but whatever
    // timed code ran inside it is handed back so frame and per-plugin sums count it only once.
    // Main thread only. The watchdog thread reads the open calls while the main thread hangs.
    internal static class CallStack
    {
        private const int Max = 64;

        private static readonly Probe[] Open = new Probe[Max];
        private static readonly long[] Started = new long[Max];
        private static readonly long[] InsideTicks = new long[Max];
        private static readonly long[] InsideBytes = new long[Max];
        private static int _depth;

        public static int Depth => Volatile.Read(ref _depth);

        public static void Push(Probe probe, long start)
        {
            int depth = _depth;
            if (depth < Max)
            {
                InsideTicks[depth] = 0;
                InsideBytes[depth] = 0;
                Started[depth] = start;
                Open[depth] = probe;
            }

            Volatile.Write(ref _depth, depth + 1);
        }

        // Returns the time and allocations of the timed calls that ran inside the one ending now.
        public static (long Ticks, long Bytes) Pop(long ticks, long bytes)
        {
            int depth = _depth - 1;
            if (depth < 0)
                return (0, 0);

            (long, long) inside = (0, 0);
            if (depth < Max)
            {
                inside = (InsideTicks[depth], InsideBytes[depth]);
                Open[depth] = null;
            }

            if (depth > 0 && depth <= Max)
            {
                InsideTicks[depth - 1] += ticks;
                InsideBytes[depth - 1] += bytes;
            }

            Volatile.Write(ref _depth, depth);
            return inside;
        }

        // Nothing timed is open between two frames. If something is, a call never ended
        // (a thread abort, say), and leaving it would charge every later call to it.
        public static void Clear()
        {
            for (int i = 0; i < Max; i++)
                Open[i] = null;

            Volatile.Write(ref _depth, 0);
        }

        // Outermost first. Safe to call from another thread, as long as the main thread is stuck.
        public static List<(Probe Probe, long Started)> Snapshot()
        {
            List<(Probe, long)> open = new List<(Probe, long)>();
            int depth = System.Math.Min(Depth, Max);
            for (int i = 0; i < depth; i++)
            {
                Probe probe = Volatile.Read(ref Open[i]);
                if (probe != null)
                    open.Add((probe, Started[i]));
            }

            return open;
        }
    }
}
