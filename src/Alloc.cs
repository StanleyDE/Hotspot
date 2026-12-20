using System;
using System.Reflection;

namespace Hotspot
{
    // GC.GetAllocatedBytesForCurrentThread isn't in .NET Framework 4.8, but Unity's Mono
    // has it. Whether it returns real numbers depends on the GC, so it's checked once.
    internal static class Alloc
    {
        private static readonly Func<long> Read = Find();

        public static bool Works { get; private set; }

        public static long Now => Works ? Read() : 0;

        public static long Mark() => Works ? Read() : GC.GetTotalMemory(false);

        public static long Delta(long before)
        {
            long grown = Mark() - before;
            return grown > 0 ? grown : 0;
        }

        // Fallback: how much the managed heap grew. A collection makes the heap shrink, so
        // only growth counts. Boehm rounds every object up to a size class, so this shows
        // the memory really taken, which is a bit more than what the code asked for.
        // GC.GetTotalMemory(false) costs about 7 ns, cheap enough to call around every handler.
        private static long _lastHeap;

        public static void ResetBaseline() => _lastHeap = GC.GetTotalMemory(false);

        public static long HeapGrowth()
        {
            long heap = GC.GetTotalMemory(false);
            long grown = heap - _lastHeap;
            _lastHeap = heap;
            return grown > 0 ? grown : 0;
        }

        public static void Check()
        {
            if (Read != null)
            {
                long before = Read();
                byte[] probe = new byte[64 * 1024];
                long after = Read();
                GC.KeepAlive(probe);
                Works = after - before >= probe.Length;
            }

            ResetBaseline();
        }

        private static Func<long> Find()
        {
            MethodInfo method = typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            return method == null ? null : (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), method);
        }
    }
}
