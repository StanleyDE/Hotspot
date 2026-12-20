using System;
using System.Collections.Generic;
using System.Diagnostics;
using LabApi.Events;
using MEC;

namespace HotspotLab
{
    internal static class Bench
    {
        // k handlers on a private LabEvent, raised n times. With Hotspot loaded each handler
        // is wrapped, so the difference to a run without Hotspot is the wrapper cost.
        public static string Events(int n, int k)
        {
            LabEvent<EventArgs> ev = new LabEvent<EventArgs>();
            int hits = 0;
            for (int i = 0; i < k; i++)
                ev += _ => hits++;

            for (int i = 0; i < 1000; i++)
                ev.Invoke(EventArgs.Empty);

            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < n; i++)
                ev.Invoke(EventArgs.Empty);
            sw.Stop();

            double ns = sw.Elapsed.TotalMilliseconds * 1e6 / ((double)n * k);
            return $"[bench] {n} raises x {k} handlers: {sw.Elapsed.TotalMilliseconds:0.0} ms, {ns:0.0} ns per handler call";
        }

        public static string HeapRead(int n)
        {
            long sum = 0;
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i < n; i++)
                sum += GC.GetTotalMemory(false);
            sw.Stop();
            return $"[bench] GC.GetTotalMemory: {sw.Elapsed.TotalMilliseconds * 1e6 / n:0.0} ns per call ({sum % 7})";
        }

        public static string StartIdle(int m)
        {
            for (int i = 0; i < m; i++)
                Timing.RunCoroutine(Idle());

            return $"[bench] {m} idle coroutines running";
        }

        private static IEnumerator<float> Idle()
        {
            while (true)
                yield return Timing.WaitForOneFrame;
        }

        public static void MeasureCpu(float seconds)
        {
            Process p = Process.GetCurrentProcess();
            TimeSpan cpu = p.TotalProcessorTime;
            Stopwatch wall = Stopwatch.StartNew();
            Timing.CallDelayed(seconds, () =>
            {
                p.Refresh();
                double used = (p.TotalProcessorTime - cpu).TotalMilliseconds;
                LabApi.Features.Console.Logger.Info($"[bench] CPU {used / wall.Elapsed.TotalSeconds:0.0} ms per second over {wall.Elapsed.TotalSeconds:0.0} s");
            });
        }
    }
}
