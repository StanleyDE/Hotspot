# How it works

![Every timed call goes through a wrapper that notes time, heap growth and owner](how-it-works.svg)

## What gets timed

**Events.** Every handler on a LabAPI event gets a timer around it, including handlers that subscribed before Hotspot loaded. Unsubscribing works as before. If a handler throws, LabAPI's error line looks the same and names the plugin that threw; the stack trace has one extra line from the wrapper.

**EXILED events.** If EXILED is installed, handlers on its events get the same timer. Hotspot looks for new ones every two seconds, so the first calls of a handler that subscribes in the middle of a round can be missing. Hotspot doesn't need EXILED and does nothing here without it.

**Coroutines.** Every MEC coroutine is timed step by step. `Timing.CallDelayed` and similar helpers are charged to the plugin whose method they call, not to MEC. The same goes for coroutines wrapped in `CancelWith` or `PauseWith`.

**Patches and components.** `hotspot deep on` puts a small timing patch on other plugins' Harmony prefixes, postfixes and finalizers, and on `Update`, `LateUpdate` and `FixedUpdate` of components from plugins and from libraries in `dependencies`.

**Frames.** A component measures the real time between two frames. It skips round restarts and the first moments after them, because loading a scene isn't lag.

## Details that affect the numbers

**Calls inside calls.** If a handler calls a patched method that is timed as well, the patch keeps its time and it's subtracted from the handler. The handler shows it as `[+0.07 ms/s in timed calls inside]`. Sums per plugin never count anything twice.

**Memory.** Hotspot reads allocations per thread if the runtime can do that. Unity's Mono can't, so there it takes the growth of the managed heap. That's a bit more than the code asked for, because the garbage collector rounds every object up. Allocations from other threads are included, and a collection in the middle of a call hides what was allocated. It's good enough to find the big allocators, not for exact numbers.

**Startup.** Counting starts over at the first lobby. Loading plugins takes seconds once and would sit at the top of the list for hours.

**Idle mode.** While the server is empty and idles, the clock behind every per-second number stops and calls aren't counted, only errors are. "Measuring for" is the time the server was really running.

**Other threads.** An event raised from a background thread is counted but not timed.

**Freezes.** The frame component writes down the time every frame. A second thread checks it four times a second and reads the list of open calls when nothing has happened for `freeze_seconds`. An empty server in idle mode only makes one frame a second, so there it waits at least 10 seconds. Round restarts don't count.

**Reports.** The 10-second timeline in a report covers the last 30 minutes.

## What it costs

Measured on a Windows test server with the first 15.0 public beta, with and without Hotspot:

| | without | with |
|---|---|---|
| One event handler call | 132–149 ns | 216–240 ns |
| One coroutine step | | about 33 ns, measured inside the wrapper |
| Reading the heap size | | 7 ns |
| Turning on deep timing | | 1–4 ms per method, once |

Whole-process CPU moved more between two runs than between with and without, so it can't show the difference.

These only cost something while you use them:

- `hotspot network` makes Mirror box every outgoing message, which creates garbage. That's why it stops by itself.
- `hotspot trace` needs a 12 MB buffer for up to about 500,000 calls. When it's full, the recording ends early.
- `hotspot report` and `hotspot share` take a quick snapshot on the main thread and do the rest in the background.

## Is it accurate?

`lab/` holds `HotspotLab`, the test plugin from the examples. It isn't part of the release. It wastes time in every place Hotspot looks, times itself with its own stopwatch and prints that with `hlab truth`. From the run on December 24, 2026, with Hotspot 1.5.0 on 15.0 public beta 2:

| | HotspotLab's stopwatch | Hotspot |
|---|---|---|
| Coroutine, 0.3 ms per frame | 300 µs | 303 µs |
| Event handler sleeping 80 ms, twice | 80.7 ms on average | 80.9 and 80.7 ms |
| Harmony postfix sleeping 70 ms | 71.0 ms | 71.2 ms |
| Component `Update` sleeping 70 ms | 70.7 ms | 71.2 ms |
| Delayed call sleeping 60 ms | 60.5 ms | 60.6 ms |
| 64 KB allocated per frame | about 3830 KB/s asked for | 5000 KB/s heap growth |

In an earlier run, 5 events raised from a worker thread showed up as 5 calls off the main thread.

## Updates and privacy

When the server starts, and at most once a day when a new round loads, Hotspot asks `github.com/StanleyDE/Hotspot/releases/latest` which version is the newest. The request doesn't contain your server's name, port or Hotspot version. GitHub sees your IP address, like with any request. If there is a newer stable release, you get one line with a link in the console. If GitHub can't be reached, nothing happens. `update_check: false` turns it off.

`hotspot share` posts the report text to `share_url`. It contains plugin and method names, numbers and thread names, but no player names or IPs. Clear `share_url` to turn the command off.
