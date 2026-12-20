using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Hotspot
{
    // CPU use per OS thread between two calls. On Linux the names come from /proc, where Mono
    // puts the managed thread name (cut to 15 characters). Windows doesn't give names out.
    internal static class Threads
    {
        private static readonly object Sync = new object();
        private static Dictionary<int, double> _lastCpu = new Dictionary<int, double>();
        private static DateTime _lastAt = DateTime.UtcNow;

        public static List<string> Sample(int max)
        {
            List<(int Id, string Name, double Percent, double CpuMs)> rows = new List<(int, string, double, double)>();
            int count;
            double wallMs;

            lock (Sync)
            {
                Dictionary<int, (string Name, double CpuMs)> now = File.Exists("/proc/self/stat") ? ReadProc() : ReadProcess();
                DateTime at = DateTime.UtcNow;
                count = now.Count;
                wallMs = Math.Max((at - _lastAt).TotalMilliseconds, 1);

                foreach (KeyValuePair<int, (string Name, double CpuMs)> pair in now)
                {
                    double before = _lastCpu.TryGetValue(pair.Key, out double b) ? b : 0;
                    double delta = Math.Max(0, pair.Value.CpuMs - before);
                    rows.Add((pair.Key, pair.Value.Name, delta / wallMs * 100, pair.Value.CpuMs));
                }

                _lastCpu = now.ToDictionary(p => p.Key, p => p.Value.CpuMs);
                _lastAt = at;
            }

            // Mono on Windows returns no threads from Process.Threads. Hosts run Linux, where /proc works.
            if (count == 0)
                return new List<string> { "CPU per thread isn't available on this system." };

            List<string> lines = new List<string>
            {
                $"{count} threads, CPU over the last {wallMs / 1000:0.#} s (100% = one full core):",
            };

            foreach (var row in rows.OrderByDescending(r => r.Percent).ThenByDescending(r => r.CpuMs).Take(max))
                lines.Add($"  {row.Percent,6:0.0}%  {row.Id,-7} {row.Name}");

            return lines;
        }

        private static Dictionary<int, (string, double)> ReadProc()
        {
            Dictionary<int, (string, double)> result = new Dictionary<int, (string, double)>();

            foreach (string dir in Directory.GetDirectories("/proc/self/task"))
            {
                try
                {
                    (string name, double cpu) = ParseStat(File.ReadAllText(Path.Combine(dir, "stat")));
                    int id = int.Parse(Path.GetFileName(dir));
                    result[id] = (id == Pid ? name + " (main)" : name, cpu);
                }
                catch (Exception e) when (e is IOException || e is FormatException || e is ArgumentException || e is IndexOutOfRangeException)
                {
                    // The thread ended while we were reading it.
                }
            }

            return result;
        }

        // One line of /proc/<pid>/task/<tid>/stat. Returns the thread name and CPU time in ms.
        internal static (string Name, double CpuMs) ParseStat(string stat)
        {
            const double tickMs = 10; // USER_HZ is 100 on every Linux a game host will run

            // The name sits in brackets and can contain spaces and brackets, so split after the last one.
            int open = stat.IndexOf('(');
            int close = stat.LastIndexOf(')');
            string name = stat.Substring(open + 1, close - open - 1);
            string[] rest = stat.Substring(close + 2).Split(' ');

            // rest[0] is field 3 (state), so utime (14) and stime (15) are rest[11] and rest[12].
            return (name, (long.Parse(rest[11]) + long.Parse(rest[12])) * tickMs);
        }

        private static Dictionary<int, (string, double)> ReadProcess()
        {
            Dictionary<int, (string, double)> result = new Dictionary<int, (string, double)>();
            using (Process process = Process.GetCurrentProcess())
            {
                foreach (ProcessThread thread in process.Threads)
                {
                    try
                    {
                        result[thread.Id] = (thread.Id == CurrentOsThread ? "main" : string.Empty, thread.TotalProcessorTime.TotalMilliseconds);
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is NotSupportedException)
                    {
                    }
                }
            }

            return result;
        }

        // Set on the main thread when the plugin starts.
        public static int CurrentOsThread;

        private static readonly int Pid = Process.GetCurrentProcess().Id;
    }
}
