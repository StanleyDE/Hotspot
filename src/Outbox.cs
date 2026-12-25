using System;
using System.Collections.Concurrent;

namespace Hotspot
{
    // Results of work that finishes later. The frame clock hands them out on the main thread, to the
    // console and to whoever typed the command: most admins only see Remote Admin.
    internal static class Outbox
    {
        private static readonly ConcurrentQueue<(string Text, bool Ok, Action<string, bool> Reply, bool Log)> Waiting =
            new ConcurrentQueue<(string, bool, Action<string, bool>, bool)>();

        public static void Post(string text, bool ok = true, Action<string, bool> reply = null, bool log = true) =>
            Waiting.Enqueue((text, ok, reply, log));

        // Main thread only.
        public static void Deliver(Action<string, bool> console)
        {
            while (Waiting.TryDequeue(out (string Text, bool Ok, Action<string, bool> Reply, bool Log) message))
            {
                if (message.Log)
                    console(message.Text, message.Ok);
                message.Reply?.Invoke(message.Text, message.Ok);
            }
        }
    }
}
