# MJAutoConfig 0.1.2

A Kerbal Space Program 1.12.5 plugin that sets up **MechJeb2 2.15.4** for you. You type the orbit you
want; MJAutoConfig scans your rocket and configures MechJeb's Ascent Guidance to fly **one continuous
burn from the launch pad straight into that orbit**: no coast, no separate circularization burn, and
the engines stop once the orbit is reached. Built and tuned for real-scale planets (e.g. Sol / RSS,
where reaching Earth orbit takes about 9.4 km/s), and it also works on stock-size planets.

It only changes MechJeb **setting values**. It never engages, starts or arms an autopilot, and it does
not patch or modify MechJeb itself.

## Requirements

- Kerbal Space Program 1.12.5
- MechJeb2 2.15.4 (other versions are not supported)
- ToolbarController
- ClickThroughBlocker

## Install

Download `MJAutoConfig-<version>.zip` from the **Releases** page, then copy the `GameData/MJAutoConfig`
folder from the zip into your KSP `GameData` folder, so you end up with
`Kerbal Space Program/GameData/MJAutoConfig/Plugins/MJAutoConfig.dll`.

To uninstall, delete `GameData/MJAutoConfig`.

## How to use it

1. Build a rocket with MechJeb on it and put it on the launch pad.
2. In MechJeb's **Ascent Guidance**, select **PVG** (Primer Vector Guidance) and type the periapsis, apoapsis and inclination you want.
3. Engage the ascent autopilot yourself.

That's it. MJAutoConfig scans the rocket automatically when the flight scene loads and keeps MechJeb
set up for the one-burn ascent. Opening its window (the **MJ AutoConfig** toolbar button) is optional;
it shows:

- **Scan:** total mass, and per stage: wet/dry mass, delta-v, TWR, solid boosters, parachutes, landing
  gear and fairings, plus the launch body and latitude.
- **Target:** the orbit you typed, the delta-v it needs against what the rocket has, and red warnings
  for problems (not enough delta-v, an inclination you can't reach from your latitude, periapsis left
  at 0 or inside the atmosphere, apoapsis below periapsis).
- **Preview tables:** every setting with its current value, the proposed value and the reason.
  Settings that would not change are greyed out.
- Buttons: **Apply Ascent**, **Apply Landing**, **Rescan**, **Close**.

Every change it makes is written to `KSP.log` with the prefix `[MJAutoConfig]`.

## What it sets (Ascent, Primer Vector Guidance)

Only while PVG is the ascent type selected in MechJeb. MJAutoConfig never changes the ascent type, and
with any other type selected it leaves every ascent setting alone.

| Setting | Value | Why |
|---|---|---|
| Coast | Off | One burn, no engine-off coast |
| Skip circularization | On | No separate circularization burn afterwards |
| Autostage | On | Keeps staging so the burn carries on through every stage |
| Staging trigger | Off | Guidance takes over after max-Q instead of waiting for a stage |
| Last stage / optimize stage | The stage at which the rocket's total delta-v first covers the orbit | Earlier stages burn out fully; this one is cut off exactly at the target orbit. Spacecraft stages above it are not used for the ascent |
| Unguided stages | Solid-fuel stages | Solids can't be throttled or shut down |
| Pitch start / pitch rate | From liftoff TWR (table below) | So guidance takes over smoothly instead of snapping the nose down |
| Limit Q-alpha | On when fairings are present | Limits aerodynamic load on fairings |
| Inclination | Your value, unless your launch latitude can't reach it | Then the nearest reachable value (only on **Apply Ascent**) |
| Orbit altitude | Your value; if left at 0, top of the atmosphere + 60 km | Only on **Apply Ascent** |

Pitch program by liftoff TWR:

| Liftoff TWR | Pitch start | Pitch rate |
|---|---|---|
| below 1.0 | not changed (the rocket can't lift off) | |
| 1.0 - 1.2 | 60 m/s | 0.4 deg/s |
| 1.2 - 1.4 | 50 m/s | 0.5 deg/s (MechJeb's own real-scale default) |
| 1.4 - 1.7 | 45 m/s | 0.6 deg/s |
| 1.7 and up | 40 m/s | 0.7 deg/s |

## The ascent lock

The lock is on by default (there is a checkbox in the window). While PVG is selected, about once a
second it puts back any of the ascent settings above that have been changed, for example if coasting
is switched on, so the ascent stays a single burn. Switches are put back at once; typed
numbers are put back once they have stopped changing for 3 seconds, so it never fights your typing.

- **Never locked:** your periapsis, apoapsis and inclination.
- **Stage plan** (last stage, pitch program, solids, Q-alpha) is only locked when the rocket was
  scanned on the launch pad, because stage numbers and delta-v are only right from there.
- Turning the lock off lasts until you leave the flight; it is on again for every new flight scene.

## Landing

**Apply Landing** sets MechJeb's landing autopilot:

- **Deploy chutes:** on only if the vessel has stock parachutes, staged from the first chute stage.
  RealChute parachutes can't be deployed by MechJeb, so it says so and leaves chutes off.
- **Deploy gear:** on only if the vessel has deployable landing gear, staged from the first gear stage.
- **Touchdown speed:** the value in the window (default 2.0 m/s).

## Tips

- **No pause between stages:** MechJeb waits 0.5 s after staging. Put each decoupler in the same stage
  as the next stage's engines so thrust never drops out.
- **Leave MechJeb's acceleration limit off.** PVG plans the ascent at full thrust and never reads the
  limit; only the throttle obeys it. With the limit on, the upper stage falls behind the plan, PVG's
  optimizer fails ("converged optimizer failed" in KSP.log) and the apoapsis overshoots the target.
  MechJeb's own "RO defaults" turn the limit off for the same reason. A nearly empty upper stage
  accelerating hard at the end is normal.
- **Watch the hand-over:** during the gravity turn, MechJeb's status line shows how far the rocket's
  direction is from the pitch guidance wants. If it reaches about 0 before the air thins out, guidance
  takes over smoothly.

## Limitations

- Only MechJeb2 2.15.4. If a MechJeb setting can't be found, the window shows
  `MechJeb 2.15.4 field not found: <name>` and disables that Apply button instead of failing.
- The rules are rule-of-thumb, not a full trajectory simulation; very unusual rockets may need the pitch
  values adjusted (turn the lock off to keep your own).
- Switching from PVG to another ascent type does not undo settings already applied. Some, such as
  autostage and skip circularization, are shared with Classic ascent, so check them there.

## Building from source

The plugin project is `src/MJAutoConfig` in this repository (`Source/MJAutoConfig` in the release zip).
It targets .NET Framework 4.7.2 and references the KSP, ToolbarController and ClickThroughBlocker DLLs
from your KSP install (set `KSPRoot` if KSP isn't in the default Steam folder). MechJeb is accessed by
reflection only, so it isn't referenced. The build puts the DLL in `GameData/MJAutoConfig/Plugins`.

```
dotnet build -c Release -p:KSPRoot="C:\path\to\Kerbal Space Program"
```

- `tests/MJAutoConfig.Tests`: console test runner for the ascent and landing rules
  (`tests/MJAutoConfig.Tests/bin/Release/net472/MJAutoConfig.Tests.exe`).
- `tools/MJDump`: the reflection / IL dump tool used to confirm every MechJeb 2.15.4 member name the
  plugin uses. Not shipped.

## License

MIT, see [LICENSE](LICENSE).
