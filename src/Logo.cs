using System;

namespace Hotspot
{
    // The word HOTSPOT with a small picture next to it, one colour per row. A few holidays have their own.
    // charset-check: console only, the game's font lacks these characters.
    internal sealed class Logo
    {
        // Wide enough for the word and a gap.
        private const int PictureColumn = 62;

        private static readonly string[] Word =
        {
            "██╗  ██╗ ██████╗ ████████╗███████╗██████╗  ██████╗ ████████╗",
            "██║  ██║██╔═══██╗╚══██╔══╝██╔════╝██╔══██╗██╔═══██╗╚══██╔══╝",
            "███████║██║   ██║   ██║   ███████╗██████╔╝██║   ██║   ██║",
            "██╔══██║██║   ██║   ██║   ╚════██║██╔═══╝ ██║   ██║   ██║",
            "██║  ██║╚██████╔╝   ██║   ███████║██║     ╚██████╔╝   ██║",
            "╚═╝  ╚═╝ ╚═════╝    ╚═╝   ╚══════╝╚═╝      ╚═════╝    ╚═╝",
        };

        // A frame time graph with a spike in it.
        internal static readonly Logo Normal = new Logo(null, ConsoleColor.Yellow,
            new[] { ConsoleColor.Yellow, ConsoleColor.Yellow, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow, ConsoleColor.Red, ConsoleColor.DarkRed },
            "      █",
            "      █",
            "      █",
            "     ▄█▄  ▄",
            "▄  ▄ ███ ▄█ ▄",
            "█████████████");

        internal static readonly Logo Christmas = new Logo("Merry Christmas!", ConsoleColor.Red,
            new[] { ConsoleColor.White, ConsoleColor.Green, ConsoleColor.Green, ConsoleColor.Green, ConsoleColor.Green, ConsoleColor.Red },
            "     *",
            "    ▄█▄",
            "   ▄███▄",
            "  ▄█████▄",
            " ▄███████▄",
            "    ███")
        { Snow = "  *    ·      *   ·     *        ·    *     ·      *    ·" };

        internal static readonly Logo Easter = new Logo("Happy Easter!", ConsoleColor.DarkMagenta,
            new[] { ConsoleColor.DarkMagenta, ConsoleColor.DarkMagenta, ConsoleColor.White, ConsoleColor.White, ConsoleColor.White, ConsoleColor.DarkMagenta },
            "  ██   ██",
            "  ██   ██",
            " ▄███████▄",
            " ██ ███ ██",
            " ████▄████",
            "  ▀█████▀");

        internal static readonly Logo FourthOfJuly = new Logo("Happy 4th of July!", ConsoleColor.Red,
            new[] { ConsoleColor.Red, ConsoleColor.Red, ConsoleColor.White, ConsoleColor.White, ConsoleColor.Blue, ConsoleColor.Blue },
            "  \\  │  /",
            "── ─ * ─ ──",
            "  /  │  \\      ·",
            "     │    \\ │ /",
            "     ·   ── * ──",
            "          / │ \\");

        internal static readonly Logo Halloween = new Logo("Happy Halloween!", ConsoleColor.Green,
            new[] { ConsoleColor.Green, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow },
            "      ▄█",
            " ▄████████▄",
            "███ ▀██▀ ███",
            "████████████",
            "███▄▀▄▀▄▀███",
            " ▀████████▀");

        public readonly string Greeting;
        public readonly ConsoleColor GreetingColor;

        private readonly ConsoleColor[] _colors;
        private readonly string[] _picture;

        private Logo(string greeting, ConsoleColor greetingColor, ConsoleColor[] colors, params string[] picture)
        {
            Greeting = greeting;
            GreetingColor = greetingColor;
            _colors = colors;
            _picture = picture;
        }

        public string Snow { get; private set; } = string.Empty;

        public int Rows => Word.Length;

        public string Row(int i) => Word[i].PadRight(PictureColumn) + _picture[i];

        public ConsoleColor Color(int i) => _colors[i];

        public static Logo For(DateTime day)
        {
            day = day.Date;
            if (day.Month == 12 && day.Day <= 26)
                return Christmas;
            if ((day.Month == 12 && day.Day >= 30) || (day.Month == 1 && day.Day <= 2))
                return NewYear(day.Month == 12 ? day.Year + 1 : day.Year);
            if (day.Month == 7 && day.Day >= 3 && day.Day <= 4)
                return FourthOfJuly;
            if (day.Month == 10 && day.Day >= 24)
                return Halloween;

            // Good Friday to Easter Monday.
            double fromEaster = (day - EasterSunday(day.Year)).TotalDays;
            return fromEaster >= -2 && fromEaster <= 1 ? Easter : Normal;
        }

        private static Logo NewYear(int year) => new Logo($"Happy New Year {year}!", ConsoleColor.Yellow,
            new[] { ConsoleColor.Yellow, ConsoleColor.Yellow, ConsoleColor.White, ConsoleColor.Yellow, ConsoleColor.DarkYellow, ConsoleColor.DarkYellow },
            "  ·    │    ·",
            "    \\  │  /",
            "  ── ─ * ─ ──",
            "    /  │  \\",
            "  ·    │    ·",
            "       ·");

        // The anonymous Gregorian algorithm (Meeus/Jones/Butcher).
        internal static DateTime EasterSunday(int year)
        {
            int a = year % 19, b = year / 100, c = year % 100;
            int h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
            int l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7;
            int m = (a + 11 * h + 22 * l) / 451;
            int n = h + l - 7 * m + 114;
            return new DateTime(year, n / 31, n % 31 + 1);
        }
    }
}
