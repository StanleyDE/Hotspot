using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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
            public double TopMs;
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
            public string HotspotVersion;
            public double Seconds;
            public bool Paused;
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
            public string Network;
            public DateTime NetworkStarted;
            public List<ProbeSnapshot> Probes = new List<ProbeSnapshot>();
            public List<SpikeSnapshot> Spikes = new List<SpikeSnapshot>();
            public List<TimelineBucket> Timeline = new List<TimelineBucket>();
            public List<KeyValuePair<string, List<string>>> Patches = new List<KeyValuePair<string, List<string>>>();
        }

        private static readonly ConcurrentQueue<string> Finished = new ConcurrentQueue<string>();

        private const string PausedNote = "Paused: the server is empty and in idle mode.";

        // Idle mode lowers Unity's target to 1, but the frames in a report are from before that.
        private static int TargetRate => Profiler.Paused ? ServerStatic.ServerTickrate : Application.targetFrameRate;

        public static bool TryTakeMessage(out string message) => Finished.TryDequeue(out message);

        public static string Status()
        {
            double avg = Frames.RecentAverage();
            double tps = avg > 0 ? 1000 / avg : 0;
            StringBuilder sb = new StringBuilder();

            Spike last = Spikes.Newest.FirstOrDefault();
            sb.AppendLine(Verdict(tps, TargetRate, Frames.Filled, Frames.Slow, DateTime.Now, last == null ? null : Snap(last)));
            sb.AppendLine();
            sb.AppendLine($"Measuring for {Duration(Profiler.Seconds)}. {Player.Count} players.");
            if (Profiler.Paused)
                sb.AppendLine(PausedNote);
            sb.AppendLine($"Tick rate {tps:0.0} of {TargetRate} ({Frames.Filled} frames in the last minute)");
            sb.AppendLine($"Frame time avg {avg:0.00} ms, p95 {Frames.RecentPercentile(0.95):0.00} ms, p99 {Frames.RecentPercentile(0.99):0.00} ms, worst ever {Frames.WorstMs:0} ms");
            sb.AppendLine($"Spikes over the threshold: {Frames.Slow}");
            sb.AppendLine($"Managed memory {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {GC.CollectionCount(0)} garbage collections since start");
            sb.AppendLine($"Heap grows by about {Frames.AllocatedBytes / Profiler.Seconds / 1024:0} KB/s, {Profiler.GcPerMinute:0.#} collections per minute");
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
        internal static string Verdict(double tps, int target, int frames, long slow, DateTime now, SpikeSnapshot last)
        {
            bool blamed = last != null && HasCulprit(last);

            if (frames >= 60 && target > 0 && tps < target * 0.95)
                return $"Lagging: the server makes {tps:0.0} of {target} ticks a second." + (blamed ? $" The last slow frame was mostly {Culprit(last)}." : string.Empty);

            if (last != null && (now - last.At).TotalMinutes < 5)
            {
                return $"Stuttering: {slow} slow frame{(slow == 1 ? string.Empty : "s")} since measuring started, the last at {last.At:HH:mm:ss} ({last.FrameMs:0} ms). "
                    + (blamed ? $"Mostly {Culprit(last)}." : $"{NoCulprit(last)}, see 'hotspot spikes'.")
                    + (last.Gc ? " A garbage collection ran in that frame." : string.Empty);
            }

            return "Running smoothly.";
        }

        internal static string SpikeWarning(SpikeSnapshot spike)
        {
            string cause = NoCulprit(spike);
            cause = HasCulprit(spike) ? "biggest: " + spike.Top[0] : char.ToLowerInvariant(cause[0]) + cause.Substring(1);
            return $"Frame took {spike.FrameMs:0} ms ({spike.Players} players{(spike.Gc ? ", garbage collection ran" : string.Empty)}), {cause}. Run 'hotspot spikes' for details.";
        }

        // Something always tops the list, even in a frame the game itself held up for seconds.
        // It only gets the blame for at least half of the time over a normal frame, and only if
        // the other timed calls together took no longer.
        internal static bool HasCulprit(SpikeSnapshot spike)
        {
            return spike.TopMs > 0 && spike.TopMs * 2 >= Math.Max(Excess(spike), spike.MeasuredMs);
        }

        // With a threshold close to or below a normal frame there is hardly any time over it,
        // and the smallest call would fill half of that.
        private static double Excess(SpikeSnapshot spike) => Math.Max(spike.FrameMs - spike.BudgetMs, spike.FrameMs * 0.2);

        private static string NoCulprit(SpikeSnapshot spike)
        {
            if (spike.Top.Count == 0)
                return "Nothing Hotspot times ran in it";
            if (spike.MeasuredMs * 2 >= Excess(spike))
                return "No single call stands out";
            return Unseen(spike) * 2 > Excess(spike) ? "Mostly things Hotspot doesn't time" : "Barely longer than a normal frame";
        }

        private static double Unseen(SpikeSnapshot spike) => Math.Max(0, spike.FrameMs - spike.MeasuredMs - spike.BudgetMs);

        // "80.6 ms  HotspotLab  ServerEvents..." -> "HotspotLab (ServerEvents...), 80.6 ms"
        private static string Culprit(SpikeSnapshot spike)
        {
            string[] parts = spike.Top[0].Split(new[] { "  " }, 3, StringSplitOptions.None);
            return parts.Length == 3 ? $"{parts[1]} ({parts[2]}), {parts[0]}" : spike.Top[0];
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

        public static string SpikeList(int count) => FormatSpikes(Spikes.Newest.Take(count).Select(Snap).ToList(), MethodProbe.Count, DateTime.Now);

        internal static SpikeSnapshot Snap(Spike s) => new SpikeSnapshot
        {
            At = s.At,
            FrameMs = s.FrameMs,
            MeasuredMs = s.MeasuredMs,
            BudgetMs = s.BudgetMs,
            TopMs = s.TopMs,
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
                HotspotVersion = typeof(Report).Assembly.GetName().Version.ToString(3),
                Seconds = Profiler.Seconds,
                Paused = Profiler.Paused,
                Players = Player.Count,
                TargetFrameRate = TargetRate,
                FramesFilled = Frames.Filled,
                AvgMs = Frames.RecentAverage(),
                P95Ms = Frames.RecentPercentile(0.95),
                P99Ms = Frames.RecentPercentile(0.99),
                WorstMs = Frames.WorstMs,
                SlowFrames = Frames.Slow,
                AllocatedBytes = Frames.AllocatedBytes,
                ManagedMemoryBytes = GC.GetTotalMemory(false),
                GcCollections = GC.CollectionCount(0),
                GcPerMinute = Profiler.GcPerMinute,
                EventHandlers = EventProbe.HandlerCount,
                TimedMethods = MethodProbe.Count,
                Live = Census.Line(Census.Take()),
                Entities = Census.Details(),
                Network = NetworkCapture.HasData ? NetworkCapture.Summary(50) : null,
                NetworkStarted = NetworkCapture.Started,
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
            sb.AppendLine("Hotspot report, " + snapshot.At.ToString(DateAndTime, CultureInfo.InvariantCulture));
            sb.AppendLine($"Hotspot {snapshot.HotspotVersion}");
            sb.AppendLine($"Game {snapshot.GameVersion}, LabAPI {snapshot.LabApiVersion}");
            sb.AppendLine();
            sb.AppendLine(FormatStatus(snapshot, seconds));
            sb.AppendLine();
            sb.AppendLine(FormatTop(snapshot.Probes, seconds, 50));
            sb.AppendLine();
            sb.AppendLine("Spikes, newest first:");
            sb.AppendLine(FormatSpikes(snapshot.Spikes, snapshot.TimedMethods, snapshot.At));
            if (snapshot.Timeline != null && snapshot.Timeline.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Timeline ({Hotspot.Timeline.DefaultBucketSeconds} s buckets, oldest first):");
                sb.AppendLine(FormatTimeline(snapshot.Timeline, snapshot.At));
            }
            if (!string.IsNullOrEmpty(snapshot.Entities))
            {
                sb.AppendLine();
                sb.AppendLine("Objects and coroutines:");
                sb.AppendLine(snapshot.Entities);
            }

            if (!string.IsNullOrEmpty(snapshot.Network))
            {
                sb.AppendLine();
                sb.AppendLine($"Last network capture, started {Clock(snapshot.NetworkStarted, snapshot.At)}:");
                sb.AppendLine(snapshot.Network);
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

            sb.AppendLine(Verdict(tps, snapshot.TargetFrameRate, snapshot.FramesFilled, snapshot.SlowFrames, snapshot.At, snapshot.Spikes.FirstOrDefault()));
            sb.AppendLine();
            sb.AppendLine($"Measuring for {Duration(seconds)}. {snapshot.Players} players.");
            if (snapshot.Paused)
                sb.AppendLine(PausedNote);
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

        internal static string FormatTop(List<ProbeSnapshot> probes, double seconds, int count, TopOrder order = TopOrder.Time, string owner = null)
        {
            IEnumerable<ProbeSnapshot> measured = probes.Where(p => p.Calls > 0 || p.OffThreadCalls > 0 || p.Errors > 0);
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

        internal static string FormatSpikes(List<SpikeSnapshot> spikes, int timedMethods, DateTime now)
        {
            if (spikes.Count == 0)
                return "No spikes yet.";

            StringBuilder sb = new StringBuilder();
            bool mostlyUnseen = false;
            foreach (SpikeSnapshot spike in spikes)
            {
                double unmeasured = Unseen(spike);
                // A GC pause is unseen time too, but deep timing wouldn't explain it.
                if (!spike.Gc && spike.FrameMs > 0 && unmeasured > spike.FrameMs * 0.5)
                    mostlyUnseen = true;

                sb.AppendLine($"{Clock(spike.At, now)}  {spike.FrameMs:0} ms, {spike.Players} players{(spike.Gc ? ", garbage collection ran" : string.Empty)}{(spike.AllocatedBytes > 0 ? $", {spike.AllocatedBytes / 1024} KB allocated" : string.Empty)}");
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

        private const string TimeOnly = "HH:mm:ss";
        private const string DateAndTime = "yyyy-MM-dd HH:mm:ss";

        // An idling server adds no spikes or buckets, so the old ones can be from days ago.
        // Invariant because some cultures write 12.00.00, which the web viewer doesn't read.
        private static string Clock(DateTime at, DateTime now) => at.ToString(at.Date == now.Date ? TimeOnly : DateAndTime, CultureInfo.InvariantCulture);

        internal static string FormatTimeline(List<TimelineBucket> buckets, DateTime now)
        {
            if (buckets == null || buckets.Count == 0)
                return string.Empty;

            string time = buckets[0].At.Date == now.Date ? TimeOnly : DateAndTime;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("time".PadRight(time.Length) + "  avg ms   max ms  players  gc  spikes");
            foreach (TimelineBucket b in buckets)
                sb.AppendLine($"{b.At.ToString(time, CultureInfo.InvariantCulture)}  {b.AvgMs,6:0.00}  {b.MaxMs,7:0.0}  {b.Players,7}  {b.Gc,2}  {b.Spikes,6}");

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
