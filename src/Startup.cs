using System;
using System.Collections.Generic;

namespace Hotspot
{
    // What the console shows once the server is up. Windows consoles run in an old code page, so only
    // characters from there survive. A message has one colour, and the game trims it, so none may start
    // with a space.
    internal static class Startup
    {
        private const string Tag = "[INFO] [Hotspot]";
        private const int Width = 64;

        // Without a logo it is the small block.
        public static List<KeyValuePair<string, ConsoleColor>> Lines(Logo logo, string version, bool upToDate, string body)
        {
            List<KeyValuePair<string, ConsoleColor>> lines = new List<KeyValuePair<string, ConsoleColor>>();
            void Add(string text, ConsoleColor color) => lines.Add(new KeyValuePair<string, ConsoleColor>(text, color));

            if (logo == null)
            {
                Add(Tag + " " + Header(version, upToDate), ConsoleColor.Cyan);
            }
            else
            {
                Add(Tag + logo.Snow, ConsoleColor.Gray);
                for (int i = 0; i < logo.Rows; i++)
                    Add(logo.Row(i), logo.Color(i));

                string greeting = logo.Greeting == null ? string.Empty : logo.Greeting + "   ";
                Add($"{greeting}Hotspot {version}{(upToDate ? " (up to date)" : string.Empty)} by enzoku.com", logo.GreetingColor);
            }

            Add(body, ConsoleColor.White);
            return lines;
        }

        public static string Header(string version, bool upToDate)
        {
            string left = "Hotspot " + version + (upToDate ? " (up to date) " : " ");
            const string right = " by enzoku.com";
            return left + new string('\u2500', Math.Max(3, Width - left.Length - right.Length)) + right;
        }

        public static string Body(int handlers, int plugins, int methods, bool events, bool coroutines, bool freezes)
        {
            List<string> on = new List<string>();
            List<string> off = new List<string>();

            if (events)
                on.Add($"{Count(handlers, "event handler")} from {Count(plugins, "plugin")}");
            else
                off.Add("event handlers");

            (coroutines ? on : off).Add("coroutines");

            if (methods > 0)
                on.Add(Count(methods, "patch or component method", "patch and component methods"));

            if (!freezes)
                off.Add("freeze files");

            List<string> lines = new List<string>();
            if (on.Count > 0)
                lines.Add("Timing   " + string.Join(", ", on));
            if (off.Count > 0)
                lines.Add("Off      " + string.Join(", ", off));
            lines.Add("Status   type \"hotspot\" to see what is slowing the server down");
            return string.Join("\n", lines);
        }

        private static string Count(int n, string one, string many = null) => n + " " + (n == 1 ? one : many ?? one + "s");
    }
}
