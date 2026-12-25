using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Hotspot.Probes;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features.Console;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;
using LabApi.Loader.Features.Plugins.Enums;
using RoundRestarting;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = LabApi.Features.Console.Logger;

namespace Hotspot
{
    public class HotspotPlugin : Plugin<Config>
    {
        private EventProbe _events;
        private CoroutineProbe _coroutines;
        private GameObject _clock;
        private bool _greeted;

        internal static HotspotPlugin Instance { get; private set; }

        public override string Name => "Hotspot";

        public override string Description => "Shows which plugin, event or coroutine is slowing your server down.";

        public override string Author => "StanleyDE";

        public override Version Version => new Version(1, 7, 0);

        public override Version RequiredApiVersion => new Version(2, 0, 0);

        // Enable before other plugins so their handlers are wrapped as they subscribe.
        // Anything that subscribed earlier is picked up when the probe starts anyway.
        public override LoadPriority Priority => LoadPriority.Highest;

        internal DirectoryInfo ReportFolder => this.GetConfigDirectory();

        public override void Enable()
        {
            Profiler.MainThreadId = Thread.CurrentThread.ManagedThreadId;
#pragma warning disable CS0618 // still the only way to get the OS id of the main thread on Windows
            Threads.CurrentOsThread = AppDomain.GetCurrentThreadId();
#pragma warning restore CS0618
            Threads.Sample(0);
            Alloc.Check();

            if (Config.ProfileEvents)
            {
                EventProbe probe = new EventProbe();
                if (TryStart("Event timing", probe.Enable, probe.Disable))
                {
                    _events = probe;
                    ExiledProbe.Start();
                }
            }

            if (Config.ProfileCoroutines)
            {
                CoroutineProbe probe = new CoroutineProbe();
                if (TryStart("Coroutine timing", probe.Enable, probe.Disable))
                    _coroutines = probe;
            }

            _clock = new GameObject("Hotspot");
            UnityEngine.Object.DontDestroyOnLoad(_clock);
            _clock.AddComponent<FrameClock>().Config = Config;

            Frames.Restarting = SceneManager.GetActiveScene().name != "Facility";
            RoundRestart.OnRestartTriggered += OnRestartTriggered;
            ServerEvents.RoundRestarted += OnRoundRestarted;
            ServerEvents.RoundEnded += OnRoundEnded;
            ServerEvents.RoundStarted += OnRoundStarted;
            ServerEvents.WaitingForPlayers += OnWaitingForPlayers;
            Profiler.Reset();
            Watchdog.Start(Config.FreezeSeconds, ReportFolder);

            // Shutting down can take longer than freeze_seconds and isn't a hang.
            Application.quitting += Watchdog.Stop;
            Instance = this;

            // Asked this early the answer is usually there by the first lobby.
            if (Config.UpdateCheck)
                Updates.CheckIfDue();
        }

        public override void Disable()
        {
            Instance = null;
            _greeted = false;
            RoundRestart.OnRestartTriggered -= OnRestartTriggered;
            ServerEvents.RoundRestarted -= OnRoundRestarted;
            ServerEvents.RoundEnded -= OnRoundEnded;
            ServerEvents.RoundStarted -= OnRoundStarted;
            ServerEvents.WaitingForPlayers -= OnWaitingForPlayers;
            Application.quitting -= Watchdog.Stop;
            Watchdog.Stop();
            Frames.Restarting = false;
            Frames.RestartEnding = false;

            if (_clock != null)
                UnityEngine.Object.Destroy(_clock);

            MethodProbe.Stop();
            ExiledProbe.Stop();
            NetworkCapture.Stop();
            _coroutines?.Disable();
            _events?.Disable();
            _coroutines = null;
            _events = null;
            _clock = null;
        }

        private void OnRestartTriggered() => OnRoundRestarted();

        private void OnRoundRestarted()
        {
            Frames.RestartEnding = false;
            Frames.Restarting = true;
        }

        // By the first lobby every plugin is enabled and has added its patches.
        private void OnWaitingForPlayers()
        {
            Frames.RestartEnding = true;
            Owners.Forget();
            Census.ForgetRound();
            ExiledProbe.Scan();

            if (Config.DeepTimingOnStart && MethodProbe.Count == 0)
            {
                Logger.Info(MethodProbe.TimePatches());
                Logger.Info(MethodProbe.TimeComponents());
            }

            Greet();
            if (Config.UpdateCheck)
                Updates.CheckIfDue();
        }

        private void Greet()
        {
            if (_greeted)
                return;

            _greeted = true;

            // Loading everything, above all EXILED, takes seconds once and would top the list for hours.
            Profiler.Reset();

            (int handlers, int plugins) = EventProbe.CountOfPlugins();
            string body = Startup.Body(handlers, plugins, MethodProbe.Count, _events != null, _coroutines != null, Config.FreezeSeconds > 0);
            Logo logo = !Config.StartupLogo ? null : Config.HolidayLogos ? Logo.For(DateTime.Now) : Logo.Normal;

            foreach (KeyValuePair<string, ConsoleColor> line in Startup.Lines(logo, Updates.Installed ?? Version.ToString(3), Updates.UpToDate, body))
                Logger.Raw(line.Key, line.Value);
        }

        // Held back until the lobby is up, anything earlier drowns in the game's own startup lines.
        internal bool TryTakeUpdate(out string message)
        {
            message = null;
            return _greeted && Updates.TryTakeMessage(out message);
        }

        private void OnRoundStarted() => Census.MarkRoundStart();

        private void OnRoundEnded(RoundEndedEventArgs ev)
        {
            if (!Config.ReportOnRoundEnd)
                return;

            Report.WriteInBackground(ReportFolder, "Round report");
        }

        private static bool TryStart(string name, Action enable, Action undo)
        {
            try
            {
                enable();
                return true;
            }
            catch (Exception e)
            {
                undo();
                Logger.Warn($"{name} is off, it doesn't match this game version: {e.Message}");
                return false;
            }
        }
    }
}
