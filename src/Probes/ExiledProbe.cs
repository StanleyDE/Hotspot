using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LabApi.Features.Console;

namespace Hotspot.Probes
{
    // EXILED's events. Handlers are swapped for timed wrappers like in EventProbe. Patching the
    // handler methods would be simpler, but EXILED's log looks at the calling assembly, and every
    // line a patched handler writes would carry the wrong plugin name.
    internal static class ExiledProbe
    {
        private const string HarmonyId = "hotspot.exiled";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly List<Source> Sources = new List<Source>();
        private static readonly Dictionary<Delegate, Delegate> OriginalOf = new Dictionary<Delegate, Delegate>();
        private static readonly object Sync = new object();

        private static bool _running;
        private static long _nextScan;

        public static int Count
        {
            get
            {
                lock (Sync)
                    return Sources.Sum(s => s.Handlers.Cast<object>().Count(r => OriginalOf.ContainsKey(s.HandlerOf(r))));
            }
        }

        public static List<Assembly> Assemblies()
        {
            lock (Sync)
            {
                return Sources.SelectMany(s => s.Handlers.Cast<object>().Select(s.HandlerOf))
                    .Where(OriginalOf.ContainsKey).Select(h => OriginalOf[h].Method.DeclaringType?.Assembly).ToList();
            }
        }

        public static void Start() => _running = true;

        // Plugins also subscribe in the middle of a round, and Subscribe can't be watched without
        // another patch on a generic class.
        public static void Tick(long now)
        {
            if (!_running || now < _nextScan)
                return;

            _nextScan = now + 2 * Stopwatch.Frequency;
            Scan();
        }

        public static void Scan()
        {
            if (!_running)
                return;

            try
            {
                if (Sources.Count == 0)
                {
                    List<KeyValuePair<object, string>> events = Exiled.Events();
                    if (events == null)
                        return;

                    Watch(events);
                }

                lock (Sync)
                {
                    foreach (Source source in Sources)
                        WrapNew(source);
                }
            }
            catch (Exception e)
            {
                Stop();
                Logger.Warn($"Timing EXILED's events is off, this EXILED version works differently: {e.GetBaseException().Message}");
            }
        }

        public static void Stop()
        {
            _running = false;
            lock (Sync)
            {
                foreach (Source source in Sources)
                {
                    for (int i = 0; i < source.Handlers.Count; i++)
                    {
                        if (OriginalOf.TryGetValue(source.HandlerOf(source.Handlers[i]), out Delegate original))
                            source.Handlers[i] = source.Replace(source.Handlers[i], original);
                    }
                }

                Sources.Clear();
                OriginalOf.Clear();
            }

            new Harmony(HarmonyId).UnpatchAll(HarmonyId);
        }

        // Mono runs the same code for every Event<T> as long as T is a class, so one patch covers
        // them all. That's a detail of the runtime, so each event has to prove it first. One that
        // doesn't stays unmeasured, otherwise plugins couldn't unsubscribe from it any more.
        internal static void Watch(List<KeyValuePair<object, string>> events)
        {
            List<Source> found = events.Select(e => new Source(e.Key, e.Value)).ToList();
            Harmony harmony = new Harmony(HarmonyId);
            foreach (Source source in found.GroupBy(s => s.Event.GetType().IsGenericType).Select(g => g.First()))
                harmony.Patch(source.Unsubscribe, prefix: new HarmonyMethod(typeof(ExiledProbe), nameof(UnsubscribePrefix)));

            lock (Sync)
            {
                foreach (Source source in found)
                {
                    if (CanUnsubscribe(source))
                        Sources.Add(source);
                }
            }

            if (Sources.Count < found.Count)
                Logger.Warn($"{found.Count - Sources.Count} of {found.Count} EXILED events can't be timed.");
        }

        private static bool CanUnsubscribe(Source source)
        {
            Probe probe = new Probe(ProbeKind.Event, "Hotspot", "self test");
            Delegate original = source.Empty();
            Delegate wrapper = source.Wrap(original, probe);
            object registration = source.Register(wrapper, 0);
            OriginalOf[wrapper] = original;
            source.Handlers.Add(registration);
            try
            {
                source.Subtract.Invoke(null, new[] { source.Event, original });
                return !source.Handlers.Contains(registration);
            }
            finally
            {
                source.Handlers.Remove(registration);
                OriginalOf.Remove(wrapper);
            }
        }

        private static void WrapNew(Source source)
        {
            for (int i = 0; i < source.Handlers.Count; i++)
            {
                object registration = source.Handlers[i];
                Delegate handler = source.HandlerOf(registration);
                if (OriginalOf.ContainsKey(handler))
                    continue;

                Probe probe = Profiler.Get(ProbeKind.Event, Owners.Of(handler.Method), source.Name + " -> " + Owners.Describe(handler.Method));
                Delegate wrapper = source.Wrap(handler, probe);
                OriginalOf[wrapper] = handler;
                source.Handlers[i] = source.Replace(registration, wrapper);
            }
        }

        // Has to work for every event, also those of plugins that Hotspot doesn't watch, and never
        // lets the original run: the patched copy is compiled for one T only.
        private static bool UnsubscribePrefix(object __instance, Delegate handler)
        {
            if (handler == null)
                return false;

            lock (Sync)
            {
                Source source = Sources.FirstOrDefault(s => ReferenceEquals(s.Event, __instance)) ?? new Source(__instance, string.Empty);
                for (int i = 0; i < source.Handlers.Count; i++)
                {
                    Delegate listed = source.HandlerOf(source.Handlers[i]);
                    bool wrapped = OriginalOf.TryGetValue(listed, out Delegate original);
                    if (!(wrapped ? original : listed).Equals(handler))
                        continue;

                    source.Handlers.RemoveAt(i);
                    if (wrapped)
                        OriginalOf.Remove(listed);
                    break;
                }
            }

            return false;
        }

        // One EXILED event and what's needed to get at its private list.
        private sealed class Source
        {
            private readonly Type _handlerType;
            private readonly Type _argument;
            private readonly PropertyInfo _handler;
            private readonly PropertyInfo _priority;
            private readonly ConstructorInfo _create;

            public Source(object exiledEvent, string name)
            {
                Event = exiledEvent;
                Name = name;
                Type type = exiledEvent.GetType();
                while (type.GetField("innerEvent", Any | BindingFlags.DeclaredOnly) == null)
                    type = type.BaseType ?? throw new MissingFieldException(exiledEvent.GetType().Name, "innerEvent");

                // Async handlers are in a list of their own. They are coroutines and timed as such.
                Handlers = (IList)type.GetField("innerEvent", Any).GetValue(exiledEvent);
                Type registration = Handlers.GetType().GetGenericArguments()[0];
                _handler = registration.GetProperty("Handler", Any) ?? throw new MissingMemberException(registration.Name, "Handler");
                _priority = registration.GetProperty("Priority", Any) ?? throw new MissingMemberException(registration.Name, "Priority");
                _handlerType = _handler.PropertyType;
                _create = registration.GetConstructor(Any, null, new[] { _handlerType, typeof(int) }, null) ?? throw new MissingMethodException(registration.Name, ".ctor");
                _argument = _handlerType.GetMethod("Invoke").GetParameters().SingleOrDefault()?.ParameterType;
                Unsubscribe = type.GetMethod("Unsubscribe", new[] { _handlerType }) ?? throw new MissingMethodException(type.Name, "Unsubscribe");
                Subtract = type.GetMethod("op_Subtraction", new[] { type, _handlerType }) ?? throw new MissingMethodException(type.Name, "op_Subtraction");
            }

            public object Event { get; }

            public string Name { get; }

            public IList Handlers { get; }

            public MethodInfo Unsubscribe { get; }

            public MethodInfo Subtract { get; }

            public Delegate HandlerOf(object registration) => (Delegate)_handler.GetValue(registration);

            public object Register(Delegate handler, int priority) => _create.Invoke(new object[] { handler, priority });

            public object Replace(object registration, Delegate handler) => Register(handler, (int)_priority.GetValue(registration));

            public Delegate Empty() => Wrap(null, new Probe(ProbeKind.Event, "Hotspot", "self test"));

            public Delegate Wrap(Delegate handler, Probe probe)
            {
                Type wrapper = _argument == null ? typeof(Wrapper) : typeof(Wrapper<>).MakeGenericType(_argument);
                return Delegate.CreateDelegate(_handlerType, Activator.CreateInstance(wrapper, handler, probe, Event), "Run");
            }
        }

        private sealed class Wrapper
        {
            private readonly Delegate _handler;
            private readonly Action _call;
            private readonly Probe _probe;
            private readonly object _event;

            public Wrapper(Delegate handler, Probe probe, object exiledEvent)
            {
                _handler = handler;
                _call = handler == null ? null : (Action)Delegate.CreateDelegate(typeof(Action), handler, "Invoke");
                _probe = probe;
                _event = exiledEvent;
            }

            public void Run()
            {
                long alloc = Alloc.Mark();
                long start = Stopwatch.GetTimestamp();
                bool timed = _probe.Enter(start);
                try
                {
                    _call();
                }
                catch (Exception e)
                {
                    Fail(_handler, _probe, _event, e);
                }
                finally
                {
                    if (timed)
                        _probe.Exit(Stopwatch.GetTimestamp() - start, alloc);
                }
            }
        }

        private sealed class Wrapper<T>
        {
            private readonly Delegate _handler;
            private readonly Action<T> _call;
            private readonly Probe _probe;
            private readonly object _event;

            public Wrapper(Delegate handler, Probe probe, object exiledEvent)
            {
                _handler = handler;
                _call = handler == null ? null : (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), handler, "Invoke");
                _probe = probe;
                _event = exiledEvent;
            }

            public void Run(T ev)
            {
                long alloc = Alloc.Mark();
                long start = Stopwatch.GetTimestamp();
                bool timed = _probe.Enter(start);
                try
                {
                    _call(ev);
                }
                catch (Exception e)
                {
                    Fail(_handler, _probe, _event, e);
                }
                finally
                {
                    if (timed)
                        _probe.Exit(Stopwatch.GetTimestamp() - start, alloc);
                }
            }
        }

        // Tests can't write to the game's console.
        internal static Action<string> LogError = text => Logger.Raw(text, ConsoleColor.DarkRed);

        // Same line EXILED would have written. If the exception went on to EXILED, the log would
        // name the wrapper instead of the plugin.
        private static void Fail(Delegate handler, Probe probe, object exiledEvent, Exception e)
        {
            probe.Errors++;
            LogError($"[ERROR] [Exiled.Events] Method \"{handler.Method.Name}\" of the class \"{handler.Method.ReflectedType?.FullName}\" caused an exception when handling the event \"{exiledEvent.GetType().FullName}\"\n{e}");
        }
    }
}
