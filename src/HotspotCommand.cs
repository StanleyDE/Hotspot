using System;
using System.Linq;
using CommandSystem;
using LabApi.Features.Permissions;

namespace Hotspot
{
    [CommandHandler(typeof(RemoteAdminCommandHandler))]
    [CommandHandler(typeof(GameConsoleCommandHandler))]
    public sealed class HotspotCommand : ICommand
    {
        public const string Permission = "hotspot.view";

        public string Command => "hotspot";

        public string[] Aliases => new[] { "hs" };

        public string Description => "Shows what is slowing the server down. hotspot help for the subcommands.";

        private const string Help =
            "hotspot                 tick rate, frame times and time per plugin\n" +
            "hotspot top [n] [name]  the most expensive event handlers and coroutines, optionally for one plugin\n" +
            "hotspot top max ...     the same, sorted by the longest call; also alloc (KB/s) or calls\n" +
            "hotspot spikes [n]      the slowest recent frames and what ran in them\n" +
            "hotspot entities        ragdolls, pickups, toys, networked objects and coroutines per plugin\n" +
            "hotspot patches [name]  Harmony patches per plugin\n" +
            "hotspot threads         CPU use per thread since the last call\n" +
            "hotspot deep on         also time Harmony patches and Unity components (both of the next two)\n" +
            "hotspot deep patches    also time every Harmony patch method (adds a moment of lag while patching)\n" +
            "hotspot deep components also time Update methods in plugins and dependencies (add a name for just one)\n" +
            "hotspot deep off        stop all deep timing\n" +
            "hotspot network [s]     record outgoing traffic per message type for s seconds (default 30), or show the last capture\n" +
            "hotspot trace [s]       records every timed call for s seconds (default 10) into a file for ui.perfetto.dev\n" +
            "hotspot report          writes everything measured so far to a file, with the last network capture if there is one\n" +
            "hotspot share           uploads a report to the web viewer and logs a link, plus one to delete it again\n" +
            "hotspot reset           starts measuring from zero";

        public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
        {
            HotspotPlugin plugin = HotspotPlugin.Instance;
            if (plugin == null)
            {
                response = "Hotspot isn't running.";
                return false;
            }

            if (!sender.HasPermissions(Permission))
            {
                response = $"You need the {Permission} permission.";
                return false;
            }

            string sub = arguments.Count > 0 ? arguments.At(0).ToLowerInvariant() : "status";
            switch (sub)
            {
                case "status":
                    response = Report.Status();
                    return true;

                case "top":
                {
                    CommandArgs.ParseTop(arguments.Skip(1).ToList(), out TopOrder order, out int count, out string owner);
                    response = Report.Top(count, owner, order);
                    return true;
                }

                case "spikes":
                    response = Report.SpikeList(Number(arguments, 1, 5));
                    return true;

                case "entities":
                case "objects":
                    response = Census.Details();
                    return true;

                case "patches":
                    response = Report.Patches(arguments.Count > 1 ? arguments.At(1) : null);
                    return true;

                case "threads":
                    response = string.Join("\n", Threads.Sample(Number(arguments, 1, 15)));
                    return true;

                case "deep":
                    response = Deep(arguments.Count > 1 ? arguments.At(1).ToLowerInvariant() : string.Empty, arguments.Count > 2 ? arguments.At(2) : null);
                    return response != Help;

                case "network":
                case "net":
                    if (arguments.Count > 1 && int.TryParse(arguments.At(1), out int seconds) && seconds > 0)
                    {
                        int clamped = Math.Min(seconds, 600);
                        NetworkCapture.Start(clamped);
                        response = $"Recording outgoing traffic for {clamped} s. Run 'hotspot network' afterwards.";
                        return true;
                    }

                    if (!NetworkCapture.Running && !NetworkCapture.HasData)
                    {
                        NetworkCapture.Start(30);
                        response = "Recording outgoing traffic for 30 s. Run 'hotspot network' afterwards.";
                        return true;
                    }

                    response = NetworkCapture.Summary(20);
                    return true;

                case "trace":
                {
                    int traceSeconds = Math.Min(Number(arguments, 1, 10), 60);
                    Trace.Start(traceSeconds);
                    response = $"Recording a trace for {traceSeconds} s. The file path shows up in the server console when it's done.";
                    return true;
                }

                case "report":
                    Report.WriteInBackground(plugin.ReportFolder);
                    response = "Writing report in the background. The file path shows up in the server console when it's done.";
                    return true;

                case "share":
                    if (string.IsNullOrWhiteSpace(plugin.Config.ShareUrl))
                    {
                        response = "Sharing is turned off in config.yml (share_url is empty).";
                        return false;
                    }

                    if (Share.NormalizeEndpoint(plugin.Config.ShareUrl) == null)
                    {
                        response = "share_url in config.yml isn't a valid http/https URL.";
                        return false;
                    }

                    Share.UploadInBackground(plugin.Config.ShareUrl);
                    response = "Uploading report in the background. The link shows up in the server console when it's done.";
                    return true;

                case "reset":
                    Profiler.Reset();
                    response = "Measuring from zero.";
                    return true;

                default:
                    response = Help;
                    return sub == "help";
            }
        }

        private static string Deep(string what, string filter)
        {
            DeepParts parts = CommandArgs.ParseDeep(what);
            if (parts == DeepParts.None)
                return Help;

            if (parts == DeepParts.Off)
            {
                Probes.MethodProbe.Stop();
                return "Deep timing is off.";
            }

            // 'deep on' means everything, so a third word only narrows 'deep components'.
            if (parts == DeepParts.Components)
                return Probes.MethodProbe.TimeComponents(filter);
            if (parts == DeepParts.Patches)
                return Probes.MethodProbe.TimePatches();

            return Probes.MethodProbe.TimePatches() + "\n" + Probes.MethodProbe.TimeComponents();
        }

        private static int Number(ArraySegment<string> arguments, int index, int fallback)
        {
            return arguments.Count > index && int.TryParse(arguments.At(index), out int n) && n > 0 ? Math.Min(n, 200) : fallback;
        }
    }
}
