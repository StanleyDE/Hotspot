using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Hotspot.Probes;
using LabApi.Features.Wrappers;
using MEC;
using Mirror;

namespace Hotspot
{
    // Many slow servers aren't slow because of one expensive method but because something
    // piles up: ragdolls nobody cleans, pickups, toys, or coroutines a plugin starts every
    // round and never stops. Counting them is cheap and explains a growing "didn't see" share.
    internal static class Census
    {
        internal struct Counts
        {
            public int Networked;
            public int Ragdolls;
            public int Pickups;
            public int Toys;
            public int Coroutines;
        }

        // MEC keeps one array per update loop and only nulls a slot when a coroutine ends or is
        // killed, so the live ones are the non-null entries. Read on demand and once per spike,
        // which is a few hundred slots, small next to a frame that already took 50 ms.
        private static readonly FieldInfo Instances = typeof(Timing).GetField("ActiveInstances", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo[] Loops = typeof(Timing)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(IEnumerator<float>[]))
            .ToArray();

        private static Counts? _roundStart;

        public static bool CanCountCoroutines => Instances != null && Loops.Length > 0;

        public static Counts Take()
        {
            int coroutines = 0;
            foreach (IEnumerator<float> _ in Running())
                coroutines++;

            return new Counts
            {
                Networked = NetworkServer.spawned.Count,
                Ragdolls = Ragdoll.List.Count,
                Pickups = Pickup.List.Count,
                Toys = AdminToy.List.Count,
                Coroutines = coroutines,
            };
        }

        public static void MarkRoundStart() => _roundStart = Take();

        public static void ForgetRound() => _roundStart = null;

        public static string Line(Counts c) =>
            $"{c.Networked} networked objects, {c.Ragdolls} ragdolls, {c.Pickups} pickups, {c.Toys} toys" +
            (CanCountCoroutines ? $", {c.Coroutines} coroutines" : string.Empty);

        public static string Details()
        {
            Counts now = Take();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Right now" + (_roundStart.HasValue ? ", change since the round started in brackets:" : ":"));
            sb.AppendLine(Row("networked objects", now.Networked, _roundStart?.Networked));
            sb.AppendLine(Row("ragdolls", now.Ragdolls, _roundStart?.Ragdolls));
            sb.AppendLine(Row("pickups", now.Pickups, _roundStart?.Pickups));
            sb.AppendLine(Row("admin toys", now.Toys, _roundStart?.Toys));
            if (CanCountCoroutines)
                sb.AppendLine(Row("coroutines", now.Coroutines, _roundStart?.Coroutines));

            AppendGroups(sb, "Pickups by item:", Pickup.List.Select(p => p.Type.ToString()), 6);
            AppendGroups(sb, "Toys by kind:", AdminToy.List.Select(t => t.GetType().Name), 6);

            if (CanCountCoroutines)
            {
                List<(string Owner, string What)> running = Running().Select(CoroutineProbe.Describe).ToList();
                if (running.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Coroutines by plugin:");
                    foreach (IGrouping<string, (string Owner, string What)> owner in running.GroupBy(r => r.Owner).OrderByDescending(g => g.Count()).Take(10))
                    {
                        sb.AppendLine($"  {owner.Count(),6}  {owner.Key}");
                        foreach (IGrouping<string, (string Owner, string What)> what in owner.GroupBy(r => r.What).OrderByDescending(g => g.Count()).Take(3))
                            sb.AppendLine($"  {what.Count(),6}    {what.Key}");
                    }
                }
            }

            sb.AppendLine();
            sb.Append("A count that keeps growing over a round, or is higher every round, is usually a leak.");
            return sb.ToString();
        }

        private static string Row(string what, int now, int? atStart)
        {
            string change = atStart.HasValue ? $" ({now - atStart.Value:+0;-0;0})" : string.Empty;
            return $"  {now,6}{change,-8}  {what}";
        }

        private static void AppendGroups(StringBuilder sb, string title, IEnumerable<string> keys, int max)
        {
            List<IGrouping<string, string>> groups = keys.GroupBy(k => k).OrderByDescending(g => g.Count()).ToList();
            if (groups.Count == 0)
                return;

            sb.AppendLine();
            sb.AppendLine(title);
            foreach (IGrouping<string, string> group in groups.Take(max))
                sb.AppendLine($"  {group.Count(),6}  {group.Key}");
            if (groups.Count > max)
                sb.AppendLine($"  {groups.Skip(max).Sum(g => g.Count()),6}  other");
        }

        private static IEnumerable<IEnumerator<float>> Running()
        {
            if (!CanCountCoroutines || !(Instances.GetValue(null) is Timing[] instances))
                yield break;

            foreach (Timing timing in instances)
            {
                if (timing == null)
                    continue;

                foreach (FieldInfo loop in Loops)
                {
                    if (!(loop.GetValue(timing) is IEnumerator<float>[] slots))
                        continue;

                    foreach (IEnumerator<float> coroutine in slots)
                    {
                        if (coroutine != null)
                            yield return coroutine;
                    }
                }
            }
        }
    }
}
