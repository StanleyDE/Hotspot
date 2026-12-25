using System.ComponentModel;

namespace Hotspot
{
    public class Config
    {
        [Description("Time every LabAPI event handler and say which plugin it belongs to.")]
        public bool ProfileEvents { get; set; } = true;

        [Description("Time every MEC coroutine step. Turn this off if another plugin replaces MEC coroutines in a way Hotspot doesn't expect.")]
        public bool ProfileCoroutines { get; set; } = true;

        [Description("Also time Harmony patch methods and the Update methods of plugin components, starting with the first lobby. Patching them freezes the server for a few ms per method once, so this is off by default. 'hotspot deep on' does the same on demand.")]
        public bool DeepTimingOnStart { get; set; } = false;

        [Description("A frame that takes longer than this many milliseconds is kept as a spike. The server ticks at 60 per second by default, which leaves about 16.7 ms per frame.")]
        public float SpikeThresholdMs { get; set; } = 50f;

        [Description("How many spikes to keep. The oldest one is dropped first.")]
        public int SpikeHistory { get; set; } = 50;

        [Description("Write a short line to the server console when a spike happens. At most one every 10 seconds.")]
        public bool LogSpikes { get; set; } = true;

        [Description("If the main thread doesn't finish a frame for this many seconds, write what was running to a freeze file in the Hotspot config folder. 0 turns it off. While the server is empty and idles it's at least 10 seconds. Round restarts don't count.")]
        public float FreezeSeconds { get; set; } = 3f;

        [Description("Write a full report to the Hotspot config folder at the end of every round.")]
        public bool ReportOnRoundEnd { get; set; } = false;

        [Description("Where 'hotspot share' uploads a report when you ask for a link. Nothing is ever uploaded on its own. Clear this to disable 'hotspot share'.")]
        public string ShareUrl { get; set; } = "https://hotspot.enzoku.com";

        [Description("Ask GitHub when the server starts, and at most once a day when a new round loads, whether a newer Hotspot is out, and say so in the console. Nothing is downloaded and nothing about your server is sent.")]
        public bool UpdateCheck { get; set; } = true;

        [Description("Show the big Hotspot logo in the console when the server is up. It needs a window about 110 characters wide; turn it off for a small block.")]
        public bool StartupLogo { get; set; } = true;

        [Description("Give the logo a different look around Christmas, New Year, Easter, the 4th of July and Halloween.")]
        public bool HolidayLogos { get; set; } = true;
    }
}
