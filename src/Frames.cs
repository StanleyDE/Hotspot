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
        public int Players;
        public bool Gc;
        public List<string> Top = new List<string>();
    }

    internal static class Frames
    {
        // About one minute at 60 ticks per second.
        private const int Window = 3600;

        private static readonly float[] Recent = new float[Window];
        private static int _next;
        private static int _filled;

        public static long Count;
        public static double TotalMs;
        public static double WorstMs;
        public static long Slow;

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
        }

        public static int Filled => _filled;

        public static double RecentAverage()
        {
            if (_filled == 0)
                return 0;

            double sum = 0;
            for (int i = 0; i < _filled; i++)
                sum += Recent[i];

            return sum / _filled;
        }

        public static double RecentPercentile(double p)
        {
            if (_filled == 0)
                return 0;

            float[] copy = new float[_filled];
            Array.Copy(Recent, copy, _filled);
            Array.Sort(copy);
            int index = (int)Math.Ceiling(p * _filled) - 1;
            return copy[Math.Max(0, Math.Min(_filled - 1, index))];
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

    internal sealed class FrameClock : MonoBehaviour
    {
        public Config Config;

        private long _last;
        private int _gcCount;
        private float _nextLog;

        private void Start()
        {
            _last = Stopwatch.GetTimestamp();
            _gcCount = GC.CollectionCount(0);
        }

        private void Update()
        {
            long now = Stopwatch.GetTimestamp();
            double ms = (now - _last) * Probe.TicksToMs;
            _last = now;

            int gc = GC.CollectionCount(0);
            bool gcRan = gc != _gcCount;
            _gcCount = gc;

            bool slow = ms >= Config.SpikeThresholdMs;
            Frames.Add((float)ms, slow);

            if (slow)
                Record(ms, gcRan);

            foreach (Probe probe in Profiler.Touched)
            {
                probe.FrameTicks = 0;
                probe.TouchedThisFrame = false;
            }

            Profiler.Touched.Clear();
        }

        private void Record(double ms, bool gcRan)
        {
            Spike spike = new Spike
            {
                At = DateTime.Now,
                FrameMs = ms,
                Gc = gcRan,
                Players = Player.Count,
            };

            foreach (Probe probe in Profiler.Touched.OrderByDescending(p => p.FrameTicks))
            {
                double probeMs = probe.FrameTicks * Probe.TicksToMs;
                spike.MeasuredMs += probeMs;
                if (spike.Top.Count < 5)
                    spike.Top.Add($"{probeMs:0.0} ms  {probe.Owner}  {probe.What}");
            }

            Spikes.Add(spike, Config.SpikeHistory);

            if (!Config.LogSpikes || Time.realtimeSinceStartup < _nextLog)
                return;

            _nextLog = Time.realtimeSinceStartup + 10f;
            string cause = spike.Top.Count > 0 ? "biggest: " + spike.Top[0] : "nothing Hotspot measures ran in that frame";
            Logger.Warn($"Frame took {ms:0} ms ({spike.Players} players{(gcRan ? ", garbage collection ran" : string.Empty)}), {cause}. Run 'hotspot spikes' for details.");
        }
    }
}
