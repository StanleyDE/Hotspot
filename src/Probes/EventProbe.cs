using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LabApi.Events;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins.Enums;

namespace Hotspot.Probes
{
    // Every handler a plugin adds to a LabAPI event is swapped for a small wrapper that
    // times the call. The wrapper is what sits in the event's list, so removing the
    // original handler has to be translated as well.
    internal sealed class EventProbe
    {
        private static readonly MethodInfo MakeGeneric = AccessTools.DeclaredMethod(typeof(EventProbe), nameof(Make));
        private static readonly MethodInfo MakePlain = AccessTools.DeclaredMethod(typeof(EventProbe), nameof(MakeNoArgs));
        private static readonly PropertyInfo SortedHandlers = AccessTools.DeclaredProperty(typeof(LabEvent), "SortedHandlers");

        private static readonly Dictionary<LabEvent, string> Names = new Dictionary<LabEvent, string>();
        private static readonly Dictionary<Delegate, Delegate> OriginalOf = new Dictionary<Delegate, Delegate>();
        private static readonly Dictionary<LabEvent, List<Delegate>> Wrapped = new Dictionary<LabEvent, List<Delegate>>();
        private static readonly object Sync = new object();

        private const string SelfTestName = "Hotspot self test";

        private static bool _running;

        private string _harmonyId;

        public void Enable() => Enable(true);

        // Tests can't touch the game's event classes, so they register their own events.
        internal static void Watch(LabEvent labEvent, string name) => Names[labEvent] = name;

        internal void Enable(bool findGameEvents)
        {
            if (SortedHandlers == null)
                throw new MissingMemberException(nameof(LabEvent), "SortedHandlers");

            if (findGameEvents)
                FindEvents();

            _harmonyId = "hotspot.events";
            Harmony harmony = new Harmony(_harmonyId);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LabEvent), "Add", new[] { typeof(Delegate), typeof(LoadPriority) }),
                prefix: new HarmonyMethod(typeof(EventProbe), nameof(AddPrefix)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LabEvent), "Remove", new[] { typeof(Delegate) }),
                prefix: new HarmonyMethod(typeof(EventProbe), nameof(RemovePrefix)));

            _running = true;
            SelfTest();

            foreach (LabEvent labEvent in Names.Keys)
                WrapExisting(labEvent);
        }

        public void Disable()
        {
            _running = false;
            if (_harmonyId != null)
                new Harmony(_harmonyId).UnpatchAll(_harmonyId);

            lock (Sync)
            {
                foreach (KeyValuePair<LabEvent, List<Delegate>> pair in Wrapped)
                {
                    foreach (List<Delegate> list in Lists(pair.Key))
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (list[i] != null && OriginalOf.TryGetValue(list[i], out Delegate original))
                                list[i] = original;
                        }
                    }
                }

                Wrapped.Clear();
                OriginalOf.Clear();
            }
        }

        public static int HandlerCount
        {
            get
            {
                lock (Sync)
                    return OriginalOf.Count + ExiledProbe.Count;
            }
        }

        // Without the handlers of the game, of libraries and of Hotspot itself.
        public static (int Handlers, int Plugins) CountOfPlugins()
        {
            lock (Sync)
            {
                HashSet<Assembly> plugins = new HashSet<Assembly>(PluginLoader.Plugins.Values.Concat(Exiled.Plugins().Keys));
                List<Assembly> assemblies = OriginalOf.Values.Select(h => h.Method.DeclaringType?.Assembly).Concat(ExiledProbe.Assemblies())
                    .Where(a => a != typeof(EventProbe).Assembly && plugins.Contains(a) && !Exiled.IsOwn(a)).ToList();
                return (assemblies.Count, assemblies.Distinct().Count());
            }
        }

        private static void FindEvents()
        {
            Names.Clear();
            foreach (Type type in typeof(LabEvent).Assembly.GetTypes())
            {
                if (type.Namespace != "LabApi.Events.Handlers")
                    continue;

                foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                {
                    if (typeof(LabEvent).IsAssignableFrom(field.FieldType) && field.GetValue(null) is LabEvent labEvent)
                        Names[labEvent] = type.Name + "." + field.Name;
                }
            }
        }

        // If Mono inlined Add or Remove into the generic overloads, the prefixes would never
        // run and unsubscribing would silently stop working. Catch that before touching
        // anyone else's handlers.
        private static void SelfTest()
        {
            LabEvent<EventArgs> test = new LabEvent<EventArgs>();
            Names[test] = SelfTestName;
            int hits = 0;
            LabEventHandler<EventArgs> handler = _ => hits++;

            test += handler;
            test.Invoke(EventArgs.Empty);
            bool wrapped;
            lock (Sync)
                wrapped = Wrapped.ContainsKey(test);
            test -= handler;
            test.Invoke(EventArgs.Empty);
            lock (Sync)
                Wrapped.Remove(test);
            Names.Remove(test);
            Profiler.Drop(p => p.What.StartsWith(SelfTestName, StringComparison.Ordinal));

            if (!wrapped || hits != 1)
                throw new InvalidOperationException("LabAPI's event list doesn't behave the way Hotspot expects");
        }

        private static IEnumerable<List<Delegate>> Lists(LabEvent labEvent) =>
            ((SortedDictionary<LoadPriority, List<Delegate>>)SortedHandlers.GetValue(labEvent)).Values;

        private static void WrapExisting(LabEvent labEvent)
        {
            lock (Sync)
            {
                foreach (List<Delegate> list in Lists(labEvent))
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && !OriginalOf.ContainsKey(list[i]))
                            list[i] = Wrap(labEvent, list[i]);
                    }
                }
            }
        }

        private static Delegate Wrap(LabEvent labEvent, Delegate handler)
        {
            // A plugin's own subclass of LabEvent<T> isn't generic itself, so look for T along
            // the base types. A handler of a shape we don't know stays as it is, unmeasured.
            Type argument = EventArgument(labEvent.GetType());
            if (argument == null && !(handler is LabEventHandler))
                return handler;

            string eventName = Names.TryGetValue(labEvent, out string name) ? name : "custom event";
            Probe probe = Profiler.Get(ProbeKind.Event, Owners.Of(handler.Method), eventName + " -> " + Owners.Describe(handler.Method));

            Delegate wrapper;
            try
            {
                wrapper = argument != null
                    ? (Delegate)MakeGeneric.MakeGenericMethod(argument).Invoke(null, new object[] { handler, probe })
                    : MakeNoArgs((LabEventHandler)handler, probe);
            }
            catch (Exception)
            {
                return handler;
            }

            OriginalOf[wrapper] = handler;
            if (!Wrapped.TryGetValue(labEvent, out List<Delegate> wrappers))
                Wrapped[labEvent] = wrappers = new List<Delegate>();

            wrappers.Add(wrapper);
            return wrapper;
        }

        internal static Type EventArgument(Type type)
        {
            for (; type != null; type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LabEvent<>))
                    return type.GetGenericArguments()[0];
            }

            return null;
        }

        private static LabEventHandler<T> Make<T>(LabEventHandler<T> handler, Probe probe)
            where T : EventArgs
        {
            return ev =>
            {
                long alloc = Alloc.Mark();
                long start = Stopwatch.GetTimestamp();
                bool timed = probe.Enter(start);
                try
                {
                    handler(ev);
                }
                catch (Exception e)
                {
                    Fail(handler, probe, e);
                }
                finally
                {
                    if (timed)
                        probe.Exit(Stopwatch.GetTimestamp() - start, alloc);
                }
            };
        }

        private static LabEventHandler MakeNoArgs(LabEventHandler handler, Probe probe)
        {
            return () =>
            {
                long alloc = Alloc.Mark();
                long start = Stopwatch.GetTimestamp();
                bool timed = probe.Enter(start);
                try
                {
                    handler();
                }
                catch (Exception e)
                {
                    Fail(handler, probe, e);
                }
                finally
                {
                    if (timed)
                        probe.Exit(Stopwatch.GetTimestamp() - start, alloc);
                }
            };
        }

        // Same line LabAPI would have written, so the log still blames the right plugin.
        private static void Fail(Delegate handler, Probe probe, Exception e)
        {
            probe.Errors++;
            LabApi.Features.Console.Logger.Raw("[ERROR] [LabApi] " + LabEvent.FormatErrorMessage(handler, e), ConsoleColor.Red);
        }

        private static void AddPrefix(LabEvent __instance, ref Delegate handler)
        {
            if (!_running || handler == null)
                return;

            lock (Sync)
            {
                if (_running && !OriginalOf.ContainsKey(handler))
                    handler = Wrap(__instance, handler);
            }
        }

        private static bool RemovePrefix(LabEvent __instance, Delegate handler)
        {
            if (!_running || handler == null)
                return true;

            lock (Sync)
            {
                if (!_running || OriginalOf.ContainsKey(handler) || !Wrapped.TryGetValue(__instance, out List<Delegate> wrappers))
                    return true;

                // Delegates compare by target and method, so a fresh delegate for the same
                // method still finds its wrapper.
                for (int i = 0; i < wrappers.Count; i++)
                {
                    Delegate wrapper = wrappers[i];
                    if (!OriginalOf[wrapper].Equals(handler))
                        continue;

                    foreach (List<Delegate> list in Lists(__instance))
                    {
                        if (list.Remove(wrapper))
                            break;
                    }

                    wrappers.RemoveAt(i);
                    OriginalOf.Remove(wrapper);
                    return false;
                }

                return true;
            }
        }
    }
}
