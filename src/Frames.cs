using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LabApi.Features.Console;
using LabApi.Features.Wrappers;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Hotspot
{
    internal sealed class Spike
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

        public void AddCalls(IEnumerable<Probe> touched)
        {
            foreach (Probe probe in touched.OrderByDescending(p => p.FrameTicks))
            {
                double probeMs = probe.FrameTicks * Probe.TicksToMs;
                MeasuredMs += probeMs;
                if (Top.Count == 0)
                    TopMs = probeMs;
                if (Top.Count < 5)
                    Top.Add($"{probeMs:0.0} ms  {probe.Owner}  {probe.What}");
            }
        }
    }

    internal static class Frames
    {
        private const double RecentMs = 60000;

        // Room for a minute at up to 270 ticks per second.
        private const int Window = 1 << 14;

        private static readonly float[] Recent = new float[Window];
        private static int _next;
        private static int _filled;

        public static long Count;
        public static double TotalMs;
        public static double WorstMs;
        public static long Slow;
        public static long AllocatedBytes;
        public static bool Restarting;

        // Hotspot is the first to hear WaitingForPlayers, and other plugins' handlers after it
        // can take seconds to load things. The restart counts as over once that frame is done.
        public static bool RestartEnding;
        internal static int ResetVersion;

        public static void Add(float ms, bool slow)
        {
            Recent[_next] = ms;
            _next = (_next + 1) % Window;
            if (_filled < Window)
                _filled++;

            Count++;
            TotalMs += ms;
            if (ms > WorstMs)
                WorstMs = ms;
            if (slow)
                Slow++;
        }

        public static void Reset()
        {
            _next = 0;
            _filled = 0;
            Count = 0;
            TotalMs = 0;
            WorstMs = 0;
            Slow = 0;
            AllocatedBytes = 0;
            ResetVersion++;
            Alloc.ResetBaseline();
            Timeline.Clear();
        }

        public static int Filled => LastMinute(out _);

        public static double RecentAverage()
        {
            int count = LastMinute(out double sum);
            return count == 0 ? 0 : sum / count;
        }

        public static double RecentPercentile(double p)
        {
            int count = LastMinute(out _);
            if (count == 0)
                return 0;

            float[] copy = new float[count];
            for (int i = 0; i < count; i++)
                copy[i] = Newest(i);

            Array.Sort(copy);
            int index = (int)Math.Ceiling(p * count) - 1;
            return copy[Math.Max(0, Math.Min(count - 1, index))];
        }

        private static float Newest(int i) => Recent[(_next - 1 - i + Window) % Window];

        // A lagging server makes fewer frames, so a fixed number of them would reach back
        // further just when it matters.
        private static int LastMinute(out double sum)
        {
            sum = 0;
            int count = 0;
            while (count < _filled && sum < RecentMs)
                sum += Newest(count++);

            return count;
        }
    }

    internal static class Spikes
    {
        private static readonly LinkedList<Spike> List = new LinkedList<Spike>();

        public static IEnumerable<Spike> Newest => List;

        public static int Count => List.Count;

        public static void Add(Spike spike, int keep)
        {
            List.AddFirst(spike);
            while (List.Count > Math.Max(1, keep))
                List.RemoveLast();
        }

        public static void Clear() => List.Clear();
    }

    // Skips idle frames, round restarts and a short settle period right after them so scene
    // loads and low idle tick rates don't show up as spikes or drag the averages down.
    internal sealed class FrameGate
    {
        private readonly int _settleFrames;
        private readonly double _restartSettleSeconds;
        private int _remaining;
        private double _restartSettleUntil = double.NegativeInfinity;

        public FrameGate(int settleFrames = 2, double restartSettleSeconds = 1.5)
        {
            _settleFrames = Math.Max(0, settleFrames);
            _restartSettleSeconds = Math.Max(0, restartSettleSeconds);
        }

        public bool ShouldSkip(bool idle, bool restarting) => ShouldSkip(idle, restarting, 0);

        public bool ShouldSkip(bool idle, bool restarting, double nowSeconds)
        {
            if (restarting)
            {
                _remaining = _settleFrames;
                _restartSettleUntil = nowSeconds + _restartSettleSeconds;
                return true;
            }

            if (idle)
            {
                _remaining = _settleFrames;
                return true;
            }

            if (nowSeconds < _restartSettleUntil)
                return true;

            if (_remaining > 0)
            {
                _remaining--;
                return true;
            }

            return false;
        }
    }

    internal sealed class FrameClock : MonoBehaviour
    {
        public Config Config;

        private readonly FrameGate _gate = new FrameGate();
        private long _last;
        private int _gcCount;
        private long _alloc;
        private int _resetVersion;
        private float _nextLog;

        private void Start()
        {
            _last = Stopwatch.GetTimestamp();
            _gcCount = GC.CollectionCount(0);
            _alloc = Alloc.Now;
            Alloc.ResetBaseline();
            _resetVersion = Frames.ResetVersion;
        }

        private void Update()
        {
            long now = Stopwatch.GetTimestamp();
            long frameStart = _last;
            double ms = (now - _last) * Probe.TicksToMs;
            _last = now;
            Watchdog.Beat(now);
            Profiler.UpdatePause();
            NetworkCapture.StopIfDue(now);

            if (Frames.RestartEnding)
            {
                Frames.RestartEnding = false;
                Frames.Restarting = false;
            }

            if (CallStack.Depth != 0)
                CallStack.Clear();

            bool reset = _resetVersion != Frames.ResetVersion;
            if (reset)
                _resetVersion = Frames.ResetVersion;

            bool skip = _gate.ShouldSkip(IdleMode.IdleModeActive, Frames.Restarting, now / (double)Stopwatch.Frequency);
            if (skip)
            {
                _alloc = Alloc.Now;
                Alloc.ResetBaseline();
                _gcCount = GC.CollectionCount(0);
            }
            else
            {
                long allocated;
                if (reset)
                {
                    _alloc = Alloc.Now;
                    Alloc.ResetBaseline();
                    allocated = 0;
                }
                else if (Alloc.Works)
                {
                    long alloc = Alloc.Now;
                    allocated = alloc - _alloc;
                    _alloc = alloc;
                }
                else
                {
                    allocated = Alloc.HeapGrowth();
                }

                Frames.AllocatedBytes += allocated;

                int gc = GC.CollectionCount(0);
                bool gcRan = !reset && gc != _gcCount;
                _gcCount = gc;

                bool slow = ms >= Config.SpikeThresholdMs;
                Frames.Add((float)ms, slow);
                Timeline.Add(DateTime.Now, ms, Player.Count, gcRan, slow);

                if (slow)
                    Record(ms, gcRan, allocated);
            }

            foreach (Probe probe in Profiler.Touched)
            {
                probe.FrameTicks = 0;
                probe.TouchedThisFrame = false;
            }

            Profiler.Touched.Clear();

            if (Trace.Frame(frameStart, now - frameStart) && HotspotPlugin.Instance != null)
                Trace.WriteInBackground(HotspotPlugin.Instance.ReportFolder);

            while (Trace.TryTakeMessage(out string traceMessage))
                LogBackground(traceMessage);

            while (Report.TryTakeMessage(out string reportMessage))
                LogBackground(reportMessage);

            while (Share.TryTakeMessage(out string shareMessage))
                LogBackground(shareMessage);

            while (Watchdog.TryTakeMessage(out string freezeMessage))
                LogBackground(freezeMessage);

            while (HotspotPlugin.Instance != null && HotspotPlugin.Instance.TryTakeUpdate(out string updateMessage))
                Logger.Warn(updateMessage);
        }

        private static void LogBackground(string message)
        {
            if (message.StartsWith("[error] ", StringComparison.Ordinal))
                Logger.Error(message.Substring(8));
            else
                Logger.Info(message);
        }

        private void Record(double ms, bool gcRan, long allocated)
        {
            Spike spike = new Spike
            {
                At = DateTime.Now,
                FrameMs = ms,
                Gc = gcRan,
                AllocatedBytes = allocated,
                Players = Player.Count,
                BudgetMs = Application.targetFrameRate > 0 ? 1000.0 / Application.targetFrameRate : 0,
                Live = Census.Line(Census.Take()),
            };

            spike.AddCalls(Profiler.Touched);
            Spikes.Add(spike, Config.SpikeHistory);

            if (!Config.LogSpikes || Time.realtimeSinceStartup < _nextLog)
                return;

            _nextLog = Time.realtimeSinceStartup + 10f;
            Logger.Warn(Report.SpikeWarning(Report.Snap(spike)));
        }
    }
}
