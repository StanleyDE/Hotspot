using System;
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

        public long Ticks;

        public long MaxTicks;

        public long Errors;

        public long HeapBytes;

        // Work done in the frame that is currently running. The frame clock reads and clears it.
        public long FrameTicks;

        public bool TouchedThisFrame;

        public double TotalMs => Ticks * TicksToMs;

        public double MaxMs => MaxTicks * TicksToMs;

        // Calls that came from a thread other than the main one. LabAPI and the game aren't
        // thread safe, so anything counted here is a bug in whoever raised the event.
        public long OffThreadCalls;

        // The heap counter covers the whole process, so other threads' allocations count too
        // and a collection during the call hides some. Good enough to spot the big allocators.
        public void Add(long ticks, long heapBefore)
        {
            if (!OnMainThread())
                return;

            long grown = GC.GetTotalMemory(false) - heapBefore;
            if (grown > 0)
                HeapBytes += grown;

            Count(ticks);
        }

        public void Add(long ticks)
        {
            if (OnMainThread())
                Count(ticks);
        }

        private bool OnMainThread()
        {
            if (Thread.CurrentThread.ManagedThreadId == Profiler.MainThreadId)
                return true;

            Interlocked.Increment(ref OffThreadCalls);
            return false;
        }

        private void Count(long ticks)
        {
            Calls++;
            Ticks += ticks;
            if (ticks > MaxTicks)
                MaxTicks = ticks;

            FrameTicks += ticks;
            if (Trace.Recording)
                Trace.Add(this, ticks);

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
            MaxTicks = 0;
            Errors = 0;
            HeapBytes = 0;
            OffThreadCalls = 0;
        }
    }
}
