using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Hotspot
{
    internal static class Profiler
    {
        public static int MainThreadId;

        public static readonly List<Probe> Touched = new List<Probe>();

        private static readonly Dictionary<string, Probe> Probes = new Dictionary<string, Probe>();

        public static readonly Stopwatch Since = new Stopwatch();

        public static IEnumerable<Probe> All => Probes.Values;

        public static Probe Get(ProbeKind kind, string owner, string what)
        {
            string key = (int)kind + "|" + owner + "|" + what;
            if (!Probes.TryGetValue(key, out Probe probe))
            {
                probe = new Probe(kind, owner, what);
                Probes.Add(key, probe);
            }

            return probe;
        }

        public static void Drop(Func<Probe, bool> match)
        {
            foreach (string key in Probes.Where(p => match(p.Value)).Select(p => p.Key).ToList())
                Probes.Remove(key);
        }

        public static void Reset()
        {
            foreach (Probe probe in Probes.Values)
                probe.Reset();

            Owners.Forget();
            Frames.Reset();
            Spikes.Clear();
            Since.Restart();
            Report.MarkReset();
        }

        public static double Seconds => Math.Max(Since.Elapsed.TotalSeconds, 0.001);

        // Main thread time per second of real time, summed per plugin. Own time only, so a
        // handler that calls another plugin's patched method doesn't count that time twice.
        public static List<KeyValuePair<string, double>> ByOwner()
        {
            return Probes.Values
                .GroupBy(p => p.Owner)
                .Select(g => new KeyValuePair<string, double>(g.Key, g.Sum(p => p.SelfMs) / Seconds))
                .OrderByDescending(p => p.Value)
                .ToList();
        }
    }
}
