using System;
using System.Collections.Generic;

namespace Hotspot
{
    internal enum TopOrder
    {
        Time,
        Max,
        Alloc,
        Calls,
    }

    [Flags]
    internal enum DeepParts
    {
        None = 0,
        Patches = 1,
        Components = 2,
        Off = 4,
    }

    // Kept apart from HotspotCommand so the tests can call it without the game's command types.
    internal static class CommandArgs
    {
        public const int DefaultTop = 15;

        // Mode, count and plugin may come in any order, so "top 5 max Lab" and "top Lab max 5" both work.
        // Like 1.1: the first number is the count even when it's 0 or negative (then the default),
        // and a second number is a plugin name, so "top 5 914" still filters for a 914 plugin.
        public static void ParseTop(IList<string> words, out TopOrder order, out int count, out string owner)
        {
            order = TopOrder.Time;
            count = DefaultTop;
            owner = null;
            bool haveCount = false;

            foreach (string word in words)
            {
                if (TryOrder(word, out TopOrder parsed))
                {
                    order = parsed;
                }
                else if (!haveCount && int.TryParse(word, out int n))
                {
                    haveCount = true;
                    if (n > 0)
                        count = Math.Min(n, 200);
                }
                else if (owner == null)
                {
                    owner = word;
                }
            }
        }

        public static bool TryOrder(string word, out TopOrder order)
        {
            switch (word?.ToLowerInvariant())
            {
                case "max":
                    order = TopOrder.Max;
                    return true;
                case "alloc":
                    order = TopOrder.Alloc;
                    return true;
                case "calls":
                    order = TopOrder.Calls;
                    return true;
                default:
                    order = TopOrder.Time;
                    return false;
            }
        }

        public static DeepParts ParseDeep(string what)
        {
            switch (what?.ToLowerInvariant())
            {
                case "on":
                    return DeepParts.Patches | DeepParts.Components;
                case "patches":
                    return DeepParts.Patches;
                case "components":
                    return DeepParts.Components;
                case "off":
                    return DeepParts.Off;
                default:
                    return DeepParts.None;
            }
        }
    }
}
