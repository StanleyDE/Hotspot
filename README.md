# Hotspot

A LabAPI plugin for SCP: Secret Laboratory 15.0 that tells you what is slowing your server down. It times every event handler and coroutine, says which plugin each one belongs to, and keeps the slowest frames with a list of what ran in them.

It's meant for server owners who want to know which plugin to blame for a laggy round, and for plugin developers who want to see what their code costs on a real server with real players.

## What you get

```
> hotspot
Hotspot, measuring for 42 min 10 s. 31 players.
Tick rate 59.2 of 60 (3600 frames in the last minute)
Frame time avg 16.90 ms, p95 18.40 ms, p99 31.02 ms, worst ever 412 ms
Spikes over the threshold: 14
Managed memory 612 MB, 388 garbage collections since start
Watching 214 event handlers

Main thread time per second, by plugin:
    21.40 ms/s  SCP:SL
     6.12 ms/s  SomeHudPlugin
     1.03 ms/s  RoundStats
     0.22 ms/s  Hotspot
```

The `ms/s` column is how many milliseconds of main thread time a plugin takes per second. At 60 ticks a second the whole server has about 1000 ms/s to spend, so a plugin at 6 ms/s costs you around 0.6% of a frame budget on average. The numbers that hurt are the spikes, not the averages.

```
> hotspot spikes 1
21:14:03  138 ms, 31 players, garbage collection ran
    92.4 ms  RoundStats  ServerEvents.RoundEnded -> StatsWriter.OnRoundEnded
    3.1 ms  SomeHudPlugin  SomeHudPlugin.Refresh
    42.5 ms outside events and coroutines (game, physics, network, patches, Unity components)
```

```
> hotspot top 5
   ms/s    avg ms   max ms     calls  plugin / what
   4.88     0.081      2.3    151080  SomeHudPlugin  SomeHudPlugin.Refresh
   1.02     0.013      0.9    196112  SCP:SL  Scp079Recontainer.UpdateRoutine
   0.93    15.420     92.4         3  RoundStats  ServerEvents.RoundEnded -> StatsWriter.OnRoundEnded
   0.41     0.002      0.3    488121  SomeAntiCheat  PlayerEvents.ValidatedVisibility -> Checks.OnVisibility  [12 errors]
   0.12     0.004      0.2     40210  Lobby  PlayerEvents.UpdatingEffect -> LobbyHandler.OnEffect
```

## Commands

Everything works from the Remote Admin console and the server console. Players need the `hotspot.view` permission.

| Command | What it does |
|---|---|
| `hotspot` | Tick rate, frame times, memory and time per plugin |
| `hotspot top [n] [plugin]` | The most expensive handlers and coroutines. Add a plugin name to only see that plugin |
| `hotspot spikes [n]` | The slowest recent frames and what ran in each of them |
| `hotspot patches [plugin]` | Every Harmony patch on the server, grouped by the plugin that owns it |
| `hotspot threads` | CPU use per thread since the last time you ran it |
| `hotspot report` | Writes all of the above into a text file in the Hotspot config folder |
| `hotspot reset` | Starts measuring from zero, useful right before you test something |

`hs` works as a short form.

## How it measures

- **Events.** Every handler subscribed to a LabAPI event is wrapped in a timer, including the ones that subscribed before Hotspot loaded. If a handler throws, the error is logged exactly like LabAPI would log it, naming the plugin that threw, and Hotspot counts it.
- **Coroutines.** Every MEC coroutine is timed step by step. `Timing.CallDelayed` and similar helpers are charged to the plugin whose method they call, not to MEC.
- **Frames.** A small component measures the real time between two frames. Anything over `spike_threshold_ms` is kept as a spike together with the five heaviest things that ran in it, the player count, and whether a garbage collection happened.
- **Threads.** On Linux the thread list comes from `/proc`, so you see thread names (Mono passes managed thread names through, cut to 15 characters). On Windows you only get thread ids.
- **Wrong thread.** LabAPI and the game are not thread safe. If an event fires from a background thread, Hotspot doesn't time it but counts it, and `hotspot top` marks the handler with `calls off the main thread`. That is almost always a bug worth fixing.

The cost is two timestamp reads per handler call and per coroutine step. That time is counted into the handler it wraps, so the numbers include it and nothing is hidden.

## What it can't see

Time spent in Harmony patches, in Unity components that plugins add themselves (`Update` on a `MonoBehaviour`), in the game's own code, and in garbage collection shows up as "outside events and coroutines" in a spike. `hotspot patches` and the `garbage collection ran` flag help you narrow that down. If a big part of every spike is outside, look at which plugins patch methods that run every frame.

EXILED plugins mostly subscribe to EXILED's own events, and Hotspot doesn't wrap those yet. Their coroutines are timed like everyone else's.

## Installation

Download the zip from the releases page and unpack it into your server's `LabAPI` folder:

- Windows: `%AppData%\SCP Secret Laboratory\LabAPI`
- Linux: `~/.config/SCP Secret Laboratory/LabAPI`

That puts `Hotspot.dll` in `plugins/global` and `0Harmony.dll` in `dependencies/global`. If you already have `0Harmony.dll` 2.4.3 or newer there, keep yours. Restart the server and look for this line:

```
Successfully enabled 'Hotspot', Version: 1.0.0
```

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
| `spike_threshold_ms` | `50` | A frame longer than this counts as a spike |
| `spike_history` | `50` | How many spikes to keep |
| `log_spikes` | `true` | One console line per spike, at most every 10 seconds |
| `report_on_round_end` | `false` | Write a report file at the end of every round |

If a game update changes something Hotspot relies on, that part turns itself off and logs a warning. The rest keeps working.

## Requirements

- SCP:SL 15.0 public beta or early access, with LabAPI 2.0.0
- Works with or without EXILED 10.0.0-beta1

## Tips for plugin developers

- Run `hotspot reset`, do the thing you want to test, then `hotspot top 20 YourPlugin`.
- `max ms` matters more than `ms/s`. A handler that takes 80 ms once a round is a visible hitch for every player; one that takes 0.01 ms a thousand times a second isn't.
- A coroutine that yields `0f` runs every frame. If it shows up with a high call count and doesn't need to, wait longer between steps.
- File writes, web requests and big LINQ queries in `RoundEnded`, `WaitingForPlayers` and `Joined` are the usual causes of spikes.

## Reporting a problem

Open an issue with your game version, the Hotspot version, whether you run EXILED, and the output of `hotspot report` if you can get one.

## Building

Set `SL_REFERENCES` to the server's `SCPSL_Data/Managed` folder, or copy the DLLs listed in `Hotspot.csproj` into `lib`. Then run:

```
dotnet build -c Release
```

## License

MIT. The release zip includes [Harmony](https://github.com/pardeike/Harmony), also MIT.
