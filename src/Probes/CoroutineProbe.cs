using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using MEC;

namespace Hotspot.Probes
{
    // MEC runs every coroutine from its own Update. To see who owns the work, each new
    // coroutine is handed to MEC inside a wrapper that times every step.
    internal sealed class CoroutineProbe
    {
        private static readonly Dictionary<Type, Probe> ByType = new Dictionary<Type, Probe>();
        private static readonly Dictionary<Type, FieldInfo> DelegateField = new Dictionary<Type, FieldInfo>();
        private static readonly Dictionary<Type, FieldInfo> InnerField = new Dictionary<Type, FieldInfo>();
        private static readonly Assembly Mec = typeof(Timing).Assembly;

        private static bool _running;

        private string _harmonyId;

        public void Enable()
        {
            MethodInfo target = AccessTools.DeclaredMethod(typeof(Timing), "RunCoroutineInternal")
                ?? throw new MissingMethodException(nameof(Timing), "RunCoroutineInternal");

            if (target.GetParameters()[0].ParameterType != typeof(IEnumerator<float>))
                throw new MissingMethodException(nameof(Timing), "RunCoroutineInternal(IEnumerator<float>, ...)");

            _harmonyId = "hotspot.coroutines";
            Harmony harmony = new Harmony(_harmonyId);
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(CoroutineProbe), nameof(Prefix)));
            _running = true;
        }

        // Coroutines that are already running keep their wrapper and finish normally.
        public void Disable()
        {
            _running = false;
            if (_harmonyId != null)
                new Harmony(_harmonyId).UnpatchAll(_harmonyId);
        }

        private static void Prefix(ref IEnumerator<float> coroutine)
        {
            if (_running && coroutine != null && !(coroutine is Timed))
                coroutine = new Timed(coroutine, ProbeFor(coroutine));
        }

        private static Probe ProbeFor(IEnumerator<float> coroutine)
        {
            Type type = Unwrap(ref coroutine);

            // MEC's own helpers like CallDelayed wrap a delegate. Charge the delegate's owner.
            if (type.Assembly == Mec && InnerDelegate(type, coroutine) is Delegate inner)
                return Profiler.Get(ProbeKind.Coroutine, Owners.Of(inner.Method), DelegateName(type, inner));

            if (ByType.TryGetValue(type, out Probe probe))
                return probe;

            probe = Profiler.Get(ProbeKind.Coroutine, Owners.Of(type), TypeName(type));
            ByType[type] = probe;
            return probe;
        }

        // Same names as the probes, also for coroutines that started before Hotspot did.
        internal static (string Owner, string What) Describe(IEnumerator<float> coroutine)
        {
            if (coroutine is Timed timed)
                return (timed.Probe.Owner, timed.Probe.What);

            Type type = Unwrap(ref coroutine);
            if (type.Assembly == Mec && InnerDelegate(type, coroutine) is Delegate inner)
                return (Owners.Of(inner.Method), DelegateName(type, inner));

            return (Owners.Of(type), TypeName(type));
        }

        // Wrappers like CancelWith and PauseWith hold the real coroutine; CancelWith(Func<bool>)
        // also holds a delegate, but that's only the condition. Look through them first,
        // otherwise every wrapped coroutine of every plugin lands in one MEC line.
        private static Type Unwrap(ref IEnumerator<float> coroutine)
        {
            Type type = coroutine.GetType();
            for (int depth = 0; depth < 8 && type.Assembly == Mec; depth++)
            {
                if (!(InnerCoroutine(type, coroutine) is IEnumerator<float> wrapped) || wrapped is Timed)
                    break;

                coroutine = wrapped;
                type = coroutine.GetType();
            }

            return type;
        }

        private static string DelegateName(Type type, Delegate inner) => "MEC " + Owners.Readable(type.Name) + " -> " + Owners.Describe(inner.Method);

        private static string TypeName(Type type) => Owners.Readable(type) + "." + Owners.Readable(type.Name);

        internal static IEnumerator<float> Wrap(IEnumerator<float> coroutine, Probe probe) => new Timed(coroutine, probe);

        // Iterator classes keep the argument twice: "<>3__coroutine" is the untouched copy for
        // GetEnumerator, the plain field is the one that actually runs.
        private static object InnerCoroutine(Type type, object instance)
        {
            if (!InnerField.TryGetValue(type, out FieldInfo field))
            {
                field = InnerFieldOf(type);
                InnerField[type] = field;
            }

            return field?.GetValue(instance);
        }

        internal static FieldInfo InnerFieldOf(Type type)
        {
            FieldInfo fallback = null;
            foreach (FieldInfo candidate in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (candidate.FieldType != typeof(IEnumerator<float>))
                    continue;

                if (!candidate.Name.StartsWith("<>3__", StringComparison.Ordinal))
                    return candidate;

                fallback = fallback ?? candidate;
            }

            return fallback;
        }

        private static Delegate InnerDelegate(Type type, object instance)
        {
            if (!DelegateField.TryGetValue(type, out FieldInfo field))
            {
                field = null;
                foreach (FieldInfo candidate in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (typeof(Delegate).IsAssignableFrom(candidate.FieldType))
                    {
                        field = candidate;
                        break;
                    }
                }

                DelegateField[type] = field;
            }

            return field?.GetValue(instance) as Delegate;
        }

        private sealed class Timed : IEnumerator<float>
        {
            private readonly IEnumerator<float> _inner;

            public Timed(IEnumerator<float> inner, Probe probe)
            {
                _inner = inner;
                Probe = probe;
            }

            public Probe Probe { get; }

            public float Current => _inner.Current;

            object IEnumerator.Current => _inner.Current;

            public bool MoveNext()
            {
                long alloc = Alloc.Mark();
                long start = Stopwatch.GetTimestamp();
                bool timed = Probe.Enter(start);
                try
                {
                    return _inner.MoveNext();
                }
                catch
                {
                    // MEC catches and logs it; counted here so 'hotspot top' shows it like a handler's.
                    Probe.Errors++;
                    throw;
                }
                finally
                {
                    if (timed)
                        Probe.Exit(Stopwatch.GetTimestamp() - start, alloc);
                }
            }

            public void Reset() => _inner.Reset();

            public void Dispose() => _inner.Dispose();
        }
    }
}
