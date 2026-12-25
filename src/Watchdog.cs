using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Logger = LabApi.Features.Console.Logger;

namespace Hotspot
{
    // A plugin that never returns (an endless loop, .Result on a web request, a deadlock) stops
    // every frame, so the frame clock never sees it, and hosts often kill the server before
    // anyone looks. This thread notices when frames stop and writes down what was running.
    internal static class Watchdog
    {
        internal sealed class Freeze
        {
            public DateTime At;
            public double Seconds;
            public List<(string Owner, string What, double Seconds)> Running = new List<(string, string, double)>();
            public List<string> Threads = new List<string>();
        }

        private static readonly ConcurrentQueue<string> Messages = new ConcurrentQueue<string>();

        // A round restart loads a scene, which isn't a hang. Tests replace both of these, they
        // can't touch the game's types.
        internal static Func<bool> Paused = () => Volatile.Read(ref Frames.Restarting);
        internal static Func<bool> Idle = () => IdleMode.IdleModeActive;

        // An idling server makes one frame a second, so the usual few seconds would be too tight.
        // Hangs on an empty server matter as well, nobody is there to notice them.
        internal static double IdleSeconds = 10;

        private static Thread _thread;
        private static volatile bool _running;
        private static long _lastFrame;

        // The watchdog only looks four times a second, so the length of a hang comes from the
        // main thread: the longest gap between two frames since the watchdog last asked.
        private static long _longestGap;

        // Main thread only.
        public static void Beat(long now)
        {
            long gap = now - Volatile.Read(ref _lastFrame);
            if (gap > Volatile.Read(ref _longestGap))
                Volatile.Write(ref _longestGap, gap);

            Volatile.Write(ref _lastFrame, now);
        }

        public static bool TryTakeMessage(out string message) => Messages.TryDequeue(out message);

        public static void Start(double seconds, DirectoryInfo folder)
        {
            Stop();
            if (seconds <= 0)
                return;

            Volatile.Write(ref _lastFrame, Stopwatch.GetTimestamp());
            Volatile.Write(ref _longestGap, 0);
            _running = true;
            _thread = new Thread(() => Watch(seconds, folder))
            {
                IsBackground = true,
                Name = "Hotspot watchdog",
            };
            _thread.Start();
        }

        public static void Stop()
        {
            _running = false;
            _thread = null;
        }

        private static void Watch(double seconds, DirectoryInfo folder)
        {
            long stuckSince = 0;
            bool wasIdle = false;
            Thread self = Thread.CurrentThread;

            // A new thread takes the system culture; the game's own threads write 3.1, not 3,1.
            self.CurrentCulture = CultureInfo.InvariantCulture;

            while (_running && ReferenceEquals(_thread, self))
            {
                Thread.Sleep(250);

                long last = Volatile.Read(ref _lastFrame);
                long now = Stopwatch.GetTimestamp();

                if (Paused())
                {
                    Volatile.Write(ref _lastFrame, now);
                    Interlocked.Exchange(ref _longestGap, 0);
                    stuckSince = 0;
                    continue;
                }

                // Only a running main thread changes this. The last idle frame can be a second old
                // and mustn't count against the shorter limit.
                bool idle = Idle();
                if (idle != wasIdle)
                {
                    wasIdle = idle;
                    if (stuckSince == 0)
                    {
                        Volatile.Write(ref _lastFrame, now);
                        Interlocked.Exchange(ref _longestGap, 0);
                        continue;
                    }
                }

                if (stuckSince != 0)
                {
                    if (last != stuckSince)
                    {
                        double stuck = Interlocked.Exchange(ref _longestGap, 0) / (double)Stopwatch.Frequency;
                        Messages.Enqueue($"The main thread was stuck for {stuck:0.0} s and is running again.");
                        stuckSince = 0;
                    }

                    continue;
                }

                if ((now - last) / (double)Stopwatch.Frequency < (idle ? Math.Max(seconds, IdleSeconds) : seconds))
                    continue;

                stuckSince = last;
                try
                {
                    // Write and say it at once, the host may kill the server any moment. The
                    // CPU per thread needs a second of sampling and is added to the file after.
                    Freeze freeze = Capture(last);
                    string path = Write(folder, freeze);
                    Alert(Summary(freeze) + " Details in " + path);

                    Threads.Sample(0);
                    Thread.Sleep(1000);
                    freeze.Threads = Threads.Sample(12);
                    File.WriteAllText(path, Format(freeze));
                }
                catch (Exception e)
                {
                    Alert("Hotspot couldn't write the freeze report: " + e.Message);
                }
            }
        }

        // Straight to the console: the main thread that would normally log it is the one stuck.
        internal static Action<string> Alert = message => Logger.Error(message);

        private static Freeze Capture(long lastFrame)
        {
            long now = Stopwatch.GetTimestamp();
            Freeze freeze = new Freeze
            {
                At = DateTime.Now,
                Seconds = (now - lastFrame) / (double)Stopwatch.Frequency,
            };

            foreach ((Probe probe, long started) in CallStack.Snapshot())
                freeze.Running.Add((probe.Owner, probe.What, (now - started) / (double)Stopwatch.Frequency));

            return freeze;
        }

        internal static string Summary(Freeze freeze)
        {
            string where = freeze.Running.Count > 0
                ? $"inside {freeze.Running.Last().Owner} ({freeze.Running.Last().What})"
                : "in code Hotspot doesn't time";
            return $"The main thread has been stuck for {freeze.Seconds:0.0} s, {where}.";
        }

        internal static string Format(Freeze freeze)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Hotspot freeze report, {freeze.At:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"The main thread hasn't finished a frame for {freeze.Seconds:0.0} s.");
            sb.AppendLine();

            if (freeze.Running.Count > 0)
            {
                sb.AppendLine("Running right now, outermost first:");
                foreach ((string owner, string what, double seconds) in freeze.Running)
                    sb.AppendLine($"  {seconds,6:0.0} s  {owner}  {what}");
            }
            else
            {
                sb.AppendLine("Nothing Hotspot times is running. The main thread is stuck in the game, a Harmony patch or");
                sb.AppendLine("a Unity component. 'hotspot deep patches' and 'hotspot deep components' time those as well.");
            }

            sb.AppendLine();
            if (freeze.Threads.Count > 1)
            {
                sb.AppendLine("A main thread near 100% is stuck in a loop. Near 0% it is waiting: on a lock, a .Result or");
                sb.AppendLine(".Wait() on a web request or file, or a Thread.Sleep.");
            }

            sb.AppendLine(string.Join(Environment.NewLine, freeze.Threads));
            return sb.ToString();
        }

        internal static string Write(DirectoryInfo folder, Freeze freeze)
        {
            folder.Create();
            string path = Path.Combine(folder.FullName, $"freeze-{freeze.At:yyyy-MM-dd-HHmmss}.txt");
            File.WriteAllText(path, Format(freeze));
            return path;
        }
    }
}
