# Hotspot

![Hotspot](docs/banner.svg)

A LabAPI plugin for SCP: Secret Laboratory 15.0 that tells you what is slowing your server down. It times every event handler and coroutine, says which plugin each one belongs to, keeps the slowest frames with a list of what ran in them, and records a 30-minute frame-time timeline. On request it also times Harmony patches, plugin components and network traffic, writes traces for Perfetto, or uploads a report to the [web viewer](https://hotspot.enzoku.com).

It's meant for server owners who want to know which plugin to blame for a laggy round, and for plugin developers who want to see what their code costs on a real server.

## What you get

All output below is real. It comes from a test server running Hotspot next to `HotspotLab`, a plugin in this repo that wastes time on purpose (see [Checking the numbers](#checking-the-numbers)).

![hotspot in the Remote Admin console](docs/terminal.svg)

`hotspot` starts with one line for admins, then the numbers, then the three heaviest single things for developers:

```
> hotspot
Stuttering: 1 slow frame since measuring started, the last at 00:01:43 (97 ms). Mostly HotspotLab (ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted), 80.3 ms.

Measuring for 13 s. 20 players.
Tick rate 58.4 of 60 (764 frames in the last minute)
Frame time avg 17.12 ms, p95 19.73 ms, p99 27.74 ms, worst ever 97 ms
Spikes over the threshold: 1
Managed memory 164 MB, 97 garbage collections since start
Heap grows by about 47397 KB/s, 96.3 collections per minute
Watching 7 event handlers
Live: 868 networked objects, 0 ragdolls, 397 pickups, 0 toys, 5 coroutines

Main thread time per second, by plugin:
    50.32 ms/s  HotspotLab
     0.16 ms/s  SCP:SL
     0.00 ms/s  Hotspot

Heaviest single things:
    27.56 ms/s, max 12.1 ms  HotspotLab  LabPlugin.AllocLoop
    16.61 ms/s, max 0.6 ms  HotspotLab  LabPlugin.BusyLoop
     6.13 ms/s, max 80.3 ms  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted

More: hotspot spikes, hotspot top, hotspot entities, hotspot help
```

`ms/s` is how many milliseconds of main thread time something takes per second. At 60 ticks a second the server has 1000 ms/s, so 50 ms/s is about 5% of it. The numbers that players feel are the spikes, not the averages.

![Main thread time per call](docs/per-plugin.svg)

```
> hotspot top 6 HotspotLab
Most expensive over 15 s, by ms/s:
   ms/s    avg us   max ms     calls    KB/s  plugin / what
  34.63     582.4     72.3       897       0  HotspotLab  BusyComponent.Update
  18.10     304.5      0.3       897       3  HotspotLab  LabPlugin.BusyLoop
  17.76     298.6     83.2       897       0  HotspotLab  postfix on NetworkServer.NetworkLateUpdate (LabPlugin.LateUpdatePostfix)
  17.24     290.0     10.3       897   40772  HotspotLab  LabPlugin.AllocLoop
   0.33    5009.2      5.0         1       0  HotspotLab  prefix on LabTarget.Work (LabTarget.Prefix)
   0.20    1607.3      8.0         5       0  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted  [+0.33 ms/s in timed calls inside]
```

`ms/s` and `KB/s` count a thing's own work. If a handler calls a patched method that is timed as well, the patch keeps its time and the handler shows it as `[+0.33 ms/s in timed calls inside]`, so nothing is counted twice. `avg us` and `max ms` are whole calls.

`KB/s` is how much the managed heap grew while that code ran. It is what drives garbage collection, and garbage collection is what causes most of the spikes nobody can explain.

A handler that is cheap on average can still hitch the server once a round. `hotspot top max` puts the longest single calls first, `top alloc` the heaviest allocators and `top calls` whatever runs most often:

```
> hotspot top max 3 HotspotLab
Most expensive over 22 s, by max ms:
   ms/s    avg us   max ms     calls    KB/s  plugin / what
   4.28   13533.8     86.6         7       0  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted
  15.60     262.4      9.4      1317   40784  HotspotLab  LabPlugin.AllocLoop
  18.08     304.2      0.3      1317       0  HotspotLab  LabPlugin.BusyLoop
```

![Two spikes and what ran in them](docs/spike.svg)

```
> hotspot spikes 2
15:17:47  85 ms, 0 players
    80.7 ms  HotspotLab  BusyComponent.Update
    0.3 ms  HotspotLab  LabPlugin.BusyLoop
    0.0 ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)
15:17:45  90 ms, 0 players
    84.9 ms  HotspotLab  postfix on NetworkServer.NetworkLateUpdate (LabPlugin.LateUpdatePostfix)
    0.5 ms  HotspotLab  BusyComponent.Update
    0.0 ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)
```

Without deep timing, the same postfix spike is mostly time Hotspot didn't see. If that's more than half of a slow frame and no garbage collection ran in it, the list ends with a pointer to `hotspot deep on`:

```
> hotspot spikes
21:11:02  80 ms, 0 players, 692 KB allocated
    0.3 ms  HotspotLab  LabPlugin.BusyLoop
    0.2 ms  HotspotLab  LabPlugin.AllocLoop
    0.0 ms  SCP:SL  PlayerList._RefreshTitleLoop
    63.1 ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)
    live: 829 networked objects, 0 ragdolls, 413 pickups, 0 toys, 5 coroutines
...
Tip: run 'hotspot deep on' to also time Harmony patches and Unity components.
```

Lag often isn't one slow method but something piling up. `hotspot entities` counts what's alive right now, with the change since the round started:

```
> hotspot entities
Right now, change since the round started in brackets:
     850 (+30)    networked objects
       0 (0)      ragdolls
     415 (+30)    pickups
       0 (0)      admin toys
      33 (+30)    coroutines
...
Coroutines by plugin:
      30  HotspotLab
      30    LabPlugin.Parked
       3  SCP:SL
```

If a plugin blocks the main thread for good (an endless loop, `.Result` on a web request, a deadlock), no frame ends and nothing above gets a chance to run. A watchdog thread notices after 3 seconds, writes a `freeze-*.txt` with what was running and says so in the console, even while the server hangs:

```
[ERROR] [Hotspot] The main thread has been stuck for 3.2 s, inside HotspotLab (ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted). Details in .../freeze-2026-12-20-204214.txt
[INFO] [Hotspot] The main thread was stuck for 6.0 s and is running again.
```

```
> hotspot network
Outgoing traffic over 15 s, 40.0 KB/s in total:
     KB/s   sent/s  message (sent/s counts every player a message went to)
    39.42     1797 FpcPositionMessage
     0.42       61 SubroutineMessage
     0.12       60 TimeSnapshotMessage
```

## Web viewer

Run `hotspot share` to get a link you can drop into Discord, or open any `report-*.txt` file locally at [hotspot.enzoku.com](https://hotspot.enzoku.com) (source in [StanleyDE/hotspot-web](https://github.com/StanleyDE/hotspot-web)). Everything parses in your browser unless you ask for a link; shared reports expire after 30 days. `hotspot share` also logs a link to delete the report earlier.

![Hotspot web viewer showing the frame-time timeline and per-plugin breakdown](docs/viewer.png)

The viewer plots the 10-second frame-time and player timeline from `hotspot report` / `hotspot share`, lets you click straight into spikes, filters by plugin and compares two reports before and after a change.

## Commands

Everything works from the Remote Admin console and the server console. Staff need the `hotspot.view` permission. `hs` is the short form.

| Command | What it does |
|---|---|
| `hotspot` | Tick rate, frame times, memory and time per plugin |
| `hotspot top [n] [plugin]` | The most expensive handlers, coroutines and methods. Add a plugin name to see only that plugin |
| `hotspot top max\|alloc\|calls [n] [plugin]` | The same list sorted by the longest single call, by `KB/s` or by call count |
| `hotspot spikes [n]` | The slowest recent frames, what ran in each of them and how many objects and coroutines were alive |
| `hotspot entities` | Networked objects, ragdolls, pickups, toys and running coroutines per plugin |
| `hotspot deep on` | Both of the next two at once |
| `hotspot deep patches` | Also time every Harmony patch method on the server |
| `hotspot deep components [name]` | Also time `Update`, `LateUpdate` and `FixedUpdate` of components from plugins and from libraries in `dependencies`. A name limits it to matching ones |
| `hotspot deep off` | Stop all deep timing |
| `hotspot network [s]` | Record outgoing network traffic per message type for `s` seconds (default 30), or show the current or last capture |
| `hotspot trace [s]` | Record every timed call for `s` seconds into a file you can open in [Perfetto](https://ui.perfetto.dev) or [speedscope](https://www.speedscope.app) |
| `hotspot patches [plugin]` | List every Harmony patch, grouped by the plugin that owns it |
| `hotspot threads` | CPU use per thread since the last time you ran it |
| `hotspot report` | Write status, top 50, spikes, timeline, objects, patches, threads and the last network capture into a text file in the Hotspot config folder |
| `hotspot share` | Upload a report to the web viewer and log a link, plus a second one for deleting it again. Only runs when you ask; clear `share_url` in the config to turn it off |
| `hotspot reset` | Start measuring from zero. Do this right before you test something |

## How it measures

![How Hotspot measures](docs/how-it-works.svg)

- **Events.** Every handler on a LabAPI event is wrapped in a timer, including the ones that subscribed before Hotspot loaded. Unsubscribing still works as before. If a handler throws, LabAPI's error line is written as usual and names the plugin that threw; the stack trace gets one extra line from Hotspot's wrapper.
- **Coroutines.** Every MEC coroutine is timed step by step, and a step that throws counts as an error. `Timing.CallDelayed` and similar helpers are charged to the plugin whose method they call, not to MEC. Coroutines wrapped in `CancelWith` or `PauseWith` are charged to the plugin that wrote the coroutine.
- **Nested calls.** Timed calls keep a small stack on the main thread. Whatever timed code runs inside a call is subtracted from its own time, so per-plugin sums and the time measured in a spike never add up to more than really ran.
- **Live objects.** Counts come from LabAPI's lists and Mirror's spawned objects. Running coroutines are read from MEC's own lists when you ask, so they cost nothing in between.
- **Freezes.** The frame component writes a timestamp every frame. A background thread checks it four times a second and reads the stack of open calls once the main thread has been stuck for `freeze_seconds`. Idle mode and round restarts don't count.
- **Deep timing.** Harmony prefixes, postfixes and finalizers, and the update methods of plugin components, get a small timing patch of their own. Transpilers change the game's code directly and can't be timed apart from it.
- **Memory.** Hotspot reads per-thread allocations when the runtime supports it and falls back to managed heap growth when it doesn't (Mono under Unity). Heap growth counts what the heap grew by, which is a little more than the code asked for because the GC rounds every object up; allocations on other threads count too, and a collection mid-call hides what was allocated. Treat it as an approximation that finds the big allocators.
- **Frames.** A component measures the real time between two frames, skipping idle mode, round restarts and a couple of transition frames right after them. Anything over `spike_threshold_ms` is kept with the five heaviest things that ran in it, the player count, how much the heap grew and whether a collection ran. A 30-minute ring buffer of 10-second buckets (`avg ms`, `max ms`, players, GC, spikes) is included in reports for a continuous timeline in the web viewer.
- **Idle mode.** While the server is empty and idles, the clock behind every per-second number stops and calls aren't counted, only errors are. "Measuring for" is the time the server was really running.
- **Network.** Mirror reports every outgoing message to whoever listens. RPCs are shown by their method name.
- **Wrong thread.** LabAPI and the game aren't thread safe. If an event fires from a background thread, Hotspot doesn't time it but counts it, and `hotspot top` marks the handler with `calls off the main thread`.
- **Threads.** On Linux the list comes from `/proc`, with thread names. Mono on Windows doesn't list threads, so there it says so instead.

## What it costs

Measured on a Windows test server, 15.0 public beta, with and without Hotspot:

| | without | with |
|---|---|---|
| One event handler call | 132–149 ns | 216–240 ns |
| One coroutine step | | about 33 ns measured inside the wrapper |
| Heap size read | | 7 ns |
| Turning on deep timing | | 1–4 ms per method, once |

So Hotspot adds roughly 80–90 ns to every handler call. A busy server makes a few thousand handler calls a second, which comes to well under a millisecond per second. Whole-process CPU went up and down by more than that between runs, so it can't show the difference at all.

Things that do cost something, only when you ask for them:

- `hotspot deep patches` (and `deep on`) freezes the server for a few milliseconds per patch method while it patches. On a server with hundreds of patches, do it when nobody is playing, or set `deep_timing_on_start`.
- `hotspot network` makes Mirror box every outgoing message, which adds garbage. That's why it stops by itself.
- `hotspot report` takes a quick snapshot on the main thread, then samples threads, formats and writes the file on a background thread. The path shows up in the server console once it's done.
- `hotspot share` does the same and posts the text to `share_url` (no player names or IPs; stored for 30 days on `hotspot.enzoku.com`). Nothing is uploaded unless you run the command.
- A trace holds up to about 500 000 calls in a 12 MB buffer, allocated the first time you record one. The file is written on a background thread when the recording ends; the path shows up in the server console once it's done.

The freeze watchdog is one sleeping thread that wakes four times a second. After a freeze it samples thread CPU for one second, so the file shows whether the main thread was spinning or waiting.

## What it can't see

- The game's own code outside coroutines, physics, and the network layer. A spike shows how much time went there as "more than a normal frame that Hotspot didn't see". If that was most of the frame, `hotspot` and the console warning name no plugin for it.
- Harmony transpilers.
- The conditions passed to `Timing.WaitUntilTrue` and `WaitUntilFalse`. MEC checks them every frame outside the coroutine, so that time isn't charged to anyone.
- EXILED's own events. EXILED plugins that use them aren't timed per handler. Their coroutines are.
- Time other threads spend, other than in `hotspot threads`.

## Installation

Download the zip from the releases page and unpack it into your server's `LabAPI` folder:

- Windows: `%AppData%\SCP Secret Laboratory\LabAPI`
- Linux: `~/.config/SCP Secret Laboratory/LabAPI`

That puts `Hotspot.dll` in `plugins/global` and `0Harmony.dll` in `dependencies/global`. If you already have `0Harmony.dll` 2.4.3 or newer there, keep yours. Restart the server and look for this line:

```
Successfully enabled 'Hotspot', Version: 1.4.1
```

Once the server waits for players, Hotspot says what it is timing:

```
[INFO] [Hotspot]
██╗  ██╗ ██████╗ ████████╗███████╗██████╗  ██████╗ ████████╗        █
██║  ██║██╔═══██╗╚══██╔══╝██╔════╝██╔══██╗██╔═══██╗╚══██╔══╝        █
███████║██║   ██║   ██║   ███████╗██████╔╝██║   ██║   ██║           █
██╔══██║██║   ██║   ██║   ╚════██║██╔═══╝ ██║   ██║   ██║          ▄█▄  ▄
██║  ██║╚██████╔╝   ██║   ███████║██║     ╚██████╔╝   ██║     ▄  ▄ ███ ▄█ ▄
╚═╝  ╚═╝ ╚═════╝    ╚═╝   ╚══════╝╚═╝      ╚═════╝    ╚═╝     █████████████
Hotspot 1.5.0 (up to date) by enzoku.com
Timing   214 event handlers from 18 plugins, coroutines
Status   type "hotspot" to see what is slowing the server down
```

On a few holidays the logo looks different. If your console is narrower than about 110 characters, set `startup_logo: false` for a small block.

Give your staff the permission in `LabAPI/configs/permissions.yml`:

```yaml
owner:
  inherited_groups: []
  permissions:
  - hotspot.view
```

## Config

`LabAPI/configs/<port>/Hotspot/config.yml` is created on the first start. Restart the server after changing it.

| Key | Default | |
|---|---|---|
| `profile_events` | `true` | Time event handlers |
| `profile_coroutines` | `true` | Time MEC coroutines |
| `deep_timing_on_start` | `false` | Run `hotspot deep on` at the first lobby |
| `spike_threshold_ms` | `50` | A frame longer than this counts as a spike |
| `spike_history` | `50` | How many spikes to keep |
| `log_spikes` | `true` | One console line per spike, at most every 10 seconds |
| `freeze_seconds` | `3` | Write a freeze file when no frame ends for this long. `0` turns it off |
| `report_on_round_end` | `false` | Write a report file at the end of every round |
| `share_url` | `https://hotspot.enzoku.com` | Where `hotspot share` uploads reports. Leave empty to disable it |
| `update_check` | `true` | Say in the console when a newer Hotspot is out |
| `startup_logo` | `true` | Show the big logo once the server is up. `false` shows a small block |
| `holiday_logos` | `true` | Change the logo around Christmas, New Year, Easter, the 4th of July and Halloween |

### Update check

When the server starts, and at most once a day when a new round loads, Hotspot asks `github.com/StanleyDE/Hotspot/releases/latest` which version is the newest. It's a plain request without your server's name, port or Hotspot version; GitHub sees your IP address like with any request. If there is a newer stable release you get one line with a link. Nothing is downloaded, and if GitHub can't be reached nothing happens. Set `update_check: false` to turn it off.

If a game update changes something Hotspot relies on, that part turns itself off and logs a warning. The rest keeps working.

## Requirements

- SCP:SL 15.0 public beta or early access, with LabAPI 2.0.0
- Works with or without EXILED 10.0.0-beta1

## Tips for plugin developers

- Run `hotspot reset`, do the thing you want to test, then `hotspot top 20 YourPlugin`.
- `max ms` matters more than `ms/s`. A handler that takes 80 ms once a round is a hitch every player sees. One that takes 10 µs a thousand times a second isn't. `hotspot top max 20 YourPlugin` sorts by it.
- High `KB/s` on something that runs every frame means more garbage collections, and those are spikes for everybody.
- A coroutine that yields `Timing.WaitForOneFrame` runs every frame. If it has a high call count and doesn't need to, wait longer between steps.
- `hotspot trace 10`, then drop the file into ui.perfetto.dev, shows exactly what ran in which frame.

## Checking the numbers

`lab/` holds `HotspotLab`, a test plugin that never ships. It burns a known amount of time in every place Hotspot looks: a coroutine, a component, a Harmony postfix, an event handler, a delayed call, an event raised from a worker thread, and a loop that allocates. It times all of that itself and prints it with `hlab truth`, so you can put the two side by side. Results from the 15.0 public beta:

| Case | HotspotLab's own stopwatch | Hotspot |
|---|---|---|
| Coroutine, busy 0.3 ms per frame | 300 us per step | 303 us |
| Component `Update`, busy 0.5 ms | 501 us | 505 us |
| Harmony postfix, busy 0.2 ms | 200 us | 204 us |
| Event handler sleeping 80 ms | 80.5 ms | 80.6 ms, right plugin |
| `CallDelayed` sleeping 60 ms | 61.0 ms | 61.1 ms, charged to HotspotLab |
| Event raised 5 times from a worker thread | 5 | 5 calls off the main thread |
| 512 KB allocated per frame | about 31 MB/s asked for | 40 MB/s heap growth, all on AllocLoop |

`tests/` has the logic tests: `dotnet run -c Release --project tests/Hotspot.Tests`.

## Reporting a problem

Open an issue with your game version, the Hotspot version, whether you run EXILED, and the output of `hotspot report` if you can get one.

## Building

Set `SL_REFERENCES` to the server's `SCPSL_Data/Managed` folder, or copy the DLLs listed in `Hotspot.csproj` into `lib`. Then run:

```
dotnet build -c Release
```

## License

MIT. The release zip includes [Harmony](https://github.com/pardeike/Harmony), also MIT.
