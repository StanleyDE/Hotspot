![Hotspot](docs/banner.svg)

[![Latest release](https://img.shields.io/github/v/release/StanleyDE/Hotspot?style=flat-square&labelColor=21262d&color=ff5a4e)](https://github.com/StanleyDE/Hotspot/releases/latest)
![SCP:SL 15.0](https://img.shields.io/badge/SCP%3ASL-15.0-ff7a48?style=flat-square&labelColor=21262d)
![LabAPI 2.0.0](https://img.shields.io/badge/LabAPI-2.0.0-ff9a47?style=flat-square&labelColor=21262d)
[![MIT license](https://img.shields.io/github/license/StanleyDE/Hotspot?style=flat-square&labelColor=21262d&color=ffb347)](LICENSE)

Your server stutters, you run thirty plugins, and nobody knows which one it is. Hotspot is a LabAPI plugin for SCP: Secret Laboratory 15.0 that times every event handler and coroutine on the server and puts the plugin's name next to the number.

[Download](https://github.com/StanleyDE/Hotspot/releases/latest) · [Installation](#installation) · [Commands](#commands) · [Reading the output](docs/reading-the-output.md) · [How it works](docs/how-it-works.md) · [Web viewer](https://hotspot.enzoku.com)

Type `hotspot` in the server console or in Remote Admin. The first line is the short answer (output slightly shortened):

![Output of the hotspot command: 5 slow frames, mostly HotspotLab](docs/status.svg)

`ms/s` is how many milliseconds of every second the main thread spends on something. 56 ms/s is about 6% of it, which nobody notices. The five slow frames are what players feel, so Hotspot keeps each one together with whatever ran in it:

![Five slow frames and the call that held each of them up](docs/spikes.svg)

Both pictures are from one run on a test server, next to `HotspotLab`, a plugin in this repo that wastes time on purpose. That way the right answer is known beforehand, and [the two can be compared](docs/how-it-works.md#is-it-accurate).

## <a name="where-to-start"></a><img src="docs/icons/target.svg" width="30" align="absmiddle" alt=""> Where to start

| | What you see | Run |
|---|---|---|
| <img src="docs/icons/spike.svg" width="26" align="absmiddle" alt=""> | A hitch every now and then | `hotspot spikes` |
| <img src="docs/icons/gauge.svg" width="26" align="absmiddle" alt=""> | The tick rate is always too low | `hotspot top` |
| <img src="docs/icons/pile.svg" width="26" align="absmiddle" alt=""> | It gets worse the longer the round goes on | `hotspot entities` |
| <img src="docs/icons/search.svg" width="26" align="absmiddle" alt=""> | `hotspot spikes` says most of the time went unseen | `hotspot deep on`, then wait for the next hitch |
| <img src="docs/icons/network.svg" width="26" align="absmiddle" alt=""> | Players lag, but the tick rate is fine | `hotspot network` |
| <img src="docs/icons/freeze.svg" width="26" align="absmiddle" alt=""> | The server hangs completely | Look for a `freeze-*.txt` in the Hotspot config folder |
| <img src="docs/icons/share.svg" width="26" align="absmiddle" alt=""> | You want someone else to take a look | `hotspot share` |

The freeze file is written by a separate thread while the main thread is still stuck, so it's there even if your host kills the server.

## <a name="installation"></a><img src="docs/icons/install.svg" width="30" align="absmiddle" alt=""> Installation

1. Download the zip from the [latest release](https://github.com/StanleyDE/Hotspot/releases/latest).
2. Unpack it into your server's `LabAPI` folder: `%AppData%\SCP Secret Laboratory\LabAPI` on Windows, `~/.config/SCP Secret Laboratory/LabAPI` on Linux. If you already have `0Harmony.dll` 2.4.3 or newer in `dependencies/global`, keep yours.
3. Restart the server. Once it waits for players, you should see this:

   ![Hotspot's logo and status in the server console](docs/startup.svg)

4. Remote Admin needs a permission. Give it to your staff in `LabAPI/configs/permissions.yml`:

   ```yaml
   owner:
     inherited_groups: []
     permissions:
     - hotspot.view
   ```

You need SCP:SL 15.0 (public beta or early access) with LabAPI 2.0.0. It works with EXILED 10 too (tested with 10.0.0-beta1): install it the same way, and EXILED plugins show up by name with their event handlers and coroutines. I test on Windows; Linux should work, but if something looks off there, please open an issue.

## <a name="commands"></a><img src="docs/icons/terminal.svg" width="30" align="absmiddle" alt=""> Commands

`hs` is short for `hotspot`. Results that take a moment, like the link from `hotspot share`, come back to whoever typed the command.

| Command | |
|---|---|
| `hotspot` | Tick rate, frame times, memory and time per plugin |
| `hotspot top [n] [plugin]` | The most expensive handlers, coroutines and methods |
| `hotspot top max\|alloc\|calls [n] [plugin]` | The same list, sorted by longest call, heap growth or call count |
| `hotspot spikes [n]` | The latest slow frames and what ran in them |
| `hotspot entities` | Objects, pickups, ragdolls, toys and running coroutines, and how many were added since the round started |
| `hotspot deep on` | Also time Harmony patches and the `Update` methods of plugin components. `deep patches` and `deep components [name]` do one of the two, `deep off` stops both |
| `hotspot network [s]` | Record outgoing traffic per message type, 30 seconds by default, and show it when it's done |
| `hotspot trace [s]` | Record every timed call into a file for [Perfetto](https://ui.perfetto.dev) or [speedscope](https://www.speedscope.app), 10 seconds by default |
| `hotspot patches [plugin]` | Every Harmony patch and who owns it |
| `hotspot threads` | CPU use per thread since the last time you ran it (Linux only) |
| `hotspot report` | Write all of it to a text file |
| `hotspot share` | Upload a report and get a link |
| `hotspot reset` | Start measuring from zero |

[Reading the output](docs/reading-the-output.md) goes through them with examples.

## <a name="web-viewer"></a><img src="docs/icons/viewer.svg" width="30" align="absmiddle" alt=""> Web viewer

[hotspot.enzoku.com](https://hotspot.enzoku.com) turns a report into something you can click through. You can also load two reports and compare them, before and after a change.

![The run from above in the web viewer, with one slow frame opened](docs/viewer.png)

Files you open there stay in your browser. Only `hotspot share` uploads anything, and only when you run it: no player names, no IPs, deleted after 30 days. You also get a second link to delete the report earlier. The viewer's source is in [hotspot-web](https://github.com/StanleyDE/hotspot-web).

## <a name="config"></a><img src="docs/icons/config.svg" width="30" align="absmiddle" alt=""> Config

`LabAPI/configs/<port>/Hotspot/config.yml` is created on the first start. Restart the server after changing it.

| Key | Default | |
|---|---|---|
| `profile_events` | `true` | Time event handlers |
| `profile_coroutines` | `true` | Time MEC coroutines |
| `deep_timing_on_start` | `false` | Run `hotspot deep on` at the first lobby |
| `spike_threshold_ms` | `50` | A frame that takes longer counts as slow |
| `spike_history` | `50` | How many slow frames to keep |
| `log_spikes` | `true` | One console line per slow frame, at most every 10 seconds |
| `freeze_seconds` | `3` | Write a freeze file when no frame ends for this long, `0` turns it off. At least 10 seconds while the server is empty and idles |
| `report_on_round_end` | `false` | Write a report after every round |
| `share_url` | `https://hotspot.enzoku.com` | Where `hotspot share` uploads to. Empty turns sharing off |
| `update_check` | `true` | Say in the console when a newer Hotspot is out |
| `startup_logo` | `true` | The big logo. `false` shows a small block, for consoles narrower than about 110 characters |
| `holiday_logos` | `true` | Dress the logo up around Christmas, New Year, Easter, the 4th of July and Halloween |

![The startup logo at Christmas, Halloween, Easter and on the 4th of July](docs/holidays.svg)

The update check asks GitHub for the latest release when the server starts and at most once a day after that. It doesn't send your server's name, port or version, and it never downloads anything.

## <a name="what-it-costs"></a><img src="docs/icons/cost.svg" width="30" align="absmiddle" alt=""> What it costs

About 80 to 90 ns per event handler call. A busy server makes a few thousand of those a second, so all of it together stays well under a millisecond per second. Deep timing freezes the server for 1 to 4 ms per method while it patches, so switch it on when nobody is playing. [How it works](docs/how-it-works.md#what-it-costs) has the measurements.

## <a name="what-it-cant-see"></a><img src="docs/icons/blind.svg" width="30" align="absmiddle" alt=""> What it can't see

- The game's own code outside coroutines, physics and the network layer. A slow frame shows that part as time Hotspot didn't see, and if it was most of the frame, no plugin gets the blame.
- Harmony transpilers. They change the game's code directly, so there is nothing separate to time.
- Events that EXILED plugins define themselves. EXILED's own events are timed.
- The conditions in `Timing.WaitUntilTrue` and `WaitUntilFalse`, which MEC checks outside the coroutine.

If a game update breaks something Hotspot relies on, that part turns itself off with a warning and the rest keeps running.

## <a name="building"></a><img src="docs/icons/build.svg" width="30" align="absmiddle" alt=""> Building

Set `SL_REFERENCES` to the server's `SCPSL_Data/Managed` folder, or copy the DLLs listed in `Hotspot.csproj` into `lib`. Then:

```
dotnet build -c Release
dotnet run -c Release --project tests/Hotspot.Tests
```

Found a bug? Open an issue with the output of `hotspot report` and tell me whether you run EXILED.

MIT licensed. The release zip includes [Harmony](https://github.com/pardeike/Harmony), also MIT.
