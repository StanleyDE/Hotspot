using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Hotspot;
using Hotspot.Probes;
using LabApi.Events;
using LabApi.Loader.Features.Plugins.Enums;

namespace Hotspot.Tests
{
    internal static class Program
    {
        private static int _failed;
        private static int _passed;

        private static int Main()
        {
            Run("ParseStat reads name and CPU time", ParseStat);
            Run("Readable names for lambdas and iterators", ReadableNames);
            Run("Percentiles over the frame window", Percentiles);
            Run("Json escaping in traces", JsonEscaping);
            Run("Event wrappers: priority order, unsubscribe, duplicates, disable", EventWrappers);
            Run("Coroutine wrappers: the running inner coroutine is found", InnerCoroutineField);
            Run("Event argument found on a subclass of LabEvent<T>", EventArgumentOfSubclass);
            Run("Trace file from a handed-over buffer", TraceFile);

            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("ok    " + name);
            }
            catch (Exception e)
            {
                _failed++;
                Console.WriteLine("FAIL  " + name + ": " + e.Message);
            }
        }

        private static void Check(bool condition, string what)
        {
            if (!condition)
                throw new Exception(what);
            _passed++;
        }

        private static void ParseStat()
        {
            // Real line from a Linux SCP:SL server, utime 1234 and stime 56 ticks.
            (string name, double cpu) = Threads.ParseStat("4711 (Job.Worker 3) S 1 4711 4711 0 -1 4194624 2219 0 0 0 1234 56 0 0 20 0 52 0 1080 0 0");
            Check(name == "Job.Worker 3", "name with a space: " + name);
            Check(Math.Abs(cpu - 12900) < 0.001, "cpu: " + cpu);

            (name, _) = Threads.ParseStat("12 (a) (b)) R 1 2 3 4 5 6 7 8 9 10 1 1 0 0");
            Check(name == "a) (b)", "name with brackets: " + name);
        }

        private static void ReadableNames()
        {
            Check(Owners.Readable("<Loop>d__4") == "Loop", "iterator");
            Check(Owners.Readable("<OnRoundStarted>b__3_0") == "OnRoundStarted (lambda)", "lambda");
            Check(Owners.Readable("OnJoined") == "OnJoined", "plain");
            Check(Owners.Readable(typeof(Nested.Inner)) == "Inner", "nested type keeps its own name");
        }

        private static class Nested
        {
            public sealed class Inner
            {
            }
        }

        private static void Percentiles()
        {
            Frames.Reset();
            for (int i = 1; i <= 100; i++)
                Frames.Add(i, false);

            Check(Frames.RecentPercentile(0.95) == 95, "p95 " + Frames.RecentPercentile(0.95));
            Check(Frames.RecentPercentile(0.99) == 99, "p99");
            Check(Math.Abs(Frames.RecentAverage() - 50.5) < 1e-9, "average");

            // After a full window only the newest frames count.
            for (int i = 0; i < 4000; i++)
                Frames.Add(2, false);
            Check(Frames.RecentPercentile(1) == 2, "old frames dropped");
            Check(Frames.Filled == 3600, "window size");
            Frames.Reset();
        }

        private static void JsonEscaping()
        {
            StringWriter w = new StringWriter();
            Trace.Json(w, "a\"b\\c\nd");
            Check(w.ToString() == "\"a\\\"b\\\\c\\u000ad\"", w.ToString());
        }

        private static void EventWrappers()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            List<string> order = new List<string>();

            // Subscribed before the probe starts, like a plugin that loads first.
            LabEvent waiting = new LabEvent();
            LabEventHandler early = () => order.Add("early");
            waiting += early;
            EventProbe.Watch(waiting, "Test.Waiting");

            EventProbe probe = new EventProbe();
            probe.Enable(false);
            try
            {
                LabEvent<EventArgs> ev = new LabEvent<EventArgs>();
                LabEventHandler<EventArgs> low = _ => order.Add("low");
                LabEventHandler<EventArgs> high = _ => order.Add("high");
                ev.Add(low, LoadPriority.Low);
                ev.Add(high, LoadPriority.High);
                ev.Invoke(EventArgs.Empty);
                Check(string.Join(",", order) == "high,low", "priority order: " + string.Join(",", order));

                order.Clear();
                ev += low;
                ev.Invoke(EventArgs.Empty);
                Check(order.Count(o => o == "low") == 2, "duplicate subscription runs twice");

                order.Clear();
                ev.Remove(low);
                ev.Invoke(EventArgs.Empty);
                Check(order.Count(o => o == "low") == 1, "one remove takes away one copy");

                // A new delegate for the same method still finds its wrapper.
                order.Clear();
                ev.Remove((LabEventHandler<EventArgs>)Delegate.CreateDelegate(typeof(LabEventHandler<EventArgs>), high.Target, high.Method));
                ev.Invoke(EventArgs.Empty);
                Check(!order.Contains("high"), "remove with an equal delegate");

                ev.Remove(_ => { });
                _passed++;

                order.Clear();
                waiting.Invoke();
                Check(order.SequenceEqual(new[] { "early" }), "handler from before the probe still runs");
                Check(Profiler.All.Any(p => p.What.StartsWith("Test.Waiting") && p.Calls == 1), "and is timed");
            }
            finally
            {
                probe.Disable();
            }

            order.Clear();
            waiting.Invoke();
            Check(order.SequenceEqual(new[] { "early" }), "runs after the probe is gone");

            waiting -= early;
            order.Clear();
            waiting.Invoke();
            Check(order.Count == 0, "unsubscribing after the probe is gone works");
        }

        private static IEnumerator<float> Wrapper(IEnumerator<float> coroutine, Func<bool> condition)
        {
            while (!condition() && coroutine.MoveNext())
                yield return coroutine.Current;
        }

        private static IEnumerator<float> Steps()
        {
            yield return 0f;
        }

        private static void InnerCoroutineField()
        {
            IEnumerator<float> inner = Steps();
            IEnumerator<float> wrapper = Wrapper(inner, () => false);
            System.Reflection.FieldInfo field = CoroutineProbe.InnerFieldOf(wrapper.GetType());
            Check(field != null, "field found");
            Check(!field.Name.StartsWith("<>3__"), "not the untouched copy: " + field.Name);
            Check(ReferenceEquals(field.GetValue(wrapper), inner), "holds the inner coroutine");
            Check(CoroutineProbe.InnerFieldOf(inner.GetType()) == null, "plain iterator has none");
        }

        private sealed class OwnEvent : LabEvent<EventArgs>
        {
        }

        private static void EventArgumentOfSubclass()
        {
            Check(EventProbe.EventArgument(typeof(OwnEvent)) == typeof(EventArgs), "subclass");
            Check(EventProbe.EventArgument(typeof(LabEvent<EventArgs>)) == typeof(EventArgs), "generic");
            Check(EventProbe.EventArgument(typeof(LabEvent)) == null, "no arguments");
        }

        private static void TraceFile()
        {
            DirectoryInfo folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "hotspot-test-" + Guid.NewGuid().ToString("N")));
            try
            {
                Probe probe = new Probe(ProbeKind.Event, "Owner\"x", "What");
                Trace.Entry[] entries = { new Trace.Entry { Probe = probe, Start = 100, Ticks = 10 } };
                string path = Trace.Write(folder, entries, 1, new List<(long, long)> { (90, 50) });
                string text = File.ReadAllText(path);
                Check(text.StartsWith("{\"displayTimeUnit\"") && text.EndsWith("]}"), "framed");
                Check(text.Contains("\"cat\":\"Owner\\\"x\""), "escaped owner");
                Check(text.Split(new[] { "\"ph\":\"X\"" }, StringSplitOptions.None).Length == 3, "one frame and one call");
            }
            finally
            {
                if (folder.Exists)
                    folder.Delete(true);
            }
        }
    }
}
