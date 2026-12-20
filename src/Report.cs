using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Hotspot.Probes;
using LabApi.Features.Wrappers;
using UnityEngine;

namespace Hotspot
{
    internal static class Report
    {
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

            List<KeyValuePair<string, double>> owners = Profiler.ByOwner();
            if (owners.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Main thread time per second, by plugin:");
                foreach (KeyValuePair<string, double> owner in owners.Take(8))
                    sb.AppendLine($"  {owner.Value,7:0.00} ms/s  {owner.Key}");
            }

            List<Probe> heaviest = Profiler.All.Where(p => p.Calls > 0).OrderByDescending(p => p.Ticks).Take(3).ToList();
            if (heaviest.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Heaviest single things:");
                foreach (Probe p in heaviest)
                    sb.AppendLine($"  {p.TotalMs / Profiler.Seconds,7:0.00} ms/s, max {p.MaxMs:0.0} ms  {p.Owner}  {p.What}");
            }

            sb.AppendLine();
            sb.AppendLine("More: hotspot spikes, hotspot top, hotspot help");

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

        public static string Top(int count, string owner)
        {
            IEnumerable<Probe> probes = Profiler.All.Where(p => p.Calls > 0 || p.OffThreadCalls > 0);
            if (!string.IsNullOrEmpty(owner))
                probes = probes.Where(p => p.Owner.IndexOf(owner, StringComparison.OrdinalIgnoreCase) >= 0);

            List<Probe> list = probes.OrderByDescending(p => p.Ticks).Take(count).ToList();
            if (list.Count == 0)
                return "Nothing measured yet.";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Most expensive over {Duration(Profiler.Seconds)}:");
            sb.AppendLine("   ms/s    avg us   max ms     calls    KB/s  plugin / what");
            foreach (Probe p in list)
            {
                double avg = p.Calls > 0 ? p.TotalMs * 1000 / p.Calls : 0;
                sb.Append($"{p.TotalMs / Profiler.Seconds,7:0.00} {avg,9:0.0} {p.MaxMs,8:0.0} {p.Calls,9} {p.HeapBytes / Profiler.Seconds / 1024,7:0}  {p.Owner}  {p.What}");
                if (p.Errors > 0)
                    sb.Append($"  [{p.Errors} errors]");
                if (p.OffThreadCalls > 0)
                    sb.Append($"  [{p.OffThreadCalls} calls off the main thread]");
                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }

        private static int _gcAtReset;

        public static void MarkReset() => _gcAtReset = GC.CollectionCount(0);

        private static double GcPerMinute() => (GC.CollectionCount(0) - _gcAtReset) / Profiler.Seconds * 60;

        public static string SpikeList(int count)
        {
            if (Spikes.Count == 0)
                return "No spikes yet.";

            StringBuilder sb = new StringBuilder();
            foreach (Spike spike in Spikes.Newest.Take(count))
            {
                // A normal frame already takes the whole budget, mostly waiting for the next tick.
                double unmeasured = Math.Max(0, spike.FrameMs - spike.MeasuredMs - spike.BudgetMs);
                sb.AppendLine($"{spike.At:HH:mm:ss}  {spike.FrameMs:0} ms, {spike.Players} players{(spike.Gc ? ", garbage collection ran" : string.Empty)}{(spike.AllocatedBytes > 0 ? $", {spike.AllocatedBytes / 1024} KB allocated" : string.Empty)}");
                foreach (string line in spike.Top)
                    sb.AppendLine("    " + line);
                sb.AppendLine($"    {unmeasured:0.0} ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)");
            }

            return sb.ToString().TrimEnd();
        }

        // Which plugin patches which game method. Patches on methods that run every frame
        // are the usual suspects when the time isn't in events or coroutines.
        public static string Patches(string filter)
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

            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, List<string>> pair in byOwner.OrderByDescending(p => p.Value.Count))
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

        public static string WriteFile(DirectoryInfo folder)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Hotspot report, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Game {GameCore.Version.VersionString}, LabAPI {LabApi.Features.LabApiProperties.CurrentVersion}");
            sb.AppendLine();
            sb.AppendLine(Status());
            sb.AppendLine();
            sb.AppendLine(Top(50, null));
            sb.AppendLine();
            sb.AppendLine("Spikes, newest first:");
            sb.AppendLine(SpikeList(int.MaxValue));
            sb.AppendLine();
            sb.AppendLine("Harmony patches:");
            sb.AppendLine(Patches(null));
            sb.AppendLine();
            sb.AppendLine(string.Join(Environment.NewLine, Threads.Sample(40)));

            folder.Create();
            string path = Path.Combine(folder.FullName, $"report-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt");
            File.WriteAllText(path, sb.ToString());
            return path;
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
