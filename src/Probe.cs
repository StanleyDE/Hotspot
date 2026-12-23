using System.Diagnostics;
using System.Threading;

namespace Hotspot
{
    internal enum ProbeKind
    {
        Event,
        Coroutine,
        Method,
    }

    // One measured thing: a single event handler or one kind of coroutine.
    internal sealed class Probe
    {
        public static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        public Probe(ProbeKind kind, string owner, string what)
        {
            Kind = kind;
            Owner = owner;
            What = what;
        }

        public ProbeKind Kind { get; }

        public string Owner { get; }

        public string What { get; }

        public long Calls;

        // Whole calls, including timed calls that ran inside them.
        public long Ticks;

        // The part of Ticks spent in other timed calls (a deep-timed patch inside a handler).
        public long InsideTicks;

        public long MaxTicks;

        public long Errors;

        // Allocations of this probe's own code, without those of timed calls inside it.
        public long HeapBytes;

        // Own time in the frame that is currently running. The frame clock reads and clears it.
        public long FrameTicks;

        public bool TouchedThisFrame;

        public long SelfTicks => Ticks - InsideTicks;

        public double TotalMs => Ticks * TicksToMs;

        public double SelfMs => SelfTicks * TicksToMs;

        public double InsideMs => InsideTicks * TicksToMs;

        public double MaxMs => MaxTicks * TicksToMs;

        // Calls that came from a thread other than the main one. LabAPI and the game aren't
        // thread safe, so anything counted here is a bug in whoever raised the event.
        public long OffThreadCalls;

        // Off the main thread a call is only counted. Exit must follow only when this is true.
        public bool Enter(long start)
        {
            if (Thread.CurrentThread.ManagedThreadId != Profiler.MainThreadId)
            {
                Interlocked.Increment(ref OffThreadCalls);
                return false;
            }

            CallStack.Push(this, start);
            return true;
        }

        // allocBefore comes from Alloc.Mark: per-thread allocations where the runtime has them,
        // otherwise heap growth.
        public void Exit(long ticks, long allocBefore)
        {
            long bytes = Alloc.Delta(allocBefore);
            (long insideTicks, long insideBytes) = CallStack.Pop(ticks, bytes);
            if (Trace.Recording)
                Trace.Add(this, ticks);

            if (Profiler.StillPaused())
                return;

            Calls++;
            Ticks += ticks;
            InsideTicks += insideTicks;
            if (ticks > MaxTicks)
                MaxTicks = ticks;
            if (bytes > insideBytes)
                HeapBytes += bytes - insideBytes;

            FrameTicks += ticks - insideTicks;
            if (!TouchedThisFrame)
            {
                TouchedThisFrame = true;
                Profiler.Touched.Add(this);
            }
        }

        public void Reset()
        {
            Calls = 0;
            Ticks = 0;
            InsideTicks = 0;
            MaxTicks = 0;
            Errors = 0;
            HeapBytes = 0;
            OffThreadCalls = 0;
        }
    }
}
