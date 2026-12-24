# Reading the output

All examples are from the same run as the pictures in the [README](../README.md): 20 dummies on a local server and `HotspotLab`, a test plugin that burns a known amount of time. Only the freeze is from an earlier one. Long outputs are cut with `...`.

- [Slow frames](#slow-frames)
- [The most expensive calls](#the-most-expensive-calls)
- [Things that pile up](#things-that-pile-up)
- [Network traffic](#network-traffic)
- [Freezes](#freezes)
- [Testing your own plugin](#testing-your-own-plugin)

## Slow frames

At 60 ticks a second a frame has 16.7 ms. A frame over `spike_threshold_ms` is kept with the five heaviest things that ran in it.

```
> hotspot spikes
13:50:58  98 ms, 20 players, 296 KB allocated
    80.7 ms  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted
    0.5 ms  HotspotLab  BusyComponent.Update
    0.3 ms  HotspotLab  LabPlugin.BusyLoop
    0.2 ms  HotspotLab  postfix on NetworkServer.NetworkLateUpdate (LabPlugin.LateUpdatePostfix)
    0.0 ms  HotspotLab  LabPlugin.AllocLoop
    0.0 ms more than a normal frame that Hotspot didn't see (game, physics, network, patches, Unity components)
    live: 943 networked objects, 0 ragdolls, 455 pickups, 0 toys, 35 coroutines
...
```

Here one event handler took 80.7 of the 98 ms, so that's the one to fix.

If the line "more than a normal frame that Hotspot didn't see" has the big number instead, the time went into something Hotspot isn't timing yet. Run `hotspot deep on` and wait for the next slow frame. If it still says so after that, it's probably the game itself. "garbage collection ran" in the first line explains unseen time too. Then look at who allocates the most with `hotspot top alloc`.

## The most expensive calls

```
> hotspot top 8 HotspotLab
Most expensive over 1 min 14 s, by ms/s:
   ms/s    avg us   max ms     calls    KB/s  plugin / what
  22.58     523.6     71.2      3233       0  HotspotLab  BusyComponent.Update
  17.78     302.7      0.4      4406       1  HotspotLab  LabPlugin.BusyLoop
   9.70     225.0     71.2      3233       0  HotspotLab  postfix on NetworkServer.NetworkLateUpdate (LabPlugin.LateUpdatePostfix)
   2.20   11307.7     80.9        15       0  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted  [+0.07 ms/s in timed calls inside]
   1.86      31.7      5.0      4406    4989  HotspotLab  LabPlugin.AllocLoop
...
```

| Column | |
|---|---|
| `ms/s` | Main thread time per second, without other timed calls that ran inside it |
| `avg us` | Average length of a whole call, in microseconds |
| `max ms` | The longest single call |
| `KB/s` | How much the heap grew while it ran. This is what triggers garbage collections |

`max ms` matters more than `ms/s`. The event handler above is only fourth in the list and still causes the worst hitches. `hotspot top max` sorts by that column:

```
> hotspot top max 4 HotspotLab
Most expensive over 1 min 16 s, by max ms:
   ms/s    avg us   max ms     calls    KB/s  plugin / what
   2.16   10601.0     80.9        16       0  HotspotLab  ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted  [+0.07 ms/s in timed calls inside]
  22.70     523.2     71.2      3307       0  HotspotLab  BusyComponent.Update
   9.74     224.5     71.2      3307       0  HotspotLab  postfix on NetworkServer.NetworkLateUpdate (LabPlugin.LateUpdatePostfix)
   0.80   30381.0     60.6         2       0  HotspotLab  MEC _DelayedCall -> LabCommand.Execute (lambda)
```

Two notes can follow a line. `[3 errors]` means the code threw that often. `[5 calls off the main thread]` means the event was raised from a background thread, which neither LabAPI nor the game is built for.

## Things that pile up

Lag often isn't one slow method but something nobody cleans up. `hotspot entities` counts what is alive right now, with the change since the round started in brackets.

```
> hotspot entities
Right now, change since the round started in brackets:
     945 (+61)    networked objects
       0 (0)      ragdolls
     457 (+30)    pickups
       0 (0)      admin toys
      35 (+32)    coroutines
...
Coroutines by plugin:
      32  HotspotLab
      30    LabPlugin.Parked
       1    LabPlugin.BusyLoop
       1    LabPlugin.AllocLoop
       3  SCP:SL
...
```

30 coroutines called `Parked` that never finish: that's a leak, and in this case a planned one. Run the command a few times over a round. A number that only ever grows is worth a look.

## Network traffic

```
> hotspot network 15
Recording outgoing traffic for 15 s. Run 'hotspot network' afterwards.

> hotspot network
Outgoing traffic over 15 s, 17.7 KB/s in total:
     KB/s   sent/s  message (sent/s counts every player a message went to)
    17.14     1194 FpcPositionMessage
     0.41       60 SubroutineMessage
     0.12       60 TimeSnapshotMessage
     0.03        1 EntityStateMessage
```

Player positions are usually at the top. If a plugin's RPC or a spawn message gets close to them, that's where your bandwidth goes.

## Freezes

An endless loop, a deadlock or `.Result` on a web request stops the main thread for good. No frame ends, so no command works either. Hotspot's watchdog runs on its own thread and still gets a message out:

```
[ERROR] [Hotspot] The main thread has been stuck for 3.2 s, inside HotspotLab (ServerEvents.CommandExecuted -> LabPlugin.OnCommandExecuted). Details in .../freeze-2026-12-20-204214.txt
[INFO] [Hotspot] The main thread was stuck for 6.0 s and is running again.
```

The file lists the calls that were open at that moment, outermost first. On Linux it also shows CPU per thread: a main thread near 100% is stuck in a loop, near 0% it's waiting for something.

## Testing your own plugin

1. `hotspot reset`
2. Do the thing you want to test.
3. `hotspot top 20 YourPlugin`, then `hotspot top max 20 YourPlugin`

A coroutine that yields `Timing.WaitForOneFrame` runs 60 times a second. If it doesn't have to, wait longer between steps.

For the order of things inside a frame, run `hotspot trace 10` and drop the file into [ui.perfetto.dev](https://ui.perfetto.dev). To see whether a change helped, write a `hotspot report` before and after it and compare the two in the [web viewer](https://hotspot.enzoku.com).
