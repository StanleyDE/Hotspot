using System;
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
            "hotspot spikes [n]      the slowest recent frames and what ran in them\n" +
            "hotspot patches [name]  Harmony patches per plugin\n" +
            "hotspot threads         CPU use per thread since the last call\n" +
            "hotspot report          writes all of the above to a file\n" +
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
                    response = Report.Top(Number(arguments, 1, 15), arguments.Count > 2 ? arguments.At(2) : (arguments.Count > 1 && !int.TryParse(arguments.At(1), out _) ? arguments.At(1) : null));
                    return true;

                case "spikes":
                    response = Report.SpikeList(Number(arguments, 1, 5));
                    return true;

                case "patches":
                    response = Report.Patches(arguments.Count > 1 ? arguments.At(1) : null);
                    return true;

                case "threads":
                    response = string.Join("\n", Threads.Sample(Number(arguments, 1, 15)));
                    return true;

                case "report":
                    response = "Written to " + Report.WriteFile(plugin.ReportFolder);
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

        private static int Number(ArraySegment<string> arguments, int index, int fallback)
        {
            return arguments.Count > index && int.TryParse(arguments.At(index), out int n) && n > 0 ? Math.Min(n, 200) : fallback;
        }
    }
}
