using System;
using System.Collections.Generic;

namespace Hotspot
{
    internal sealed class TimelineBucket
    {
        public DateTime At;
        public int Frames;
        public double TotalMs;
        public double MaxMs;
        public int Players;
        public int Gc;
        public int Spikes;

        public double AvgMs => Frames > 0 ? TotalMs / Frames : 0;

        public TimelineBucket Clone() => new TimelineBucket
        {
            At = At,
            Frames = Frames,
            TotalMs = TotalMs,
            MaxMs = MaxMs,
            Players = Players,
            Gc = Gc,
            Spikes = Spikes,
        };
    }

    // Lightweight fixed-size ring buffer of time buckets (default: 10 s buckets over 30 min).
    // Only non-skipped frames are fed in, so IdleMode and round restarts leave clean gaps instead
    // of polluting averages or inflating memory.
    internal sealed class TimelineBuffer
    {
        private readonly int _bucketSeconds;
        private readonly TimelineBucket[] _ring;
        private int _next;
        private int _filled;
        private TimelineBucket _current;

        public TimelineBuffer(int bucketSeconds = 10, int capacity = 180)
        {
            _bucketSeconds = Math.Max(1, bucketSeconds);
            _ring = new TimelineBucket[Math.Max(1, capacity)];
        }

        public int BucketSeconds => _bucketSeconds;

        public int Count => _filled + (_current != null && _current.Frames > 0 ? 1 : 0);

        public void Add(DateTime at, double frameMs, int players, bool gcRan, bool slow)
        {
            DateTime start = Align(at, _bucketSeconds);
            if (_current == null)
            {
                _current = new TimelineBucket { At = start, Players = players };
            }
            else if (start > _current.At)
            {
                if (_current.Frames > 0)
                    Push(_current);
                _current = new TimelineBucket { At = start, Players = players };
            }

            _current.Frames++;
            _current.TotalMs += frameMs;
            if (frameMs > _current.MaxMs)
                _current.MaxMs = frameMs;
            if (players > _current.Players)
                _current.Players = players;
            if (gcRan)
                _current.Gc++;
            if (slow)
                _current.Spikes++;
        }

        public List<TimelineBucket> Snapshot()
        {
            List<TimelineBucket> result = new List<TimelineBucket>(Count);
            if (_filled > 0)
            {
                int start = _filled < _ring.Length ? 0 : _next;
                for (int i = 0; i < _filled; i++)
                {
                    TimelineBucket b = _ring[(start + i) % _ring.Length];
                    if (b != null)
                        result.Add(b.Clone());
                }
            }

            if (_current != null && _current.Frames > 0)
                result.Add(_current.Clone());

            return result;
        }

        public void Clear()
        {
            Array.Clear(_ring, 0, _ring.Length);
            _next = 0;
            _filled = 0;
            _current = null;
        }

        private void Push(TimelineBucket bucket)
        {
            _ring[_next] = bucket;
            _next = (_next + 1) % _ring.Length;
            if (_filled < _ring.Length)
                _filled++;
        }

        internal static DateTime Align(DateTime at, int bucketSeconds)
        {
            long ticks = TimeSpan.TicksPerSecond * bucketSeconds;
            long aligned = at.Ticks - (at.Ticks % ticks);
            return new DateTime(aligned, at.Kind);
        }
    }

    internal static class Timeline
    {
        public const int DefaultBucketSeconds = 10;
        public const int DefaultCapacity = 180; // 30 minutes at 10 s per bucket.

        private static readonly TimelineBuffer Buffer = new TimelineBuffer(DefaultBucketSeconds, DefaultCapacity);

        public static void Add(DateTime at, double frameMs, int players, bool gcRan, bool slow)
            => Buffer.Add(at, frameMs, players, gcRan, slow);

        public static List<TimelineBucket> Snapshot() => Buffer.Snapshot();

        public static void Clear() => Buffer.Clear();
    }
}
