using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
            // Expected texts use a decimal point; a German test machine would print a comma.
            Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

            Run("ParseStat reads name and CPU time", ParseStat);
            Run("Readable names for lambdas and iterators", ReadableNames);
            Run("Percentiles over the frame window", Percentiles);
            Run("Idle time doesn't count", IdlePause);
            Run("Json escaping in traces", JsonEscaping);
            Run("Event wrappers: priority order, unsubscribe, duplicates, disable", EventWrappers);
            Run("Coroutine wrappers: the running inner coroutine is found", InnerCoroutineField);
            Run("Event argument found on a subclass of LabEvent<T>", EventArgumentOfSubclass);
            Run("EXILED handlers: timed, unsubscribe still works", ExiledHandlers);
            Run("Trace file from a handed-over buffer", TraceFile);
            Run("FrameGate skips idle, restarts and transition frames", FrameGateSkips);
            Run("Alloc baseline and per-call delta", AllocBaselineAndDelta);
            Run("EventProbe ignores null handlers", EventProbeNullHandlers);
            Run("Report writes on a background thread and queues its path", BackgroundReport);
            Run("Nested timed calls count once in frame and plugin sums", NestedCalls);
            Run("Calls off the main thread are counted, not timed", OffThreadCalls);
            Run("Coroutine steps that throw are counted as errors", CoroutineErrors);
            Run("Report shows own time and the part spent in nested calls", TopShowsInsideTime);
            Run("A finalizer Harmony runs twice exits once", FinalizerRunsTwice);
            Run("MEC's coroutine lists are found", CoroutineListsFound);
            Run("Watchdog writes a freeze file with what was running", WatchdogFreeze);
            Run("Watchdog stays quiet while paused", WatchdogPaused);
            Run("Watchdog reports a hang on an idling server", WatchdogIdle);
            Run("top reads mode, count and plugin in any order", TopArguments);
            Run("top sorts by ms/s, max, alloc and calls", TopSortModes);
            Run("Spikes suggest deep timing once when most of a frame went unseen", DeepTipOnSpikes);
            Run("A slow frame is only blamed on what filled it", VerdictBlame);
            Run("A spike keeps what the timed calls took", SpikeFromProbes);
            Run("Times from another day carry their date", DatedTimes);
            Run("Report has the Hotspot version and the last network capture", VersionAndNetwork);
            Run("A network capture stops on real time", NetworkCaptureStops);
            Run("deep on turns on patches and components, deep off stops both", DeepArguments);
            Run("share normalizes URLs and reads JSON fields", ShareUrlAndJson);
            Run("share uploads a report and surfaces server errors", ShareUploadRoundtrip);
            Run("Startup lines say what is on and what is off", StartupLines);
            Run("Every logo survives a Windows console", LogoRows);
            Run("Holidays start and end on the right day", LogoDays);
            Run("A newer stable release is recognised", UpdateVersions);
            Run("The update check reads the redirect and stays quiet on errors", UpdateRequests);
            Run("timeline buckets frames, wraps ring buffer, and formats report", TimelineRingBufferAndReport);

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

            // Only the last minute counts, whatever the tick rate was.
            for (int i = 0; i < 4000; i++)
                Frames.Add(20, false);
            Check(Frames.RecentPercentile(1) == 20, "old frames dropped");
            Check(Frames.Filled == 3000, "a minute at 50 ticks: " + Frames.Filled);
            for (int i = 0; i < 1200; i++)
                Frames.Add(50, false);
            Check(Frames.Filled == 1200, "a minute at 20 ticks: " + Frames.Filled);
            Check(Frames.RecentAverage() == 50, "the faster minute before is gone");

            // More frames than the buffer holds.
            for (int i = 0; i < 20000; i++)
                Frames.Add(1, false);
            Check(Frames.Filled == 16384 && Frames.RecentAverage() == 1, "full buffer: " + Frames.Filled);
            Frames.Reset();
        }

        private static void IdlePause()
        {
            Func<bool> before = Profiler.Idle;
            bool idle = false;
            Profiler.Idle = () => idle;
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe probe = new Probe(ProbeKind.Event, "A", "handler");
            void Call()
            {
                probe.Enter(1);
                probe.Exit(10, Alloc.Mark());
            }

            try
            {
                Profiler.UpdatePause();
                Profiler.Reset();
                Call();
                Thread.Sleep(20);

                idle = true;
                Profiler.UpdatePause();
                double seconds = Profiler.Seconds;
                double gc = Profiler.GcPerMinute;
                Check(seconds >= 0.015, "time before idling counts: " + seconds);
                Call();
                GC.Collect();
                Thread.Sleep(300);
                Check(Profiler.Seconds == seconds, "the clock stands still");
                Check(Profiler.GcPerMinute == gc, "collections while idling don't count");
                Check(probe.Calls == 1 && probe.Ticks == 10, "calls while idling don't count");
                Check(CallStack.Depth == 0, "but they still leave the stack");

                idle = false;
                Call();
                Check(probe.Calls == 2 && !Profiler.Paused, "the call that comes with the first player counts");
                Check(Profiler.GcPerMinute <= gc, "still without the collection from idling");
                Thread.Sleep(20);
                Check(Profiler.Seconds > seconds && Profiler.Seconds < seconds + 0.25, "the clock runs on without the idle time");

                idle = true;
                Profiler.UpdatePause();
                Profiler.Reset();
                Thread.Sleep(20);
                Check(Profiler.Seconds == 0.001, "a reset while idling doesn't start the clock");

                Report.Snapshot snapshot = new Report.Snapshot { At = DateTime.Now, Seconds = 10, Paused = true };
                Check(Report.Format(snapshot, new string[0]).Contains("Paused: the server is empty"), "the report says so");
                List<Report.ProbeSnapshot> failing = new List<Report.ProbeSnapshot> { new Report.ProbeSnapshot { Owner = "A", What = "idle", Errors = 2 } };
                Check(Report.FormatTop(failing, 10, 5).Contains("[2 errors]"), "errors while idling still show");
                snapshot.Paused = false;
                Check(!Report.Format(snapshot, new string[0]).Contains("Paused:"), "and only then");
            }
            finally
            {
                idle = false;
                Profiler.UpdatePause();
                Profiler.Idle = before;
                Profiler.Reset();
                Profiler.Touched.Clear();
            }
        }

        private static void JsonEscaping()
        {
            StringWriter w = new StringWriter();
            Trace.Json(w, "a\"b\\c\nd");
            Check(w.ToString() == "\"a\\\"b\\\\c\\u000ad\"", w.ToString());
        }

        public delegate void ExiledTestHandler<T>(T ev);

        // Same shape as Exiled.Events.Features.Event<T>.
        private sealed class FakeExiledEvent<T>
        {
            private readonly List<Registration> innerEvent = new List<Registration>();

            public static FakeExiledEvent<T> operator -(FakeExiledEvent<T> ev, ExiledTestHandler<T> handler)
            {
                ev.Unsubscribe(handler);
                return ev;
            }

            public void Subscribe(ExiledTestHandler<T> handler, int priority = 0) => innerEvent.Add(new Registration(handler, priority));

            public void Unsubscribe(ExiledTestHandler<T> handler)
            {
                int index = innerEvent.FindIndex(p => p.Handler == handler);
                if (index != -1)
                    innerEvent.RemoveAt(index);
            }

            public void Invoke(T arg)
            {
                foreach (Registration registration in innerEvent.ToArray())
                    registration.Handler(arg);
            }

            public string List => string.Join(",", innerEvent.Select(r => r.Handler.Method.Name + r.Priority));

            private record Registration(ExiledTestHandler<T> Handler, int Priority);
        }

        private static void ExiledHandlers()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            FakeExiledEvent<string> hurting = new FakeExiledEvent<string>();
            FakeExiledEvent<Version> died = new FakeExiledEvent<Version>();
            FakeExiledEvent<Uri> unknown = new FakeExiledEvent<Uri>();
            int hits = 0;
            void OnHurting(string ev) => hits++;
            void OnDied(Version ev) => hits += 10;
            void OnThrow(Version ev) => throw new InvalidOperationException("boom");
            void OnUnknown(Uri ev) => hits += 100;
            hurting.Subscribe(OnHurting, 5);
            died.Subscribe(OnDied);
            string before = hurting.List;

            Action<string> logError = ExiledProbe.LogError;
            List<string> errors = new List<string>();
            ExiledProbe.LogError = errors.Add;
            Probe Find(string start) => Profiler.All.SingleOrDefault(p => p.What.StartsWith(start, StringComparison.Ordinal));
            try
            {
                ExiledProbe.Start();
                ExiledProbe.Watch(new List<KeyValuePair<object, string>>
                {
                    new KeyValuePair<object, string>(hurting, "Exiled Player.Hurting"),
                    new KeyValuePair<object, string>(died, "Exiled Player.Died"),
                });
                ExiledProbe.Scan();
                Check(ExiledProbe.Count == 2, "both handlers wrapped, got " + ExiledProbe.Count);

                hurting.Invoke("a");
                died.Invoke(new Version(1, 0));
                Check(hits == 11, "every handler ran once, hits " + hits);
                Check(Find("Exiled Player.Hurting")?.Calls == 1 && Find("Exiled Player.Died")?.Calls == 1, "both timed");

                hurting -= OnHurting;
                died -= OnDied;
                hurting.Invoke("a");
                died.Invoke(new Version(1, 0));
                Check(hits == 11, "a plugin can still unsubscribe, hits " + hits);
                Check(ExiledProbe.Count == 0, "and its wrapper is gone");

                unknown.Subscribe(OnUnknown);
                unknown -= OnUnknown;
                unknown.Invoke(null);
                Check(hits == 11, "unsubscribing from an event Hotspot doesn't know works too");

                // Added while a round is running.
                died.Subscribe(OnThrow);
                hurting.Subscribe(OnHurting, 5);
                ExiledProbe.Scan();
                died.Invoke(new Version(1, 0));
                Check(errors.Count == 1 && errors[0].Contains("OnThrow") && errors[0].Contains("boom"), "the error names the plugin's method");
                Check(Profiler.All.Any(p => p.What.StartsWith("Exiled Player.Died", StringComparison.Ordinal) && p.Errors == 1), "and is counted");
                Check(CallStack.Depth == 0, "stack empty after the throw");

                ExiledProbe.Stop();
                Check(hurting.List == before, $"list as before after stopping: {hurting.List}, was {before}");
                hurting -= OnHurting;
                hurting.Invoke("a");
                Check(hits == 11, "unsubscribe is EXILED's own again");
            }
            finally
            {
                ExiledProbe.Stop();
                ExiledProbe.LogError = logError;
                Profiler.Drop(p => p.What.StartsWith("Exiled ", StringComparison.Ordinal));
                Profiler.Touched.Clear();
            }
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
                Outbox.Deliver((_, __) => { });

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

                string replied = null;
                Report.WriteInBackground(folder, snapshot, reply: (text, ok) => replied = ok + " " + text);

                string message = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    Outbox.Deliver((text, ok) => message = text);
                    if (message != null)
                        break;
                    Thread.Sleep(10);
                }

                Check(message != null, "background report queued a completion message");
                Check(replied == "True " + message, "whoever asked gets the same line: " + replied);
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

        private static void NestedCalls()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe handler = new Probe(ProbeKind.Event, "A", "handler");
            Probe patch = new Probe(ProbeKind.Method, "B", "patch");
            Probe inner = new Probe(ProbeKind.Method, "C", "inner");

            long mark = Alloc.Mark();
            Check(handler.Enter(1), "handler enters");
            Check(patch.Enter(2), "patch enters");
            Check(inner.Enter(3), "inner enters");
            Check(CallStack.Snapshot().Select(o => o.Probe.What).SequenceEqual(new[] { "handler", "patch", "inner" }), "open calls, outermost first");
            inner.Exit(10, mark);
            patch.Exit(30, mark);
            patch.Enter(4);
            patch.Exit(5, mark);
            handler.Exit(100, mark);

            Check(CallStack.Depth == 0, "stack empty again");
            Check(handler.Ticks == 100 && handler.SelfTicks == 65, $"handler whole {handler.Ticks}, own {handler.SelfTicks}");
            Check(patch.Ticks == 35 && patch.SelfTicks == 25 && patch.Calls == 2, $"patch whole {patch.Ticks}, own {patch.SelfTicks}");
            Check(inner.SelfTicks == 10, "innermost keeps all its time");
            Check(handler.FrameTicks + patch.FrameTicks + inner.FrameTicks == 100, "frame sum is the outer call, not more");

            foreach (Probe p in Profiler.Touched)
            {
                p.FrameTicks = 0;
                p.TouchedThisFrame = false;
            }

            Profiler.Touched.Clear();

            CallStack.Pop(1, 0);
            Check(CallStack.Depth == 0, "a stray pop doesn't go below zero");
        }

        private static void OffThreadCalls()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe probe = new Probe(ProbeKind.Event, "A", "from a worker");
            bool entered = true;
            Thread worker = new Thread(() => entered = probe.Enter(1));
            worker.Start();
            worker.Join();

            Check(!entered, "not timed off the main thread");
            Check(probe.OffThreadCalls == 1 && probe.Calls == 0, "only counted");
            Check(CallStack.Depth == 0, "main thread stack untouched");
        }

        private static IEnumerator<float> Throws()
        {
            yield return 0f;
            throw new InvalidOperationException("on purpose");
        }

        private static void CoroutineErrors()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe probe = new Probe(ProbeKind.Coroutine, "A", "Throws");
            IEnumerator<float> timed = CoroutineProbe.Wrap(Throws(), probe);

            Check(timed.MoveNext(), "first step runs");
            bool threw = false;
            try
            {
                timed.MoveNext();
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Check(threw, "the exception still reaches MEC");
            Check(probe.Errors == 1 && probe.Calls == 2, $"errors {probe.Errors}, calls {probe.Calls}");
            Check(CallStack.Depth == 0, "stack empty after the throw");
            Profiler.Touched.Clear();
        }

        private static void TopShowsInsideTime()
        {
            Report.Snapshot snapshot = new Report.Snapshot
            {
                At = new DateTime(2026, 12, 20, 12, 0, 0),
                Seconds = 10,
                Live = "5 networked objects, 1 ragdolls, 2 pickups, 0 toys, 7 coroutines",
                Entities = "Right now:\n       7          coroutines",
                Probes = new List<Report.ProbeSnapshot>
                {
                    new Report.ProbeSnapshot { Owner = "A", What = "handler", Calls = 10, TotalMs = 100, InsideMs = 60 },
                    new Report.ProbeSnapshot { Owner = "B", What = "patch", Calls = 10, TotalMs = 60 },
                },
            };

            string text = Report.Format(snapshot, new string[0]);
            Check(text.Contains("[+6.00 ms/s in timed calls inside]"), "nested share shown");
            Check(text.Contains("   4.00 ms/s  A"), "plugin A counted with its own time");
            Check(text.Contains("   6.00 ms/s  B"), "plugin B keeps the nested time");
            Check(text.Contains("Live: 5 networked objects"), "live line");
            Check(text.Contains("Objects and coroutines:"), "entities section");
        }

        // Harmony calls every finalizer again when one after ours throws.
        private static void FinalizerRunsTwice()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe outer = new Probe(ProbeKind.Event, "A", "handler");
            Probe patched = new Probe(ProbeKind.Method, "B", "patch");

            outer.Enter(1);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            patched.Enter(start);
            (Probe, long, long) state = (patched, start, Alloc.Mark());
            InvalidOperationException thrown = new InvalidOperationException("later finalizer");
            MethodProbe.After(ref state, thrown);
            MethodProbe.After(ref state, thrown);

            Check(patched.Calls == 1 && patched.Errors == 1, $"counted once: {patched.Calls} calls, {patched.Errors} errors");
            Check(CallStack.Depth == 1, "the caller is still open, depth " + CallStack.Depth);
            outer.Exit(10, Alloc.Mark());
            Check(CallStack.Depth == 0, "and closes normally");
            Profiler.Touched.Clear();
        }

        private static void CoroutineListsFound()
        {
            Check(Census.CanCountCoroutines, "MEC's process arrays and instance list found by reflection");
        }

        private static void WatchdogFreeze()
        {
            DirectoryInfo folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "hotspot-freeze-" + Guid.NewGuid().ToString("N")));
            List<string> alerts = new List<string>();
            Func<bool> paused = Watchdog.Paused;
            Action<string> alert = Watchdog.Alert;
            Func<bool> idle = Watchdog.Idle;
            Watchdog.Paused = () => false;
            Watchdog.Idle = () => false;
            Watchdog.Alert = m => { lock (alerts) alerts.Add(m); };
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
            CallStack.Clear();
            Probe probe = new Probe(ProbeKind.Event, "SlowPlugin", "ServerEvents.RoundStarted -> Slow.OnStart");
            try
            {
                // Stops within the threshold after the beat, or the quiet test thread is a second hang.
                Watchdog.Start(0.8, folder);
                probe.Enter(System.Diagnostics.Stopwatch.GetTimestamp());
                Thread.Sleep(2500);
                probe.Exit(1, Alloc.Mark());
                Watchdog.Beat(System.Diagnostics.Stopwatch.GetTimestamp());
                Thread.Sleep(450);
            }
            finally
            {
                Watchdog.Stop();
                Watchdog.Paused = paused;
                Watchdog.Alert = alert;
                Watchdog.Idle = idle;
                Profiler.Touched.Clear();
            }

            try
            {
                FileInfo[] files = folder.Exists ? folder.GetFiles("freeze-*.txt") : new FileInfo[0];
                Check(files.Length == 1, "one freeze file, got " + files.Length);
                string text = File.ReadAllText(files[0].FullName);
                Check(text.Contains("SlowPlugin  ServerEvents.RoundStarted -> Slow.OnStart"), "names what ran");
                Check(text.Contains("threads, CPU over the last"), "thread sample");
                lock (alerts)
                    Check(alerts.Count == 1 && alerts[0].Contains("inside SlowPlugin"), "console alert: " + string.Join(" | ", alerts));

                string resumed = null;
                while (Watchdog.TryTakeMessage(out string message))
                {
                    if (message.Contains("running again"))
                        resumed = message;
                }

                Check(resumed != null, "says when frames run again");
                Check(resumed.Contains("stuck for 2."), "length of the hang, not of the watchdog's wait: " + resumed);
            }
            finally
            {
                if (folder.Exists)
                    folder.Delete(true);
            }
        }

        private static void WatchdogPaused()
        {
            DirectoryInfo folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "hotspot-freeze-" + Guid.NewGuid().ToString("N")));
            Func<bool> paused = Watchdog.Paused;
            Action<string> alert = Watchdog.Alert;
            Watchdog.Paused = () => true;
            Watchdog.Alert = _ => { };
            try
            {
                Watchdog.Start(0.3, folder);
                Thread.Sleep(1200);
            }
            finally
            {
                Watchdog.Stop();
                Watchdog.Paused = paused;
                Watchdog.Alert = alert;
            }

            Check(!folder.Exists, "no freeze file while restarting");
        }

        private static void WatchdogIdle()
        {
            DirectoryInfo folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "hotspot-freeze-" + Guid.NewGuid().ToString("N")));
            Func<bool> paused = Watchdog.Paused;
            Func<bool> idle = Watchdog.Idle;
            Action<string> alert = Watchdog.Alert;
            double idleSeconds = Watchdog.IdleSeconds;
            int alerts = 0;
            bool idling = true;
            Watchdog.Paused = () => false;
            Watchdog.Idle = () => Volatile.Read(ref idling);
            Watchdog.Alert = _ => Interlocked.Increment(ref alerts);
            Watchdog.IdleSeconds = 1.5;
            while (Watchdog.TryTakeMessage(out _))
            {
            }

            void Beat() => Watchdog.Beat(Stopwatch.GetTimestamp());
            try
            {
                Watchdog.Start(0.6, folder);
                for (int i = 0; i < 3; i++)
                {
                    Thread.Sleep(900);
                    Beat();
                }

                Check(Volatile.Read(ref alerts) == 0, "slow idle frames aren't a hang");

                // Woken 900 ms after the last idle frame, longer than the normal limit.
                Thread.Sleep(900);
                Volatile.Write(ref idling, false);
                Thread.Sleep(350);
                Beat();
                Thread.Sleep(300);
                Beat();
                Check(Volatile.Read(ref alerts) == 0, "leaving idle mode isn't a hang");

                Volatile.Write(ref idling, true);
                Thread.Sleep(300);
                Beat();
                Thread.Sleep(3200);
                Check(Volatile.Read(ref alerts) == 1, "a hang while idle is reported once, got " + alerts);

                // A player who joins after it ends idle mode in the same moment.
                Volatile.Write(ref idling, false);
                Beat();
                Thread.Sleep(400);
                Check(Watchdog.TryTakeMessage(out string message) && message.Contains("stuck for 3."), "says when it runs again: " + message);
            }
            finally
            {
                Watchdog.Stop();
                Watchdog.Paused = paused;
                Watchdog.Idle = idle;
                Watchdog.Alert = alert;
                Watchdog.IdleSeconds = idleSeconds;
                if (folder.Exists)
                    folder.Delete(true);
            }
        }

        private static void TopArguments()
        {
            CommandArgs.ParseTop(new string[0], out TopOrder order, out int count, out string owner);
            Check(order == TopOrder.Time && count == CommandArgs.DefaultTop && owner == null, "bare top");

            CommandArgs.ParseTop(new[] { "4", "HotspotLab" }, out order, out count, out owner);
            Check(order == TopOrder.Time && count == 4 && owner == "HotspotLab", "old syntax n and plugin");

            CommandArgs.ParseTop(new[] { "HotspotLab" }, out order, out count, out owner);
            Check(count == CommandArgs.DefaultTop && owner == "HotspotLab", "old syntax plugin only");

            CommandArgs.ParseTop(new[] { "max" }, out order, out _, out owner);
            Check(order == TopOrder.Max && owner == null, "max alone is a mode, not a plugin");

            CommandArgs.ParseTop(new[] { "ALLOC", "5", "Lab" }, out order, out count, out owner);
            Check(order == TopOrder.Alloc && count == 5 && owner == "Lab", "mode first, any case");

            CommandArgs.ParseTop(new[] { "10", "Lab", "calls" }, out order, out count, out owner);
            Check(order == TopOrder.Calls && count == 10 && owner == "Lab", "mode last");

            CommandArgs.ParseTop(new[] { "9999" }, out _, out count, out owner);
            Check(count == 200 && owner == null, "count is capped: " + count);

            CommandArgs.ParseTop(new[] { "0" }, out _, out count, out owner);
            Check(count == CommandArgs.DefaultTop && owner == null, "zero means the default, like 1.1: " + count + " " + owner);

            CommandArgs.ParseTop(new[] { "-3" }, out _, out count, out owner);
            Check(count == CommandArgs.DefaultTop && owner == null, "negative means the default: " + count + " " + owner);

            CommandArgs.ParseTop(new[] { "5", "914" }, out _, out count, out owner);
            Check(count == 5 && owner == "914", "a second number is a plugin name: " + count + " " + owner);
        }

        private static void TopSortModes()
        {
            List<Report.ProbeSnapshot> probes = new List<Report.ProbeSnapshot>
            {
                // 10 s: busy 5 ms/s, spiky 1 ms/s with an 80 ms call, chatty 0.5 ms/s, garbage 2 ms/s.
                new Report.ProbeSnapshot { Owner = "LabA", What = "busy", Calls = 600, TotalMs = 50, MaxMs = 0.5, HeapBytes = 0 },
                new Report.ProbeSnapshot { Owner = "LabA", What = "spiky", Calls = 1, TotalMs = 10, MaxMs = 80, HeapBytes = 1024 },
                new Report.ProbeSnapshot { Owner = "Other", What = "chatty", Calls = 9000, TotalMs = 5, MaxMs = 0.1, HeapBytes = 2048 },
                new Report.ProbeSnapshot { Owner = "LabB", What = "garbage", Calls = 600, TotalMs = 20, MaxMs = 1, HeapBytes = 400 * 1024 },
                new Report.ProbeSnapshot { Owner = "LabA", What = "never ran" },
            };

            Check(Rows(Report.FormatTop(probes, 10, 10)) == "busy,garbage,spiky,chatty", "ms/s: " + Rows(Report.FormatTop(probes, 10, 10)));
            Check(Rows(Report.FormatTop(probes, 10, 10, TopOrder.Max)) == "spiky,garbage,busy,chatty", "max");
            Check(Rows(Report.FormatTop(probes, 10, 10, TopOrder.Alloc)) == "garbage,chatty,spiky,busy", "alloc");
            Check(Rows(Report.FormatTop(probes, 10, 10, TopOrder.Calls)) == "chatty,busy,garbage,spiky", "calls, tie broken by own time");

            Check(Rows(Report.FormatTop(probes, 10, 2, TopOrder.Max, "lab")) == "spiky,garbage", "filter and count together");
            Check(Rows(Report.FormatTop(probes, 10, 1, TopOrder.Calls, "LabA")) == "busy", "filter keeps only that plugin");

            Check(Report.FormatTop(probes, 10, 5).StartsWith("Most expensive over 10 s, by ms/s:"), "header names the default order");
            Check(Report.FormatTop(probes, 10, 5, TopOrder.Max).StartsWith("Most expensive over 10 s, by max ms:"), "header max");
            Check(Report.FormatTop(probes, 10, 5, TopOrder.Alloc).StartsWith("Most expensive over 10 s, by KB/s:"), "header alloc");
            Check(Report.FormatTop(probes, 10, 5, TopOrder.Calls).StartsWith("Most expensive over 10 s, by calls:"), "header calls");
            Check(Report.FormatTop(probes, 10, 5, TopOrder.Max, "Nobody") == "Nothing measured for 'Nobody' yet.", "empty filter result");
        }

        private static Report.SpikeSnapshot Spike(double frameMs, double measuredMs)
        {
            return new Report.SpikeSnapshot { At = new DateTime(2026, 12, 20, 12, 0, 0), FrameMs = frameMs, MeasuredMs = measuredMs, BudgetMs = 20 };
        }

        private static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

        private static void DeepTipOnSpikes()
        {
            // 100 ms frame, 10 ms timed, 20 ms normal: 70 ms unseen, more than half.
            List<Report.SpikeSnapshot> unseen = new List<Report.SpikeSnapshot> { Spike(100, 10), Spike(120, 5) };
            string text = Report.FormatSpikes(unseen, 0, Noon);
            Check(Count(text, Report.DeepTip) == 1, "tip once for two spikes:\n" + text);
            Check(text.TrimEnd().EndsWith(Report.DeepTip), "tip comes after the spikes");

            Check(!Report.FormatSpikes(unseen, 3, Noon).Contains("hotspot deep on"), "no tip while deep timing is on");

            // 100 ms frame, 40 ms timed: 40 ms unseen, under half.
            Check(!Report.FormatSpikes(new List<Report.SpikeSnapshot> { Spike(100, 40) }, 0, Noon).Contains("hotspot deep on"), "no tip when most of the frame was timed");

            // Exactly half is not more than half.
            Check(!Report.FormatSpikes(new List<Report.SpikeSnapshot> { Spike(100, 30) }, 0, Noon).Contains("hotspot deep on"), "no tip at exactly half");

            Check(Count(Report.FormatSpikes(new List<Report.SpikeSnapshot> { Spike(100, 40), Spike(100, 5) }, 0, Noon), Report.DeepTip) == 1, "one unseen spike among others is enough");
            Check(Report.FormatSpikes(new List<Report.SpikeSnapshot>(), 0, Noon) == "No spikes yet.", "no tip without spikes");

            Report.SpikeSnapshot collected = Spike(100, 10);
            collected.Gc = true;
            Check(!Report.FormatSpikes(new List<Report.SpikeSnapshot> { collected }, 0, Noon).Contains("hotspot deep on"), "no tip when a garbage collection ran in the spike");
            Check(Count(Report.FormatSpikes(new List<Report.SpikeSnapshot> { collected, Spike(100, 10) }, 0, Noon), Report.DeepTip) == 1, "but a spike without one still counts");

            Report.Snapshot snapshot = new Report.Snapshot { At = new DateTime(2026, 12, 20, 12, 0, 0), Seconds = 10, Spikes = unseen };
            Check(Count(Report.Format(snapshot, new string[0]), Report.DeepTip) == 1, "report file has the tip under its spikes");
            snapshot.TimedMethods = 5;
            Check(Count(Report.Format(snapshot, new string[0]), Report.DeepTip) == 0, "and not with deep timing on");
        }

        private static readonly DateTime Noon = new DateTime(2026, 12, 20, 12, 0, 0);

        private static void VerdictBlame()
        {
            Report.SpikeSnapshot slept = Blamed(98, 80.5, 81);
            Check(Stutter(slept).EndsWith("(98 ms). Mostly Lab (Lab.Handler), 80.5 ms."), "a handler that filled the frame: " + Stutter(slept));

            // Seen on the test server: the game was busy for 3.5 s and a 0.6 ms coroutine ran in that frame.
            Report.SpikeSnapshot game = Blamed(3559, 0.6, 0.8);
            Check(Stutter(game).EndsWith("(3559 ms). Mostly things Hotspot doesn't time, see 'hotspot spikes'."), "0.6 of 3559 ms: " + Stutter(game));
            Check(Report.SpikeWarning(game) == "Frame took 3559 ms (0 players), mostly things Hotspot doesn't time. Run 'hotspot spikes' for details.", Report.SpikeWarning(game));
            Check(Report.Verdict(20, 60, 600, 1, Noon, game) == "Lagging: the server makes 20.0 of 60 ticks a second.", "no name when lagging either");
            Check(Report.Verdict(20, 60, 600, 1, Noon, slept).EndsWith("The last slow frame was mostly Lab (Lab.Handler), 80.5 ms."), "but a real one is named");
            Check(Report.SpikeWarning(slept) == "Frame took 98 ms (0 players), biggest: 80.5 ms  Lab  Lab.Handler. Run 'hotspot spikes' for details.", Report.SpikeWarning(slept));

            // Almost every frame of several seconds has a collection in it. It doesn't explain them.
            game.Gc = slept.Gc = true;
            Check(Stutter(game).EndsWith("Mostly things Hotspot doesn't time, see 'hotspot spikes'. A garbage collection ran in that frame."), "collection next to unseen time: " + Stutter(game));
            Check(Stutter(slept).EndsWith("Mostly Lab (Lab.Handler), 80.5 ms. A garbage collection ran in that frame."), "collection next to a slow handler: " + Stutter(slept));

            Check(Stutter(Blamed(100, 20, 80)).EndsWith("No single call stands out, see 'hotspot spikes'."), "many small calls");
            Check(Stutter(Blamed(50, 17, 49.5)).Contains("No single call stands out"), "one of three equal calls isn't to blame");
            Check(Stutter(Blamed(17.2, 1.5, 1.5)).Contains("Barely longer than a normal frame"), "threshold right above a normal frame");

            Report.SpikeSnapshot empty = Blamed(98, 0, 0);
            empty.Top.Clear();
            Check(Stutter(empty).EndsWith("Nothing Hotspot times ran in it, see 'hotspot spikes'."), "nothing timed");

            Check(Report.Verdict(60, 60, 600, 1, Noon.AddMinutes(6), slept) == "Running smoothly.", "an old spike is history");
            Check(Report.Verdict(60, 60, 600, 0, Noon, null) == "Running smoothly.", "no spike at all");

            Check(Report.HasCulprit(Blamed(100, 41.7, 41.7)) && !Report.HasCulprit(Blamed(100, 41.6, 41.6)), "half of the time over a normal frame");
            Check(!Report.HasCulprit(Blamed(12, 0.1, 0.1)), "a threshold below a normal frame doesn't blame everything");
        }

        private static void SpikeFromProbes()
        {
            Probe Ran(string owner, double ms) => new Probe(ProbeKind.Event, owner, "Handler") { FrameTicks = (long)(ms / Probe.TicksToMs) };
            Spike spike = new Spike { At = Noon, FrameMs = 98, BudgetMs = 16.7 };
            spike.AddCalls(new[] { Ran("Small", 2), Ran("Big", 70), Ran("Medium", 9) });

            Report.SpikeSnapshot snap = Report.Snap(spike);
            Check(Math.Abs(snap.TopMs - 70) < 0.01 && Math.Abs(snap.MeasuredMs - 81) < 0.01, $"biggest {snap.TopMs}, all {snap.MeasuredMs}");
            Check(snap.Top.Count == 3 && snap.Top[0].EndsWith("  Big  Handler") && snap.Top[2].EndsWith("  Small  Handler"), "longest first");
            Check(Report.HasCulprit(snap), "a recorded spike can name its culprit");
        }

        private static Report.SpikeSnapshot Blamed(double frame, double top, double measured) => new Report.SpikeSnapshot
        {
            At = Noon.AddSeconds(-10),
            FrameMs = frame,
            BudgetMs = 16.7,
            TopMs = top,
            MeasuredMs = measured,
            Top = new List<string> { $"{top:0.0} ms  Lab  Lab.Handler" },
        };

        private static string Stutter(Report.SpikeSnapshot last) => Report.Verdict(60, 60, 600, 1, Noon, last);

        private static void DatedTimes()
        {
            Report.SpikeSnapshot today = Spike(100, 40);
            Report.SpikeSnapshot yesterday = Spike(100, 40);
            today.At = Noon.AddMinutes(-1);
            yesterday.At = Noon.AddHours(-13);
            string spikes = Report.FormatSpikes(new List<Report.SpikeSnapshot> { today, yesterday }, 0, Noon);
            Check(spikes.StartsWith("11:59:00  100 ms"), "today stays short: " + spikes);
            Check(spikes.Contains("\n2026-12-19 23:00:00  100 ms"), "yesterday has its date: " + spikes);

            TimelineBucket At(DateTime at) => new TimelineBucket { At = at, Frames = 1, TotalMs = 17, MaxMs = 20 };
            string[] rows = Report.FormatTimeline(new List<TimelineBucket> { At(Noon.AddHours(-13)), At(Noon) }, Noon).Replace("\r", string.Empty).Split('\n');
            CultureInfo before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("fi-FI");
            string finnish = Report.FormatSpikes(new List<Report.SpikeSnapshot> { today }, 0, Noon);
            CultureInfo.CurrentCulture = before;
            Check(finnish.StartsWith("11:59:00  "), "colons on a Finnish system: " + finnish);
            Check(rows[1].StartsWith("2026-12-19 23:00:00  ") && rows[2].StartsWith("2026-12-20 12:00:00  "), "every row is dated once one needs it");
            Check(rows[0].IndexOf("max ms") + 6 == rows[1].IndexOf("20.0") + 4, "columns still line up:\n" + rows[0] + "\n" + rows[1]);
        }

        private static void VersionAndNetwork()
        {
            Report.Snapshot snapshot = new Report.Snapshot { At = Noon, Seconds = 10, HotspotVersion = "9.8.7" };
            string text = Report.Format(snapshot, new string[0]).Replace("\r", string.Empty);
            Check(text.StartsWith("Hotspot report, 2026-12-20 12:00:00\nHotspot 9.8.7\nGame "), "version line");
            Check(!text.Contains("network capture"), "no section without a capture");

            snapshot.Network = "Outgoing traffic over 15 s, 40.0 KB/s in total:";
            snapshot.NetworkStarted = Noon.AddMinutes(-3);
            text = Report.Format(snapshot, new string[0]).Replace("\r", string.Empty);
            Check(text.Contains("\nLast network capture, started 11:57:00:\nOutgoing traffic over 15 s, 40.0 KB/s in total:\n\nHarmony patches:"), "capture before the patches:\n" + text);

            snapshot.NetworkStarted = Noon.AddDays(-1);
            Check(Report.Format(snapshot, new string[0]).Contains("started 2026-12-19 12:00:00:"), "yesterday's capture has its date");
        }

        private static void NetworkCaptureStops()
        {
            long second = Stopwatch.Frequency;
            long before = Stopwatch.GetTimestamp();
            NetworkCapture.Start(30);
            long after = Stopwatch.GetTimestamp();
            NetworkCapture.StopIfDue(before + 29 * second);
            Check(NetworkCapture.Running, "still recording after 29 s");
            NetworkCapture.StopIfDue(after + 30 * second);
            Check(!NetworkCapture.Running, "over after 30 s");
            List<string> console = new List<string>();
            List<string> admin = new List<string>();
            Outbox.Deliver((text, ok) => console.Add(text));
            Check(console.Count == 1 && console[0] == "Nothing was sent while recording.", "a console capture ends in the console");

            NetworkCapture.Start(5, (text, ok) => admin.Add(text));
            NetworkCapture.StopIfDue(Stopwatch.GetTimestamp() + 6 * second);
            Outbox.Deliver((text, ok) => console.Add(text));
            Check(console.Count == 1 && admin.Count == 1, "an admin's capture goes to the admin only");

            NetworkCapture.Start(5);
            before = Stopwatch.GetTimestamp();
            NetworkCapture.Start(60);
            NetworkCapture.StopIfDue(before + 10 * second);
            Check(NetworkCapture.Running, "a new recording isn't cut short by the old one");
            NetworkCapture.Stop();
            Outbox.Deliver((text, ok) => console.Add(text));
            Check(!NetworkCapture.Running && console.Count == 1, "stopped by hand, without a result");
        }

        private static void DeepArguments()
        {
            Check(CommandArgs.ParseDeep("on") == (DeepParts.Patches | DeepParts.Components), "on is both");
            Check(CommandArgs.ParseDeep("ON") == (DeepParts.Patches | DeepParts.Components), "any case");
            Check(CommandArgs.ParseDeep("patches") == DeepParts.Patches, "patches alone");
            Check(CommandArgs.ParseDeep("components") == DeepParts.Components, "components alone");
            Check(CommandArgs.ParseDeep("off") == DeepParts.Off, "off");
            Check(CommandArgs.ParseDeep("") == DeepParts.None && CommandArgs.ParseDeep(null) == DeepParts.None && CommandArgs.ParseDeep("all") == DeepParts.None, "anything else shows help");
            Check(Report.DeepTip.Contains("'hotspot deep on'"), "the tip names the real command");
        }

        // The "what" column of each row, in order.
        private static string Rows(string top)
        {
            return string.Join(",", top.Split('\n').Skip(2).Select(l => l.TrimEnd().Split(new[] { "  " }, StringSplitOptions.RemoveEmptyEntries).Last()));
        }

        private static void ShareUrlAndJson()
        {
            Check(Share.NormalizeEndpoint("https://hotspot.enzoku.com") == "https://hotspot.enzoku.com/api/reports", "plain origin");
            Check(Share.NormalizeEndpoint("https://hotspot.enzoku.com/") == "https://hotspot.enzoku.com/api/reports", "trailing slash");
            Check(Share.NormalizeEndpoint("http://127.0.0.1:8787/api/reports") == "http://127.0.0.1:8787/api/reports", "already full path");
            Check(Share.NormalizeEndpoint("") == null && Share.NormalizeEndpoint("   ") == null, "empty disables sharing");
            Check(Share.NormalizeEndpoint("file:///C:/temp") == null && Share.NormalizeEndpoint("not a url") == null, "rejects non-http schemes");

            string ok = "{\"id\":\"ab12cd34\",\"url\":\"https:\\/\\/hotspot.enzoku.com\\/ab12cd34\",\"bytes\":123}";
            Check(Share.ExtractJsonString(ok, "url") == "https://hotspot.enzoku.com/ab12cd34", "reads escaped url");
            Check(Share.ExtractJsonString(ok, "id") == "ab12cd34", "reads id");
            Check(Share.ExtractJsonString("{\"error\":\"Rate limit exceeded.\"}", "error") == "Rate limit exceeded.", "reads error");
            Check(Share.ExtractJsonString(ok, "missing") == null, "missing key is null");
        }

        private static void StartupLines()
        {
            string header = Startup.Header("1.5.0", false);
            Check(header.StartsWith("Hotspot 1.5.0 \u2500") && header.EndsWith("\u2500 by enzoku.com"), header);
            Check(Startup.Header("1.5.0", true).Length == header.Length, "same width when up to date");
            Check(Startup.Header("1.5.0-a-very-long-beta-name-that-somebody-came-up-with", true).Contains("\u2500\u2500\u2500 by"), "long versions keep the rule");

            string body = Startup.Body(214, 18, 0, true, true, true);
            Check(body.StartsWith("Timing   214 event handlers from 18 plugins, coroutines\nStatus "), body);
            Check(!body.Contains("Off"), "nothing is off");
            Check(Startup.Body(1, 1, 1, true, true, true).StartsWith("Timing   1 event handler from 1 plugin, coroutines, 1 patch or component method\n"), "singular");
            Check(Startup.Body(0, 0, 0, false, true, false).StartsWith("Timing   coroutines\nOff      event handlers, freeze files\n"), "off row");
            Check(Startup.Body(0, 0, 0, false, false, true).StartsWith("Off      event handlers, coroutines\n"), "nothing timed");
        }

        private static void LogoRows()
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            foreach (DateTime day in new[] { new DateTime(2027, 2, 1), new DateTime(2026, 12, 24), new DateTime(2026, 12, 31), new DateTime(2027, 3, 28), new DateTime(2027, 7, 4), new DateTime(2027, 10, 31) })
            {
                List<KeyValuePair<string, ConsoleColor>> lines = Startup.Lines(Logo.For(day), "1.5.0", true, "Timing\nStatus");
                Check(lines.Count == 9 && lines[0].Key.StartsWith("[INFO] [Hotspot]"), "lines on " + day);
                foreach (KeyValuePair<string, ConsoleColor> line in lines)
                {
                    Check(line.Key.Length <= 80 && line.Key[0] != ' ', "too wide or trimmed: " + line.Key);
                    foreach (int page in new[] { 437, 850 })
                    {
                        System.Text.Encoding console = System.Text.Encoding.GetEncoding(page);
                        Check(console.GetString(console.GetBytes(line.Key)) == line.Key, page + " can't show: " + line.Key);
                    }
                }
            }

            List<KeyValuePair<string, ConsoleColor>> small = Startup.Lines(null, "1.5.0", false, "Timing");
            Check(small.Count == 2 && small[0].Key.StartsWith("[INFO] [Hotspot] Hotspot 1.5.0 "), "small block");
            Check(Startup.Lines(Logo.Normal, "1.5.0", false, "Timing")[7].Key == "Hotspot 1.5.0 by enzoku.com", "no greeting, not up to date");
        }

        private static void LogoDays()
        {
            void Is(string date, string greeting)
            {
                DateTime day = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddHours(23.9);
                Check(Logo.For(day).Greeting == greeting, date + ": " + Logo.For(day).Greeting);
            }

            Is("2026-11-30", null);
            Is("2026-12-01", "Merry Christmas!");
            Is("2026-12-26", "Merry Christmas!");
            Is("2026-12-27", null);
            Is("2026-12-29", null);
            Is("2026-12-30", "Happy New Year 2027!");
            Is("2027-01-02", "Happy New Year 2027!");
            Is("2027-01-03", null);
            Is("2027-03-25", null);
            Is("2027-03-26", "Happy Easter!");
            Is("2027-03-29", "Happy Easter!");
            Is("2027-03-30", null);
            Is("2027-07-02", null);
            Is("2027-07-03", "Happy 4th of July!");
            Is("2027-07-05", null);
            Is("2027-10-23", null);
            Is("2027-10-24", "Happy Halloween!");
            Is("2027-10-31", "Happy Halloween!");
            Is("2027-11-01", null);

            // Published dates, with the earliest and the latest possible Easter among them.
            foreach (string easter in new[] { "1818-03-22", "1943-04-25", "2000-04-23", "2008-03-23", "2024-03-31", "2025-04-20", "2026-04-05", "2027-03-28", "2038-04-25" })
                Check(Logo.EasterSunday(int.Parse(easter.Substring(0, 4))).ToString("yyyy-MM-dd") == easter, "Easter " + easter);
        }

        private static void UpdateVersions()
        {
            Check(Updates.IsNewer("1.4.1", "1.4.0"), "patch");
            Check(Updates.IsNewer("1.10.0", "1.9.9"), "numbers, not text");
            Check(Updates.IsNewer("2.0.0", "1.99.99"), "major");
            Check(!Updates.IsNewer("1.4.1", "1.4.1"), "same");
            Check(!Updates.IsNewer("1.4.0", "1.4.1"), "older");
            Check(Updates.IsNewer("1.5.0", "1.5.0-beta.1"), "the release after its beta");
            Check(!Updates.IsNewer("1.4.1", "1.5.0-beta.1"), "a beta isn't sent back");
            Check(!Updates.IsNewer("1.6.0-beta.1", "1.5.0"), "betas aren't announced");
            foreach (string bad in new[] { null, "", "latest", "1.5", "1.5.0.x", "1.5.0\nx", "99999999999.0.0", "v" })
                Check(Updates.Clean(bad) == null && !Updates.IsNewer(bad, "1.0.0") && !Updates.IsNewer("1.0.0", bad), "not a version: " + bad);

            Check(Updates.Clean("v1.5.0+3f2a") == "1.5.0" && Updates.Clean("v1.0.1-beta.1") == "1.0.1-beta.1", "clean");
            Check(Updates.FromLocation("https://github.com/StanleyDE/Hotspot/releases/tag/v1.4.1") == "1.4.1", "redirect");
            Check(Updates.FromLocation("https://github.com/StanleyDE/Hotspot/releases") == null, "no release yet");
            Check(Updates.FromLocation(null) == null, "no redirect");
            Check(Updates.Installed == typeof(Updates).Assembly.GetName().Version.ToString(3), "own version: " + Updates.Installed);
        }

        private static void UpdateRequests()
        {
            int port;
            using (System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            }

            string url = $"http://127.0.0.1:{port}/";
            string seen = null;
            using (System.Net.HttpListener listener = new System.Net.HttpListener())
            {
                listener.Prefixes.Add(url);
                listener.Start();
                Thread server = new Thread(() =>
                {
                    for (int i = 0; i < 6; i++)
                    {
                        System.Net.HttpListenerContext ctx = listener.GetContext();
                        seen = ctx.Request.HttpMethod + " " + ctx.Request.UserAgent;
                        string path = ctx.Request.Url.AbsolutePath;
                        if (path == "/new")
                        {
                            ctx.Response.StatusCode = 302;
                            ctx.Response.RedirectLocation = "https://github.com/StanleyDE/Hotspot/releases/tag/v9.0.0";
                        }
                        else
                        {
                            ctx.Response.StatusCode = path == "/limit" ? 429 : 200;
                        }

                        ctx.Response.Close();
                    }
                }) { IsBackground = true };
                server.Start();

                Check(Updates.Latest(url + "new") == "9.0.0", "reads the tag");
                Check(seen == "HEAD Hotspot", "sends nothing about the server: " + seen);
                Check(Updates.Latest(url + "limit") == null && Updates.Latest(url + "page") == null, "an error or a page is no version");

                Updates.Check(url + "new", "1.4.0");
                Check(Updates.TryTakeMessage(out string message), "message arrives");
                Check(message == "Hotspot 9.0.0 is out, you have 1.4.0: https://github.com/StanleyDE/Hotspot/releases/tag/v9.0.0", message);
                Updates.Check(url + "new", "1.4.0");
                Check(!Updates.TryTakeMessage(out _) && !Updates.UpToDate, "told only once");
                Updates.Check(url + "new", "9.0.0");
                Check(Updates.UpToDate && !Updates.TryTakeMessage(out _), "up to date");
                Check(server.Join(5000), "all requests came in");
            }

            // Nobody listens there any more.
            Updates.Check(url + "new", "1.4.0");
            Check(!Updates.TryTakeMessage(out _) && !Updates.UpToDate, "quiet when GitHub is gone");
        }

        private static void ShareUploadRoundtrip()
        {
            int port;
            using (System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            }

            string prefix = $"http://127.0.0.1:{port}/";
            string receivedBody = null;
            int requestCount = 0;

            using (System.Net.HttpListener listener = new System.Net.HttpListener())
            {
                listener.Prefixes.Add(prefix);
                listener.Start();

                Thread server = new Thread(() =>
                {
                    for (int i = 0; i < 3; i++)
                    {
                        System.Net.HttpListenerContext ctx = listener.GetContext();
                        requestCount++;
                        using (StreamReader reader = new StreamReader(ctx.Request.InputStream, System.Text.Encoding.UTF8))
                            receivedBody = reader.ReadToEnd();

                        byte[] responseBytes;
                        if (i == 0)
                        {
                            ctx.Response.StatusCode = 201;
                            responseBytes = System.Text.Encoding.UTF8.GetBytes("{\"id\":\"demo1234\",\"url\":\"http://127.0.0.1/demo1234\",\"deleteUrl\":\"http://127.0.0.1/demo1234#delete=abc\"}");
                        }
                        else if (i == 1)
                        {
                            ctx.Response.StatusCode = 201;
                            responseBytes = System.Text.Encoding.UTF8.GetBytes("{\"id\":\"demo1234\",\"url\":\"http://127.0.0.1/demo1234\"}");
                        }
                        else
                        {
                            ctx.Response.StatusCode = 429;
                            responseBytes = System.Text.Encoding.UTF8.GetBytes("{\"error\":\"Rate limit exceeded.\"}");
                        }

                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(responseBytes, 0, responseBytes.Length);
                        ctx.Response.Close();
                    }
                });
                server.IsBackground = true;
                server.Start();

                string endpoint = Share.NormalizeEndpoint(prefix);
                (string url, string deleteUrl) = Share.Upload(endpoint, "Hotspot report, 2026-12-20 20:00:00\n");
                Check(url == "http://127.0.0.1/demo1234", "returned url: " + url);
                Check(deleteUrl == "http://127.0.0.1/demo1234#delete=abc", "returned delete link: " + deleteUrl);
                Check(receivedBody != null && receivedBody.StartsWith("Hotspot report,", StringComparison.Ordinal), "body posted");

                (url, deleteUrl) = Share.Upload(endpoint, "Hotspot report, 2026-12-20 20:00:00\n");
                Check(url == "http://127.0.0.1/demo1234" && deleteUrl == null, "a server without delete links still works");

                string failure = null;
                try
                {
                    Share.Upload(endpoint, "Hotspot report, 2026-12-20 20:00:01\n");
                }
                catch (InvalidOperationException e)
                {
                    failure = e.Message;
                }

                server.Join(3000);
                Check(requestCount == 3, "all requests handled");
                Check(failure != null && failure.Contains("429") && failure.Contains("Rate limit exceeded."), "surfaces status and error: " + failure);
            }
        }

        private static void TimelineRingBufferAndReport()
        {
            TimelineBuffer buf = new TimelineBuffer(bucketSeconds: 10, capacity: 3);
            DateTime t0 = new DateTime(2026, 12, 21, 13, 10, 0);

            // Two frames in the same 10 s bucket.
            buf.Add(t0.AddSeconds(1), 16.0, 10, gcRan: false, slow: false);
            buf.Add(t0.AddSeconds(7), 24.0, 12, gcRan: true, slow: false);

            // Gap of 20 s (e.g. IdleMode), then a slow frame in a later bucket.
            buf.Add(t0.AddSeconds(32), 86.0, 14, gcRan: false, slow: true);

            // Push 3 more buckets so the ring buffer (capacity 3) drops the oldest completed bucket.
            buf.Add(t0.AddSeconds(41), 15.0, 14, gcRan: false, slow: false);
            buf.Add(t0.AddSeconds(51), 16.0, 15, gcRan: false, slow: false);
            buf.Add(t0.AddSeconds(61), 17.0, 16, gcRan: false, slow: false);

            List<TimelineBucket> snap = buf.Snapshot();
            // 3 completed (30s, 40s, 50s) + 1 current (60s) = 4; oldest (00s) was dropped.
            Check(snap.Count == 4, "wrapped count: " + snap.Count);
            Check(snap[0].At == t0.AddSeconds(30), "oldest kept is 13:10:30: " + snap[0].At.ToString("HH:mm:ss"));
            Check(Math.Abs(snap[0].MaxMs - 86.0) < 0.001 && snap[0].Spikes == 1 && snap[0].Players == 14, "spike bucket stats");
            Check(snap[3].At == t0.AddSeconds(60) && snap[3].Players == 16, "current bucket included");

            string formatted = Report.FormatTimeline(snap, t0);
            Check(formatted.Contains("time      avg ms   max ms  players  gc  spikes"), "header");
            Check(formatted.Contains("13:10:30   86.00     86.0       14   0       1"), "formatted spike row: " + formatted);

            Report.Snapshot reportSnap = new Report.Snapshot
            {
                At = t0.AddSeconds(65),
                GameVersion = "15.0.0",
                LabApiVersion = "2.0.0",
                Seconds = 65,
                TargetFrameRate = 60,
                Timeline = snap,
            };
            string full = Report.Format(reportSnap, Array.Empty<string>());
            Check(full.Contains("Timeline (10 s buckets, oldest first):"), "section in full report");

            buf.Clear();
            Check(buf.Count == 0 && buf.Snapshot().Count == 0, "clear empties timeline");
        }
    }
}
