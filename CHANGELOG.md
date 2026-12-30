# Changelog

## 1.0.7

- Fixed an "Index was outside the bounds of the array" error in `ConstructionModuleComponent.InsertBuildTarget` when pasting a large blueprint while the drones' task count was above the game's maximum of 4, for example after a mod applied a drone upgrade twice.
- The upgrades' names and descriptions can be shown in another language: English (default), Chinese or Turkish, with `Language` in the config file.

## 1.0.6

- Guarded `Plugin.Update` with `!DSPGame.IsMenuDemo && !GameMain.isLoading` (and cleared `appliedFor` when unloaded) so `ResetResearch = true` is no longer consumed by the main menu demo before loading a save.
- Protected in-flight BAB repair drones in `ReleaseStuckTargets` (`s.repairerCount > 0`) so duplicate repair drones are not dispatched.
- Replaced flat `1e-30f` `GetBuildValue` underflow floor with a monotonic distance- and priority-preserving fallback past ~3.2 km.
- Tightened `NeedsAll` to spherical `sqrMagnitude > 260^2` (covering cube corners) with `areaRadius <= 0` fast-skip plus `bucketMap.Length` and `cellSize` guards, and replaced full-planet hash bucket walks across `SearchRepairTargets`, `SearchAutoReconstructTargets`, `AutoReconstructAllInstantly`, `SearchBuildTargets`, and `PlaceItems` with exact targeted bucket helpers (`BuildReadyBuckets`, `PlaceItemBuckets`, `DestroyedPrebuildBuckets`, `RepairBuckets`), O(1) empty-pool fast paths, early `seen >= liveCount` exit in `ReleaseStuckTargets`, and a per-thread per-tick snapshot cache so multiple BABs on large GalacticScale planets scan `prebuildPool` at most once per tick (fixes severe FPS drop on radius > 260 planets and planet-wide coverage).
- Made `PrebuildSearchEnter`/`Leave` and `SearchEnter`/`Leave` re-entrant via Harmony `__state`, used unsigned `>> 22` in `PrebuildBuckets`, cached `MechaDroneEnergy` in a `volatile float`, switched polling to `Time.unscaledTime`, and added `OnDestroy()` cleanup.

## 1.0.5

- Fixed construction drones not reaching across gas giants and very large planets (such as GalacticScale gas giants when placing orbital collectors):
  - Gas giants now receive an extra-high coverage range: stages 1-9 scale with the gas giant's radius (at least 4x), and stage 10 uses at least 50,000 m (or `4 * realRadius + 2000 m` for even larger modded gas giants), updating immediately when arriving at or leaving a planet while still saving the original base range.
  - Fixed `ConstructionModuleComponent.GetBuildValue` underflowing to `0` past ~3.2 km (`Pow(0.99999, dist^2)`), which stopped `PreLaunchDrone` from launching drones to distant orbital collectors.
  - Extended the mecha construction drone recall distance in `ConstructionSystem.UpdateDrones` (previously hardcoded to 10,000 m) to follow `mecha.buildArea`.
  - `HashSystem` bucket lookups now always walk active prebuild/object buckets when the search center lies outside the vanilla `[-270, 270]` hash box (gas giants and large modded planets).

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
