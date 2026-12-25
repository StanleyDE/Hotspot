using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommandSystem;
using HarmonyLib;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Loader.Features.Plugins;
using MEC;
using UnityEngine;

namespace HotspotLab
{
    // Known costs for checking Hotspot against. Every injected delay is timed here as
    // well and written to the console with a [truth] tag, so the two can be compared.
    public class LabPlugin : Plugin
    {
        public static LabPlugin Instance;

        internal static readonly Dictionary<string, (long Count, double Ms)> Truth = new Dictionary<string, (long, double)>();

        internal static volatile bool PatchSpike;
        internal static volatile bool UpdateSpike;
        internal static double PatchBusyMs;
        internal static double UpdateBusyMs;

        private readonly List<CoroutineHandle> _loops = new List<CoroutineHandle>();
        private GameObject _host;
        private Harmony _harmony;

        public override string Name => "HotspotLab";
        public override string Description => "Hotspot test plugin";
        public override string Author => "StanleyDE";
        public override Version Version => new Version(1, 6, 0);
        public override Version RequiredApiVersion => new Version(2, 0, 0);

        private Harmony _nested;

        public override void Enable()
        {
            Instance = this;
            ServerEvents.CommandExecuted += OnCommandExecuted;
            ServerEvents.WaitingForPlayers += OnWaiting;

            // Patched from the start so 'hotspot deep patches' finds it.
            _nested = new Harmony("hotspotlab.nested");
            _nested.Patch(AccessTools.DeclaredMethod(typeof(LabTarget), nameof(LabTarget.Work)),
                prefix: new HarmonyMethod(typeof(LabTarget), nameof(LabTarget.Prefix)));
        }

        public override void Disable()
        {
            _nested?.UnpatchAll(_nested.Id);
            Stop();
            ServerEvents.CommandExecuted -= OnCommandExecuted;
            ServerEvents.WaitingForPlayers -= OnWaiting;
            Instance = null;
        }

        internal static void Busy(string label, double ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalMilliseconds < ms)
            {
            }

            Note(label, sw.Elapsed.TotalMilliseconds);
        }

        internal static void Sleep(string label, int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            Thread.Sleep(ms);
            Note(label, sw.Elapsed.TotalMilliseconds);
        }

        private static void Note(string label, double ms)
        {
            lock (Truth)
            {
                Truth.TryGetValue(label, out (long Count, double Ms) t);
                Truth[label] = (t.Count + 1, t.Ms + ms);
            }
        }

        public void Start(double coroutineMs, double updateMs, double patchMs, int allocKb)
        {
            Stop();
            _loops.Add(Timing.RunCoroutine(BusyLoop(coroutineMs)));
            if (allocKb > 0)
                _loops.Add(Timing.RunCoroutine(AllocLoop(allocKb)));

            UpdateBusyMs = updateMs;
            _host = new GameObject("HotspotLab");
            UnityEngine.Object.DontDestroyOnLoad(_host);
            _host.AddComponent<BusyComponent>();

            PatchBusyMs = patchMs;
            _harmony = new Harmony("hotspotlab");
            _harmony.Patch(AccessTools.DeclaredMethod(typeof(Mirror.NetworkServer), "NetworkLateUpdate"),
                postfix: new HarmonyMethod(typeof(LabPlugin), nameof(LateUpdatePostfix)));
        }

        public void Stop()
        {
            foreach (CoroutineHandle handle in _loops)
                Timing.KillCoroutines(handle);

            _loops.Clear();
            if (_host != null)
                UnityEngine.Object.Destroy(_host);
            _host = null;
            _harmony?.UnpatchAll(_harmony.Id);
            _harmony = null;
        }

        private static IEnumerator<float> BusyLoop(double ms)
        {
            while (true)
            {
                Busy("coroutine BusyLoop", ms);
                yield return Timing.WaitForOneFrame;
            }
        }

        internal static IEnumerator<float> CancelLoop(string label)
        {
            while (true)
            {
                Busy(label, 1);
                yield return Timing.WaitForOneFrame;
            }
        }

        private static IEnumerator<float> AllocLoop(int kb)
        {
            while (true)
            {
                byte[][] junk = new byte[kb][];
                for (int i = 0; i < kb; i++)
                    junk[i] = new byte[1024];

                Note("coroutine AllocLoop kb", kb);
                yield return Timing.WaitForOneFrame;
            }
        }

        private static void LateUpdatePostfix()
        {
            if (PatchSpike)
            {
                PatchSpike = false;
                Sleep("patch spike", 70);
            }

            if (PatchBusyMs > 0)
                Busy("patch NetworkLateUpdate", PatchBusyMs);
        }

        private static void OnCommandExecuted(CommandExecutedEventArgs ev)
        {
            if (ev.CommandName == "hlab" && ev.Arguments.Count > 0 && ev.Arguments.At(0) == "slowevent")
                Sleep("event CommandExecuted slow", 80);

            if (ev.CommandName == "hlab" && ev.Arguments.Count > 0 && ev.Arguments.At(0) == "throw")
                throw new InvalidOperationException("thrown on purpose by HotspotLab");

            if (ev.CommandName == "hlab" && ev.Arguments.Count > 0 && ev.Arguments.At(0) == "nested")
            {
                Busy("event nested own", 3);
                LabTarget.Work();
            }

            if (ev.CommandName == "hlab" && ev.Arguments.Count > 1 && ev.Arguments.At(0) == "freeze" && int.TryParse(ev.Arguments.At(1), out int seconds))
                Sleep("event freeze", seconds * 1000);
        }

        internal static IEnumerator<float> ThrowLater()
        {
            yield return Timing.WaitForOneFrame;
            throw new InvalidOperationException("coroutine thrown on purpose by HotspotLab");
        }

        internal static IEnumerator<float> Parked()
        {
            while (true)
                yield return Timing.WaitForSeconds(3600f);
        }

        private static long _waiting;

        private static void OnWaiting()
        {
            Interlocked.Increment(ref _waiting);
            Note("event WaitingForPlayers", 0);
        }

        internal static void FireFromThread(int times)
        {
            Task.Run(() =>
            {
                for (int i = 0; i < times; i++)
                {
                    Note("off-thread raises", 0);
                    ServerEvents.OnWaitingForPlayers();
                }
            });
        }

        internal static string Dump()
        {
            lock (Truth)
            {
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, (long Count, double Ms)> pair in Truth)
                    lines.Add($"[truth] {pair.Key}: {pair.Value.Count} calls, {pair.Value.Ms:0.0} ms");

                return string.Join("\n", lines);
            }
        }
    }

    public static class LabTarget
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void Work()
        {
        }

        public static void Prefix() => LabPlugin.Busy("patch nested", 5);
    }

    public sealed class BusyComponent : MonoBehaviour
    {
        private void Update()
        {
            if (LabPlugin.UpdateSpike)
            {
                LabPlugin.UpdateSpike = false;
                LabPlugin.Sleep("update spike", 70);
            }

            if (LabPlugin.UpdateBusyMs > 0)
                LabPlugin.Busy("component Update", LabPlugin.UpdateBusyMs);
        }
    }

    internal sealed class FakeAdmin : CommandSender
    {
        public override string SenderId => "lab@fake";
        public override string Nickname => "Lab admin";
        public override ulong Permissions => ulong.MaxValue;
        public override byte KickPower => byte.MaxValue;
        public override bool FullPermissions => true;
        public override bool Available() => true;
        public override void Print(string text) => RaReply(text, true, true, string.Empty);
        public override void RaReply(string text, bool success, bool logToConsole, string overrideDisplay) =>
            ServerConsole.AddLog($"[to admin, {(success ? "ok" : "failed")}, thread {Thread.CurrentThread.ManagedThreadId}] {text}");
    }

    [CommandHandler(typeof(GameConsoleCommandHandler))]
    public sealed class LabCommand : ICommand
    {
        public string Command => "hlab";
        public string[] Aliases => Array.Empty<string>();
        public string Description => "hlab start [coroutineMs updateMs patchMs allocKb] | stop | bench [n k] | idle [m] | cpu [s] | dummies [n] | slowevent | nested | freeze s | throwco | leak [n] | delayed | cancelwith | thread | patchspike | updatespike | truth | admin <command> | clear";

        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            string sub = arguments.Count > 0 ? arguments.At(0) : string.Empty;
            switch (sub)
            {
                case "start":
                    LabPlugin.Instance.Start(Arg(arguments, 1, 0.3), Arg(arguments, 2, 0.5), Arg(arguments, 3, 0.2), (int)Arg(arguments, 4, 0));
                    response = "lab running";
                    return true;
                case "stop":
                    LabPlugin.Instance.Stop();
                    response = "lab stopped";
                    return true;
                case "admin":
                    // Types a command the way an admin does in Remote Admin and shows what comes back to them.
                    AccessTools.Method(typeof(RemoteAdmin.CommandProcessor), "ProcessQuery")
                        .Invoke(null, new object[] { string.Join(" ", arguments.Skip(1)), new FakeAdmin() });
                    response = "sent as an admin";
                    return true;
                case "throw":
                    response = "the CommandExecuted handler throws after this";
                    return true;
                case "slowevent":
                    response = "slow handler runs after this command";
                    return true;
                case "nested":
                    response = "handler busy 3 ms, then calls a patched method whose prefix is busy 5 ms";
                    return true;
                case "freeze":
                    response = "the CommandExecuted handler blocks the main thread after this";
                    return true;
                case "throwco":
                    Timing.RunCoroutine(LabPlugin.ThrowLater());
                    response = "a coroutine throws on its second step";
                    return true;
                case "leak":
                {
                    int count = (int)Arg(arguments, 1, 100);
                    LabApi.Features.Wrappers.Player someone = System.Linq.Enumerable.FirstOrDefault(LabApi.Features.Wrappers.Player.List);
                    Vector3 at = someone != null ? someone.Position + Vector3.up : Vector3.zero;
                    for (int i = 0; i < count; i++)
                    {
                        Timing.RunCoroutine(LabPlugin.Parked());
                        LabApi.Features.Wrappers.Pickup.Create(InventorySystem.Items.ItemType.Coin, at);
                    }

                    response = $"{count} parked coroutines and {count} coins";
                    return true;
                }
                case "delayed":
                    Timing.CallDelayed(0.5f, () => LabPlugin.Sleep("CallDelayed slow", 60));
                    response = "delayed call in 0.5 s";
                    return true;
                case "cancelwith":
                {
                    DateTime until = DateTime.UtcNow.AddSeconds(5);
                    Timing.RunCoroutine(LabPlugin.CancelLoop("coroutine CancelByCondition").CancelWith(() => DateTime.UtcNow > until));
                    UnityEngine.GameObject holder = new UnityEngine.GameObject("hotspot-lab-cancel");
                    Timing.RunCoroutine(LabPlugin.CancelLoop("coroutine CancelByObject").CancelWith(holder));
                    Timing.CallDelayed(5f, () => UnityEngine.Object.Destroy(holder));
                    response = "two CancelWith coroutines for 5 s, 1 ms per frame each";
                    return true;
                }
                case "thread":
                    LabPlugin.FireFromThread(5);
                    response = "raising WaitingForPlayers 5x from a worker thread";
                    return true;
                case "patchspike":
                    LabPlugin.PatchSpike = true;
                    response = "next NetworkLateUpdate sleeps 70 ms";
                    return true;
                case "updatespike":
                    LabPlugin.UpdateSpike = true;
                    response = "next Update sleeps 70 ms";
                    return true;
                case "bench":
                    response = Bench.Events((int)Arg(arguments, 1, 200000), (int)Arg(arguments, 2, 5));
                    return true;
                case "heap":
                    response = Bench.HeapRead((int)Arg(arguments, 1, 100000));
                    return true;
                case "idle":
                    response = Bench.StartIdle((int)Arg(arguments, 1, 2000));
                    return true;
                case "cpu":
                    Bench.MeasureCpu((float)Arg(arguments, 1, 20));
                    response = "measuring CPU";
                    return true;
                case "dummies":
                    int n = (int)Arg(arguments, 1, 30);
                    for (int i = 0; i < n; i++)
                        NetworkManagerUtils.Dummies.DummyUtils.SpawnDummy("Lab " + i);
                    LabApi.Features.Wrappers.Round.Start();
                    response = n + " dummies, round started";
                    return true;
                case "truth":
                    response = LabPlugin.Dump();
                    return true;
                case "clear":
                    lock (LabPlugin.Truth)
                        LabPlugin.Truth.Clear();
                    response = "truth cleared";
                    return true;
                default:
                    response = Description;
                    return false;
            }
        }

        private static double Arg(ArraySegment<string> a, int i, double fallback) =>
            a.Count > i && double.TryParse(a.At(i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }
}
