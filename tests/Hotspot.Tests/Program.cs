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
            Run("FrameGate skips idle, restarts and transition frames", FrameGateSkips);
            Run("Alloc baseline and per-call delta", AllocBaselineAndDelta);
            Run("EventProbe ignores null handlers", EventProbeNullHandlers);
            Run("Report writes on a background thread and queues its path", BackgroundReport);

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

        private static void FrameGateSkips()
        {
            FrameGate gate = new FrameGate(2, 0);
            Check(!gate.ShouldSkip(false, false), "normal frame is counted");
            Check(gate.ShouldSkip(true, false), "idle frame is skipped");
            Check(gate.ShouldSkip(false, false), "first frame after idle is skipped");
            Check(gate.ShouldSkip(false, false), "second frame after idle is skipped");
            Check(!gate.ShouldSkip(false, false), "third frame after idle is counted again");

            Check(gate.ShouldSkip(false, true), "restart frame is skipped");
            Check(gate.ShouldSkip(false, false), "first frame after restart is skipped");
            Check(gate.ShouldSkip(true, false), "idle during settle resets the counter");
            Check(gate.ShouldSkip(false, false), "first frame after second idle is skipped");
            Check(gate.ShouldSkip(false, false), "second frame after second idle is skipped");
            Check(!gate.ShouldSkip(false, false), "counted again after settle");

            FrameGate timed = new FrameGate(2, 1.5);
            Check(timed.ShouldSkip(false, true, 10.0), "restart frame sets settle window");
            Check(timed.ShouldSkip(false, false, 11.0), "still settling 1 s after restart");
            Check(timed.ShouldSkip(false, false, 11.6), "first settle frame after window");
            Check(timed.ShouldSkip(false, false, 11.7), "second settle frame after window");
            Check(!timed.ShouldSkip(false, false, 11.8), "counted once settle window and frames pass");
        }

        private static void AllocBaselineAndDelta()
        {
            Alloc.Check();
            Alloc.ResetBaseline();
            long immediate = Alloc.HeapGrowth();
            Check(immediate < 1024 * 1024, "baseline prevents counting the whole process heap: " + immediate);

            long before = Alloc.Mark();
            byte[] block = new byte[64 * 1024];
            long delta = Alloc.Delta(before);
            GC.KeepAlive(block);

            Check(delta >= 0, "delta is never negative");
            if (Alloc.Works)
                Check(delta >= block.Length, "per-thread delta sees the allocation: " + delta);
        }

        private static void EventProbeNullHandlers()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            EventProbe probe = new EventProbe();
            probe.Enable(false);
            try
            {
                LabEvent<EventArgs> generic = new LabEvent<EventArgs>();
                generic.Add(null, LoadPriority.Medium);

                bool threwArgumentNull = false;
                try
                {
                    generic.Remove(null);
                }
                catch (ArgumentNullException)
                {
                    threwArgumentNull = true;
                }
                catch (NullReferenceException)
                {
                    // LabEvent.Remove calls GetPriority(null) itself after our prefix lets it through.
                }

                Check(!threwArgumentNull, "RemovePrefix doesn't throw ArgumentNullException on null");

                int calls = 0;
                LabEventHandler<EventArgs> real = _ => calls++;
                generic += real;
                generic.Invoke(EventArgs.Empty);
                Check(calls == 1, "real handler still runs alongside a null entry");
                generic -= real;
            }
            finally
            {
                probe.Disable();
            }
        }

        private static void BackgroundReport()
        {
            DirectoryInfo folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "hotspot-report-" + Guid.NewGuid().ToString("N")));
            try
            {
                while (Report.TryTakeMessage(out _))
                {
                }

                Report.Snapshot snapshot = new Report.Snapshot
                {
                    At = new DateTime(2026, 12, 20, 12, 0, 0),
                    GameVersion = "15.0.0",
                    LabApiVersion = "2.0.0",
                    Seconds = 10,
                    Players = 4,
                    TargetFrameRate = 60,
                    FramesFilled = 600,
                    AvgMs = 16.6,
                    P95Ms = 18.0,
                    P99Ms = 20.0,
                    WorstMs = 62.0,
                    SlowFrames = 1,
                    AllocatedBytes = 1024 * 1024,
                    ManagedMemoryBytes = 128L * 1024 * 1024,
                    GcCollections = 5,
                    GcPerMinute = 30,
                    EventHandlers = 12,
                    TimedMethods = 2,
                    Probes = new List<Report.ProbeSnapshot>
                    {
                        new Report.ProbeSnapshot
                        {
                            Owner = "SamplePlugin",
                            What = "ServerEvents.RoundStarted -> Plugin.OnStart",
                            Calls = 3,
                            TotalMs = 15,
                            MaxMs = 10,
                            HeapBytes = 4096,
                        },
                    },
                    Spikes = new List<Report.SpikeSnapshot>
                    {
                        new Report.SpikeSnapshot
                        {
                            At = new DateTime(2026, 12, 20, 11, 59, 55),
                            FrameMs = 62,
                            MeasuredMs = 10,
                            BudgetMs = 16.6,
                            Players = 4,
                            Top = new List<string> { "10.0 ms  SamplePlugin  ServerEvents.RoundStarted -> Plugin.OnStart" },
                        },
                    },
                    Patches = new List<KeyValuePair<string, List<string>>>
                    {
                        new KeyValuePair<string, List<string>>("SamplePlugin", new List<string> { "Target.Method (postfix)" }),
                    },
                };

                Report.WriteInBackground(folder, snapshot);

                string message = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    if (Report.TryTakeMessage(out message))
                        break;
                    Thread.Sleep(10);
                }

                Check(message != null, "background report queued a completion message");
                Check(message.StartsWith("Report written to ", StringComparison.Ordinal), "message format: " + message);
                string path = message.Substring("Report written to ".Length);
                Check(File.Exists(path), "report file exists: " + path);

                string content = File.ReadAllText(path);
                Check(content.Contains("Hotspot report, 2026-12-20 12:00:00"), "header");
                Check(content.Contains("SamplePlugin"), "probe owner");
                Check(content.Contains("Target.Method (postfix)"), "patch list");
                Check(content.Contains("threads, CPU over the last"), "thread sample");
            }
            finally
            {
                if (folder.Exists)
                    folder.Delete(true);
            }
        }
    }
}
