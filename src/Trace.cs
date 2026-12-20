using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Hotspot
{
    // Records every timed call for a few seconds and writes it in the Chrome trace format.
    // ui.perfetto.dev, chrome://tracing and speedscope.app all open it and draw it as a
    // timeline, with nested calls stacked.
    internal static class Trace
    {
        private struct Entry
        {
            public Probe Probe;
            public long Start;
            public long Ticks;
        }

        // About 12 MB, allocated the first time someone records. That holds roughly half a
        // minute of a busy server. When it's full the recording stops early instead of growing.
        private const int Capacity = 1 << 19;

        private static Entry[] _entries;
        private static int _count;
        private static readonly List<(long Start, long Ticks)> FramesSeen = new List<(long, long)>();
        private static long _stopAt;

        public static bool Recording { get; private set; }

        public static bool Full => _count >= Capacity;

        public static void Start(double seconds)
        {
            _entries = _entries ?? new Entry[Capacity];
            _count = 0;
            FramesSeen.Clear();
            _stopAt = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            Recording = true;
        }

        public static void Add(Probe probe, long ticks)
        {
            if (_count >= Capacity)
                return;

            long end = Stopwatch.GetTimestamp();
            _entries[_count++] = new Entry { Probe = probe, Start = end - ticks, Ticks = ticks };
        }

        // Called by the frame clock. Returns true once, when the recording just finished.
        public static bool Frame(long start, long ticks)
        {
            if (!Recording)
                return false;

            FramesSeen.Add((start, ticks));
            if (start + ticks < _stopAt && !Full)
                return false;

            Recording = false;
            return true;
        }

        public static string Write(DirectoryInfo folder)
        {
            folder.Create();
            string path = Path.Combine(folder.FullName, $"trace-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");
            long origin = FramesSeen.Count > 0 ? FramesSeen[0].Start : (_count > 0 ? _entries[0].Start : 0);
            double toUs = 1e6 / Stopwatch.Frequency;

            using (StreamWriter w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                w.Write("{\"displayTimeUnit\":\"ms\",\"traceEvents\":[");
                w.Write("{\"ph\":\"M\",\"pid\":1,\"tid\":1,\"name\":\"thread_name\",\"args\":{\"name\":\"frames\"}},");
                w.Write("{\"ph\":\"M\",\"pid\":1,\"tid\":2,\"name\":\"thread_name\",\"args\":{\"name\":\"main thread\"}}");

                foreach ((long start, long ticks) in FramesSeen)
                    Event(w, "frame", "frame", 1, (start - origin) * toUs, ticks * toUs);

                for (int i = 0; i < _count; i++)
                {
                    Entry e = _entries[i];
                    Event(w, e.Probe.What, e.Probe.Owner, 2, (e.Start - origin) * toUs, e.Ticks * toUs);
                }

                w.Write("]}");
            }

            _count = 0;
            FramesSeen.Clear();
            return path;
        }

        private static void Event(StreamWriter w, string name, string category, int tid, double ts, double dur)
        {
            w.Write(",{\"ph\":\"X\",\"pid\":1,\"tid\":");
            w.Write(tid);
            w.Write(",\"ts\":");
            w.Write(ts.ToString("0.0", CultureInfo.InvariantCulture));
            w.Write(",\"dur\":");
            w.Write(dur.ToString("0.0", CultureInfo.InvariantCulture));
            w.Write(",\"cat\":");
            Json(w, category);
            w.Write(",\"name\":");
            Json(w, name);
            w.Write('}');
        }

        internal static void Json(TextWriter w, string text)
        {
            w.Write('"');
            foreach (char c in text)
            {
                if (c == '"' || c == '\\')
                {
                    w.Write('\\');
                    w.Write(c);
                }
                else if (c < 0x20)
                {
                    w.Write("\\u");
                    w.Write(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    w.Write(c);
                }
            }

            w.Write('"');
        }
    }
}
