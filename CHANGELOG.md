# Changelog

## 1.0.4

- Faster on large builds: with a wide drone range, every search for something to build walked every building, tree and stone of the planet, and fast drones search many times a second. The frame rate dropped until the build was done. The searches now look only where something is waiting to be built.
- The check that hands stuck targets to bases that can launch now runs twice a second instead of every tick.

## 1.0.3

- Fixed: drones sometimes left work unfinished until the player came close. A battlefield analysis base with no idle drones or no energy to launch kept building and repair targets for itself, and the mecha waited behind them. Such targets now go to whoever can launch.
- Fixed: the game called mecha repair drones back at 120 m from the mecha, so with a wider range they flew out and back without repairing. They now follow the drone range.
- New `MechaDroneEnergy` setting (section `Energy`): how much of the game's energy cost the mecha's drones pay for flying and repairing, from 1 (the game's cost) down to 0 (free).

## 1.0.2

- The mod no longer fills the BepInEx log with its own status lines.

## 1.0.1

- Mod page text update; no code changes.

## 1.0.0

First release.

- Ten Drone Coverage upgrade stages for the mecha and battlefield analysis bases; stage 10 covers the whole planet.
- `ResetResearch` setting: resets the upgrades of the game to stage 0 and the ranges to the original.
