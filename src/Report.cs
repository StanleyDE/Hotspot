using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using Hotspot.Probes;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace Hotspot
{
    internal static class Report
    {
        internal sealed class ProbeSnapshot
        {
            public string Owner;
            public string What;
            public long Calls;
            public double TotalMs;
            public double InsideMs;
            public double MaxMs;

            public double SelfMs => TotalMs - InsideMs;
            public long HeapBytes;
            public long Errors;
            public long OffThreadCalls;
        }

        internal sealed class SpikeSnapshot
        {
            public DateTime At;
            public double FrameMs;
            public double MeasuredMs;
            public double BudgetMs;
            public int Players;
            public bool Gc;
            public long AllocatedBytes;
            public string Live;
            public List<string> Top = new List<string>();
        }

        internal sealed class Snapshot
        {
            public DateTime At;
            public string GameVersion;
            public string LabApiVersion;
            public double Seconds;
            public int Players;
            public int TargetFrameRate;
            public int FramesFilled;
            public double AvgMs;
            public double P95Ms;
            public double P99Ms;
            public double WorstMs;
            public long SlowFrames;
            public long AllocatedBytes;
            public long ManagedMemoryBytes;
            public int GcCollections;
            public double GcPerMinute;
            public int EventHandlers;
            public int TimedMethods;
            public string Live;
            public string Entities;
            public List<ProbeSnapshot> Probes = new List<ProbeSnapshot>();
            public List<SpikeSnapshot> Spikes = new List<SpikeSnapshot>();
            public List<TimelineBucket> Timeline = new List<TimelineBucket>();
            public List<KeyValuePair<string, List<string>>> Patches = new List<KeyValuePair<string, List<string>>>();
        }

        private static readonly ConcurrentQueue<string> Finished = new ConcurrentQueue<string>();

        public static bool TryTakeMessage(out string message) => Finished.TryDequeue(out message);
        public static string Status()
        {
            double avg = Frames.RecentAverage();
            double tps = avg > 0 ? 1000 / avg : 0;
            StringBuilder sb = new StringBuilder();

            sb.AppendLine(Verdict(tps));
            sb.AppendLine();
            sb.AppendLine($"Measuring for {Duration(Profiler.Seconds)}. {Player.Count} players.");
            sb.AppendLine($"Tick rate {tps:0.0} of {Application.targetFrameRate} ({Frames.Filled} frames in the last minute)");
            sb.AppendLine($"Frame time avg {avg:0.00} ms, p95 {Frames.RecentPercentile(0.95):0.00} ms, p99 {Frames.RecentPercentile(0.99):0.00} ms, worst ever {Frames.WorstMs:0} ms");
            sb.AppendLine($"Spikes over the threshold: {Frames.Slow}");
            sb.AppendLine($"Managed memory {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {GC.CollectionCount(0)} garbage collections since start");
            sb.AppendLine($"Heap grows by about {Frames.AllocatedBytes / Profiler.Seconds / 1024:0} KB/s, {GcPerMinute():0.#} collections per minute");
            sb.AppendLine($"Watching {EventProbe.HandlerCount} event handlers{(MethodProbe.Count > 0 ? $" and {MethodProbe.Count} methods" : string.Empty)}");
            sb.AppendLine("Live: " + Census.Line(Census.Take()));

            List<KeyValuePair<string, double>> owners = Profiler.ByOwner();
            if (owners.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Main thread time per second, by plugin:");
                foreach (KeyValuePair<string, double> owner in owners.Take(8))
                    sb.AppendLine($"  {owner.Value,7:0.00} ms/s  {owner.Key}");
            }

            List<Probe> heaviest = Profiler.All.Where(p => p.Calls > 0).OrderByDescending(p => p.SelfTicks).Take(3).ToList();
            if (heaviest.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Heaviest single things:");
                foreach (Probe p in heaviest)
                    sb.AppendLine($"  {p.SelfMs / Profiler.Seconds,7:0.00} ms/s, max {p.MaxMs:0.0} ms  {p.Owner}  {p.What}");
            }

            sb.AppendLine();
            sb.AppendLine("More: hotspot spikes, hotspot top, hotspot entities, hotspot help");

            return sb.ToString().TrimEnd();
        }

        // One line an admin can act on without reading the rest.
        private static string Verdict(double tps)
        {
            int target = Application.targetFrameRate;
            Spike last = Spikes.Newest.FirstOrDefault();
            string culprit = last != null && last.Top.Count > 0 ? Culprit(last.Top[0]) : null;

            if (Frames.Filled >= 60 && target > 0 && tps < target * 0.95)
                return $"Lagging: the server makes {tps:0.0} of {target} ticks a second." + (culprit != null ? $" The last slow frame was mostly {culprit}." : string.Empty);

            if (last != null && (DateTime.Now - last.At).TotalMinutes < 5)
                return $"Stuttering: {Frames.Slow} slow frame{(Frames.Slow == 1 ? string.Empty : "s")} since measuring started, the last at {last.At:HH:mm:ss} ({last.FrameMs:0} ms)." + (culprit != null ? $" Mostly {culprit}." : " Nothing Hotspot times ran in it, see 'hotspot spikes'.");

            return "Running smoothly.";
        }

        // "80.6 ms  HotspotLab  ServerEvents..." -> "HotspotLab (ServerEvents...)"
        private static string Culprit(string line)
        {
            string[] parts = line.Split(new[] { "  " }, 3, StringSplitOptions.None);
            return parts.Length == 3 ? $"{parts[1]} ({parts[2]})" : line;
        }

        public static string Top(int count, string owner, TopOrder order)
        {
            return FormatTop(Profiler.All.Select(Snap).ToList(), Profiler.Seconds, count, order, owner);
        }

        private static ProbeSnapshot Snap(Probe p) => new ProbeSnapshot
        {
            Owner = p.Owner,
            What = p.What,
            Calls = p.Calls,
            TotalMs = p.TotalMs,
            InsideMs = p.InsideMs,
            MaxMs = p.MaxMs,
            HeapBytes = p.HeapBytes,
            Errors = p.Errors,
            OffThreadCalls = p.OffThreadCalls,
        };

        private static int _gcAtReset;

        public static void MarkReset() => _gcAtReset = GC.CollectionCount(0);

        private static double GcPerMinute() => (GC.CollectionCount(0) - _gcAtReset) / Profiler.Seconds * 60;

        public static string SpikeList(int count) => FormatSpikes(Spikes.Newest.Take(count).Select(Snap).ToList(), MethodProbe.Count);

        private static SpikeSnapshot Snap(Spike s) => new SpikeSnapshot
        {
            At = s.At,
            FrameMs = s.FrameMs,
            MeasuredMs = s.MeasuredMs,
            BudgetMs = s.BudgetMs,
            Players = s.Players,
            Gc = s.Gc,
            AllocatedBytes = s.AllocatedBytes,
            Live = s.Live,
            Top = new List<string>(s.Top),
        };

        // Which plugin patches which game method. Patches on methods that run every frame
        // are the usual suspects when the time isn't in events or coroutines.
        public static string Patches(string filter) => FormatPatches(CollectPatches(), filter);

        private static List<KeyValuePair<string, List<string>>> CollectPatches()
        {
            Dictionary<string, List<string>> byOwner = new Dictionary<string, List<string>>();
            foreach (MethodBase method in Harmony.GetAllPatchedMethods())
            {
                HarmonyLib.Patches info = Harmony.GetPatchInfo(method);
                if (info == null)
                    continue;

                string target = (method.DeclaringType == null ? "?" : method.DeclaringType.Name) + "." + method.Name;
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                {
                    string owner = Owners.Of(patch.PatchMethod);
                    if (!byOwner.TryGetValue(owner, out List<string> targets))
                        byOwner[owner] = targets = new List<string>();

                    string entry = target + " (" + Kind(info, patch) + ")";
                    if (!targets.Contains(entry))
                        targets.Add(entry);
                }
            }

            return byOwner.OrderByDescending(p => p.Value.Count).ToList();
        }

        private static string FormatPatches(List<KeyValuePair<string, List<string>>> byOwner, string filter)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, List<string>> pair in byOwner)
            {
                if (!string.IsNullOrEmpty(filter) && pair.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                sb.AppendLine($"{pair.Key}: {pair.Value.Count} patches");
                foreach (string target in pair.Value.OrderBy(t => t))
                    sb.AppendLine("    " + target);
            }

            return sb.Length == 0 ? "No Harmony patches found." : sb.ToString().TrimEnd();
        }

        private static string Kind(HarmonyLib.Patches info, Patch patch)
        {
            if (info.Prefixes.Contains(patch))
                return "prefix";
            if (info.Postfixes.Contains(patch))
                return "postfix";
            if (info.Transpilers.Contains(patch))
                return "transpiler";
            return "finalizer";
        }

        public static void WriteInBackground(DirectoryInfo folder, string label = "Report")
        {
            WriteInBackground(folder, Capture(), label);
        }

        internal static void WriteInBackground(DirectoryInfo folder, Snapshot snapshot, string label = "Report")
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string path = Write(folder, snapshot, Threads.Sample(40));
                    Finished.Enqueue($"{label} written to {path}");
                }
                catch (Exception e)
                {
                    Finished.Enqueue($"[error] Couldn't write the {label.ToLowerInvariant()}: {e.Message}");
                }
            });
        }

        internal static Snapshot Capture()
        {
            Snapshot snapshot = new Snapshot
            {
                At = DateTime.Now,
                GameVersion = GameCore.Version.VersionString,
                LabApiVersion = LabApi.Features.LabApiProperties.CurrentVersion.ToString(),
                Seconds = Profiler.Seconds,
                Players = Player.Count,
                TargetFrameRate = Application.targetFrameRate,
                FramesFilled = Frames.Filled,
                AvgMs = Frames.RecentAverage(),
                P95Ms = Frames.RecentPercentile(0.95),
                P99Ms = Frames.RecentPercentile(0.99),
                WorstMs = Frames.WorstMs,
                SlowFrames = Frames.Slow,
                AllocatedBytes = Frames.AllocatedBytes,
                ManagedMemoryBytes = GC.GetTotalMemory(false),
                GcCollections = GC.CollectionCount(0),
                GcPerMinute = GcPerMinute(),
                EventHandlers = EventProbe.HandlerCount,
                TimedMethods = MethodProbe.Count,
                Live = Census.Line(Census.Take()),
                Entities = Census.Details(),
                Patches = CollectPatches(),
            };

            snapshot.Probes.AddRange(Profiler.All.Select(Snap));
            snapshot.Spikes.AddRange(Spikes.Newest.Select(Snap));
            snapshot.Timeline.AddRange(Hotspot.Timeline.Snapshot());
            return snapshot;
        }

        internal static string Write(DirectoryInfo folder, Snapshot snapshot, IEnumerable<string> threads)
        {
            string text = Format(snapshot, threads);
            folder.Create();
            string path = Path.Combine(folder.FullName, $"report-{snapshot.At:yyyy-MM-dd-HHmmss}.txt");
            File.WriteAllText(path, text);
            return path;
        }

        internal static string Format(Snapshot snapshot, IEnumerable<string> threads)
        {
            double seconds = Math.Max(snapshot.Seconds, 0.001);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Hotspot report, {snapshot.At:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Game {snapshot.GameVersion}, LabAPI {snapshot.LabApiVersion}");
            sb.AppendLine();
            sb.AppendLine(FormatStatus(snapshot, seconds));
            sb.AppendLine();
            sb.AppendLine(FormatTop(snapshot.Probes, seconds, 50));
            sb.AppendLine();
            sb.AppendLine("Spikes, newest first:");
            sb.AppendLine(FormatSpikes(snapshot.Spikes, snapshot.TimedMethods));
            if (snapshot.Timeline != null && snapshot.Timeline.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Timeline ({Hotspot.Timeline.DefaultBucketSeconds} s buckets, oldest first):");
                sb.AppendLine(FormatTimeline(snapshot.Timeline));
            }
            if (!string.IsNullOrEmpty(snapshot.Entities))
            {
                sb.AppendLine();
                sb.AppendLine("Objects and coroutines:");
                sb.AppendLine(snapshot.Entities);
            }

            sb.AppendLine();
            sb.AppendLine("Harmony patches:");
            sb.AppendLine(FormatPatches(snapshot.Patches, null));
            sb.AppendLine();
            sb.AppendLine(string.Join(Environment.NewLine, threads));
            return sb.ToString();
        }

        private static string FormatStatus(Snapshot snapshot, double seconds)
        {
            double tps = snapshot.AvgMs > 0 ? 1000 / snapshot.AvgMs : 0;
            StringBuilder sb = new StringBuilder();

            sb.AppendLine(Verdict(snapshot, tps));
            sb.AppendLine();
            sb.AppendLine($"Measuring for {Duration(seconds)}. {snapshot.Players} players.");
            sb.AppendLine($"Tick rate {tps:0.0} of {snapshot.TargetFrameRate} ({snapshot.FramesFilled} frames in the last minute)");
            sb.AppendLine($"Frame time avg {snapshot.AvgMs:0.00} ms, p95 {snapshot.P95Ms:0.00} ms, p99 {snapshot.P99Ms:0.00} ms, worst ever {snapshot.WorstMs:0} ms");
            sb.AppendLine($"Spikes over the threshold: {snapshot.SlowFrames}");
            sb.AppendLine($"Managed memory {snapshot.ManagedMemoryBytes / (1024 * 1024)} MB, {snapshot.GcCollections} garbage collections since start");
            sb.AppendLine($"Heap grows by about {snapshot.AllocatedBytes / seconds / 1024:0} KB/s, {snapshot.GcPerMinute:0.#} collections per minute");
            sb.AppendLine($"Watching {snapshot.EventHandlers} event handlers{(snapshot.TimedMethods > 0 ? $" and {snapshot.TimedMethods} methods" : string.Empty)}");
            if (!string.IsNullOrEmpty(snapshot.Live))
                sb.AppendLine("Live: " + snapshot.Live);

            List<KeyValuePair<string, double>> owners = snapshot.Probes
                .GroupBy(p => p.Owner)
                .Select(g => new KeyValuePair<string, double>(g.Key, g.Sum(p => p.SelfMs) / seconds))
                .OrderByDescending(p => p.Value)
                .ToList();
            if (owners.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Main thread time per second, by plugin:");
                foreach (KeyValuePair<string, double> owner in owners.Take(8))
                    sb.AppendLine($"  {owner.Value,7:0.00} ms/s  {owner.Key}");
            }

            List<ProbeSnapshot> heaviest = snapshot.Probes.Where(p => p.Calls > 0).OrderByDescending(p => p.SelfMs).Take(3).ToList();
            if (heaviest.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Heaviest single things:");
                foreach (ProbeSnapshot p in heaviest)
                    sb.AppendLine($"  {p.SelfMs / seconds,7:0.00} ms/s, max {p.MaxMs:0.0} ms  {p.Owner}  {p.What}");
            }

            sb.AppendLine();
            sb.AppendLine("More: hotspot spikes, hotspot top, hotspot entities, hotspot help");

            return sb.ToString().TrimEnd();
        }

        private static string Verdict(Snapshot snapshot, double tps)
        {
            int target = snapshot.TargetFrameRate;
            SpikeSnapshot last = snapshot.Spikes.FirstOrDefault();
            string culprit = last != null && last.Top.Count > 0 ? Culprit(last.Top[0]) : null;

            if (snapshot.FramesFilled >= 60 && target > 0 && tps < target * 0.95)
                return $"Lagging: the server makes {tps:0.0} of {target} ticks a second." + (culprit != null ? $" The last slow frame was mostly {culprit}." : string.Empty);

            if (last != null && (snapshot.At - last.At).TotalMinutes < 5)
                return $"Stuttering: {snapshot.SlowFrames} slow frame{(snapshot.SlowFrames == 1 ? string.Empty : "s")} since measuring started, the last at {last.At:HH:mm:ss} ({last.FrameMs:0} ms)." + (culprit != null ? $" Mostly {culprit}." : " Nothing Hotspot times ran in it, see 'hotspot spikes'.");

            return "Running smoothly.";
        }

        internal static string FormatTop(List<ProbeSnapshot> probes, double seconds, int count, TopOrder order = TopOrder.Time, string owner = null)
        {
            IEnumerable<ProbeSnapshot> measured = probes.Where(p => p.Calls > 0 || p.OffThreadCalls > 0);
            if (!string.IsNullOrEmpty(owner))
                measured = measured.Where(p => p.Owner.IndexOf(owner, StringComparison.OrdinalIgnoreCase) >= 0);

            List<ProbeSnapshot> list = Sorted(measured, order).Take(count).ToList();
            if (list.Count == 0)
                return string.IsNullOrEmpty(owner) ? "Nothing measured yet." : $"Nothing measured for '{owner}' yet.";

            // ms/s and KB/s are the probe's own share; avg and max are whole calls.
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Most expensive over {Duration(seconds)}, by {OrderName(order)}:");
            sb.AppendLine("   ms/s    avg us   max ms     calls    KB/s  plugin / what");
            foreach (ProbeSnapshot p in list)
            {
                double avg = p.Calls > 0 ? p.TotalMs * 1000 / p.Calls : 0;
                sb.Append($"{p.SelfMs / seconds,7:0.00} {avg,9:0.0} {p.MaxMs,8:0.0} {p.Calls,9} {p.HeapBytes / seconds / 1024,7:0}  {p.Owner}  {p.What}");
                if (p.InsideMs / seconds >= 0.005)
                    sb.Append($"  [+{p.InsideMs / seconds:0.00} ms/s in timed calls inside]");
                if (p.Errors > 0)
                    sb.Append($"  [{p.Errors} errors]");
                if (p.OffThreadCalls > 0)
                    sb.Append($"  [{p.OffThreadCalls} calls off the main thread]");
                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }

        // Own time breaks ties, so equal counts still list the expensive thing first.
        private static IEnumerable<ProbeSnapshot> Sorted(IEnumerable<ProbeSnapshot> probes, TopOrder order)
        {
            switch (order)
            {
                case TopOrder.Max:
                    return probes.OrderByDescending(p => p.MaxMs).ThenByDescending(p => p.SelfMs);
                case TopOrder.Alloc:
                    return probes.OrderByDescending(p => p.HeapBytes).ThenByDescending(p => p.SelfMs);
                case TopOrder.Calls:
                    return probes.OrderByDescending(p => p.Calls).ThenByDescending(p => p.SelfMs);
                default:
                    return probes.OrderByDescending(p => p.SelfMs);
            }
        }

        private static string OrderName(TopOrder order)
        {
            switch (order)
            {
                case TopOrder.Max:
                    return "max ms";
                case TopOrder.Alloc:
                    return "KB/s";
                case TopOrder.Calls:
                    return "calls";
                default:
                    return "ms/s";
            }
        }

        internal const string DeepTip = "Tip: run 'hotspot deep on' to also time Harmony patches and Unity components.";

        internal static string FormatSpikes(List<SpikeSnapshot> spikes, int timedMethods)
        {
            if (spikes.Count == 0)
                return "No spikes yet.";

            StringBuilder sb = new StringBuilder();
            bool mostlyUnseen = false;
            foreach (SpikeSnapshot spike in spikes)
            {
                double unmeasured = Math.Max(0, spike.FrameMs - spike.MeasuredMs - spike.BudgetMs);
                // A collection's pause lands in the unseen part too, but deep timing can't show it.
                if (!spike.Gc && spike.FrameMs > 0 && unmeasured > spike.FrameMs * 0.5)
                    mostlyUnseen = true;

                sb.AppendLine($"{spike.At:HH:mm:ss}  {spike.FrameMs:0} ms, {spike.Players} players{(spike.Gc ? ", garbage collection ran" : string.Empty)}{(spike.AllocatedBytes > 0 ? $", {spike.AllocatedBytes / 1024} KB allocated" : string.Empty)}");
                foreach (string line in spike.Top)
                    sb.AppendLine("    " + line);
                sb.AppendLine($"    {unmeasured:0.0} ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)");
                if (!string.IsNullOrEmpty(spike.Live))
                    sb.AppendLine("    live: " + spike.Live);
            }

            // Once per list, and only while nothing is deep-timed: whoever has timed some methods
            // already knows the command, and 'deep on' would at most add the rest.
            if (mostlyUnseen && timedMethods == 0)
                sb.AppendLine(DeepTip);

            return sb.ToString().TrimEnd();
        }

        internal static string FormatTimeline(List<TimelineBucket> buckets)
        {
            if (buckets == null || buckets.Count == 0)
                return string.Empty;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("time      avg ms   max ms  players  gc  spikes");
            foreach (TimelineBucket b in buckets)
                sb.AppendLine($"{b.At:HH:mm:ss}  {b.AvgMs,6:0.00}  {b.MaxMs,7:0.0}  {b.Players,7}  {b.Gc,2}  {b.Spikes,6}");

            return sb.ToString().TrimEnd();
        }

        public static string Duration(double seconds)
        {
            TimeSpan span = TimeSpan.FromSeconds(seconds);
            if (span.TotalHours >= 1)
                return $"{(int)span.TotalHours} h {span.Minutes} min";
            if (span.TotalMinutes >= 1)
                return $"{span.Minutes} min {span.Seconds} s";
            return $"{span.Seconds} s";
        }
    }
}
