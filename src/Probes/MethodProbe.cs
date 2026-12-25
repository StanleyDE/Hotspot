using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LabApi.Loader;
using UnityEngine;

namespace Hotspot.Probes
{
    // Times single methods with a Harmony prefix and finalizer. Used for the two things
    // events and coroutines don't cover: the patch methods other plugins add to the game,
    // and Update methods on components that plugins put into the scene.
    internal static class MethodProbe
    {
        private const string HarmonyId = "hotspot.methods";

        // Patched methods can run on any thread, so the finalizer reads a snapshot that is only
        // ever replaced, never changed in place.
        private static Dictionary<MethodBase, Probe> Timed = new Dictionary<MethodBase, Probe>();
        private static readonly string[] UnityLoops = { "Update", "LateUpdate", "FixedUpdate" };

        public static int Count => Timed.Count;

        // Returns how many methods were added and how long patching them took.
        public static string TimePatches()
        {
            List<(MethodBase Method, string What)> wanted = new List<(MethodBase, string)>();
            foreach (MethodBase target in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches info = Harmony.GetPatchInfo(target);
                if (info == null)
                    continue;

                string targetName = (target.DeclaringType == null ? "?" : target.DeclaringType.Name) + "." + target.Name;
                Add(wanted, info.Prefixes, "prefix", targetName);
                Add(wanted, info.Postfixes, "postfix", targetName);
                Add(wanted, info.Finalizers, "finalizer", targetName);
            }

            return Patch(wanted, "patch methods");
        }

        // Shared libraries from dependencies/ (hint frameworks, audio players) run their own
        // components too, so they're included. A filter keeps it to matching plugins or libraries.
        public static string TimeComponents(string filter = null)
        {
            Assembly self = typeof(MethodProbe).Assembly;
            List<(MethodBase Method, string What)> wanted = new List<(MethodBase, string)>();

            foreach (Assembly assembly in PluginLoader.Plugins.Values.Concat(PluginLoader.Dependencies)
                .Concat(Exiled.Plugins().Keys).Concat(Exiled.Dependencies()).Distinct())
            {
                if (assembly == self || assembly == typeof(Harmony).Assembly)
                    continue;

                if (!string.IsNullOrEmpty(filter) && Owners.Of(assembly).IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                foreach (Type type in SafeTypes(assembly))
                {
                    if (!typeof(MonoBehaviour).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
                        continue;

                    foreach (string loop in UnityLoops)
                    {
                        MethodInfo method = type.GetMethod(loop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                        if (method != null)
                            wanted.Add((method, Owners.Readable(type) + "." + loop));
                    }
                }
            }

            return Patch(wanted, "component update methods");
        }

        public static void Stop()
        {
            new Harmony(HarmonyId).UnpatchAll(HarmonyId);
            Timed = new Dictionary<MethodBase, Probe>();
        }

        private static void Add(List<(MethodBase, string)> wanted, IEnumerable<HarmonyLib.Patch> patches, string kind, string target)
        {
            foreach (HarmonyLib.Patch patch in patches)
            {
                MethodInfo method = patch.PatchMethod;
                if (method == null || method.ContainsGenericParameters || method.DeclaringType?.Assembly == typeof(MethodProbe).Assembly)
                    continue;

                wanted.Add((method, $"{kind} on {target} ({Owners.Readable(method.DeclaringType)}.{method.Name})"));
            }
        }

        private static string Patch(List<(MethodBase Method, string What)> wanted, string label)
        {
            Harmony harmony = new Harmony(HarmonyId);
            HarmonyMethod before = new HarmonyMethod(typeof(MethodProbe), nameof(Before));
            HarmonyMethod after = new HarmonyMethod(typeof(MethodProbe), nameof(After));

            Stopwatch sw = Stopwatch.StartNew();
            int added = 0;
            int failed = 0;
            foreach ((MethodBase method, string what) in wanted)
            {
                if (Timed.ContainsKey(method))
                    continue;

                // Publish before patching: the patched method may run on another thread at once.
                Probe probe = Profiler.Get(ProbeKind.Method, Owners.Of(method.DeclaringType), what);
                Timed = new Dictionary<MethodBase, Probe>(Timed) { [method] = probe };
                try
                {
                    harmony.Patch(method, prefix: before, finalizer: after);
                    added++;
                }
                catch (Exception)
                {
                    Dictionary<MethodBase, Probe> without = new Dictionary<MethodBase, Probe>(Timed);
                    without.Remove(method);
                    Timed = without;
                    Profiler.Drop(p => ReferenceEquals(p, probe) && p.Calls == 0);
                    failed++;
                }
            }

            return $"Timing {added} {label} (patching took {sw.Elapsed.TotalMilliseconds:0} ms{(failed > 0 ? $", {failed} couldn't be patched" : string.Empty)}).";
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(t => t != null);
            }
        }

        private static void Before(out (Probe Probe, long Ticks, long Alloc) __state, MethodBase __originalMethod)
        {
            __state = default;
            if (!Timed.TryGetValue(__originalMethod, out Probe probe))
                return;

            long alloc = Alloc.Mark();
            long start = Stopwatch.GetTimestamp();
            if (probe.Enter(start))
                __state = (probe, start, alloc);
        }

        // If an earlier prefix threw, ours never ran and the state is empty. If a finalizer after
        // ours throws, Harmony runs every finalizer a second time, so the state is cleared once used.
        internal static void After(ref (Probe Probe, long Ticks, long Alloc) __state, Exception __exception)
        {
            Probe probe = __state.Probe;
            if (probe == null)
                return;

            long ticks = Stopwatch.GetTimestamp() - __state.Ticks;
            long alloc = __state.Alloc;
            __state = default;

            if (__exception != null)
                probe.Errors++;

            probe.Exit(ticks, alloc);
        }
    }
}
