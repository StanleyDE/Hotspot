using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Mirror;
using Mirror.RemoteCalls;

namespace Hotspot
{
    // Outgoing traffic per message type. Mirror boxes every message once someone listens,
    // so this only runs for a set time when asked for.
    internal static class NetworkCapture
    {
        private static readonly Dictionary<string, (long Messages, long Bytes)> Seen = new Dictionary<string, (long, long)>();
        private static DateTime _started;
        private static DateTime _stopped;

        public static bool Running { get; private set; }

        public static bool HasData => Seen.Count > 0;

        public static DateTime Started => _started.ToLocalTime();

        // The stop timer belongs to one recording. A new recording kills it, otherwise
        // the old timer would end the new recording early.
        private static MEC.CoroutineHandle _stopTimer;

        public static void Start(float seconds)
        {
            Stop();
            _stopTimer = MEC.Timing.CallDelayed(seconds, Stop);
            Seen.Clear();
            _started = DateTime.UtcNow;
            NetworkDiagnostics.OutMessageEvent += OnSend;
            Running = true;
        }

        public static void Stop()
        {
            if (_stopTimer.IsValid)
            {
                MEC.Timing.KillCoroutines(_stopTimer);
                _stopTimer = default;
            }

            if (!Running)
                return;

            NetworkDiagnostics.OutMessageEvent -= OnSend;
            _stopped = DateTime.UtcNow;
            Running = false;
        }

        // Runs inside Mirror's send path: anything thrown here would cancel the send.
        private static void OnSend(NetworkDiagnostics.MessageInfo info)
        {
            if (System.Threading.Thread.CurrentThread.ManagedThreadId != Profiler.MainThreadId)
                return;

            try
            {
                string key = Name(info.message);
                Seen.TryGetValue(key, out (long Messages, long Bytes) total);
                Seen[key] = (total.Messages + info.count, total.Bytes + (long)info.bytes * info.count);
            }
            catch (Exception)
            {
            }
        }

        private static string Name(NetworkMessage message)
        {
            if (message is RpcMessage rpc)
            {
                RemoteCallDelegate target = RemoteProcedureCalls.GetDelegate(rpc.functionHash);
                if (target != null)
                    return "Rpc " + Owners.Readable(target.Method.DeclaringType) + "." + target.Method.Name.Replace("InvokeUserCode_", string.Empty);
            }

            return message.GetType().Name;
        }

        public static string Summary(int count)
        {
            if (Seen.Count == 0)
                return Running ? "Listening, nothing sent yet." : "Nothing recorded. Run 'hotspot network <seconds>' first.";

            double seconds = Math.Max(((Running ? DateTime.UtcNow : _stopped) - _started).TotalSeconds, 0.001);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"Outgoing traffic over {seconds:0} s{(Running ? " (still recording)" : string.Empty)}, {Seen.Values.Sum(v => v.Bytes) / seconds / 1024:0.0} KB/s in total:");
            sb.AppendLine("     KB/s   sent/s  message (sent/s counts every player a message went to)");
            foreach (KeyValuePair<string, (long Messages, long Bytes)> pair in Seen.OrderByDescending(p => p.Value.Bytes).Take(count))
                sb.AppendLine($"{pair.Value.Bytes / seconds / 1024,9:0.00} {pair.Value.Messages / seconds,8:0} {pair.Key}");

            return sb.ToString().TrimEnd();
        }
    }
}
