# Nuclear Option – Adaptive Simulation Mod

A **BepInEx 5** plugin for **Nuclear Option** (Unity Mono) that reduces CPU physics and AI overhead during large battles by dynamically scaling unit simulation rates without altering combat outcomes, targeting, or damage calculations.

<details open>
<summary><strong>Description</strong></summary>

### What It Does
- Reduces unnecessary CPU work on distant, stationary, or non-combat ground, sea, and static units while keeping combat, targeting, missiles, and player aircraft at full fidelity.
- Caches initial `GroundVehicleFields` (mass, inertia tensor, suspension/speed parameters) per vehicle type on first spawn so repeated spawns skip redundant setup calculations.
- Optimizes fallen pilots with a 60s AI capture/rescue interval (closest unit), immediate 100m human-player rescue responsiveness, no friendly-rescue collisions, and a 300s despawn timer.
- **Multiplayer:** Runs full optimizations server-side on **Hosts** and **Dedicated Servers** (`Unit.LocalSim`), automatically protecting `Level 0` around all connected human players. Safe on **Clients** (only affects local aircraft and client debris).
- Includes a toggleable diagnostics HUD (hidden by default; `F9` default) and CSV/summary benchmark exporter (`F10` default) in `BepInEx/telemetry/`.

<details>
<summary><strong>Levels (Level 0 – Level 3)</strong></summary>

- **Level 0 – Full Simulation:** Player-controlled aircraft, missiles/projectiles, high-G or low-altitude aircraft, units near players, and units in active combat, targeted by missiles, repaired, or inside an explosion/shockwave blast radius. Opposing ground/sea units with long-range weapons (e.g., AGM-48) wake each other when within their longest weapon range.
- **Level 1 – Reduced Simulation:** Distant non-combat aircraft (`Aircraft.SetSimplePhysics()` + reduced AI pilot rate) and damaged ground/sea units outside immediate danger (exempt from shared caching so they can still blow up or sink).
- **Level 2 – Minimal Simulation:** Distant, undamaged, non-combat ground vehicles and ships (freecamera excluded from ground/sea viewer checks). Update frequency scales with speed (`km/h`), and undamaged units of the same type can reuse recent physics outcomes.
- **Level 3 – Sleeping:** Static buildings, ground radar installations, stationary kinematic vehicles, and settled distant wreckage/debris. Rigidbodies sleep while weapon turrets and radars stay active.

</details>

<details>
<summary><strong>Configuration</strong></summary>

Settings are generated in `BepInEx/config/com.nuclearoption.adaptivesim.cfg` and grouped by simulation level so every feature can be tuned or toggled independently:

- **`[0. General]`**: `EnableAdaptiveSimulation` (set `false` for pure vanilla baseline), `DebugLogging`, `MatchStartGracePeriodSec` (`15s`).
- **`[1. Level 0 - Full]`**: `PlayerViewDistance` (`8000m`), `CombatWakeCooldownSec` (`10s`), `ShockwaveWakeMultiplier` (`1.5x`).
- **`[2. Level 1 - Reduced]`**: `EnableSimpleAircraftPhysicsLod`, `EnableAIUpdateReduction`, `AircraftSimulationDistance` (`12000m`), `ReducedSimulationUpdateRate` (`2`), `DamagedUnitUpdateDivisor` (`2`).
- **`[3. Level 2 - Minimal]`**: `EnableSpeedScaledGroundSeaUpdates`, `GroundVehicleSimulationDistance` (`8000m`), `ShipSimulationDistance` (`12000m`), `MinMovingUpdateDivisor` (`2`), `MaxMovingUpdateDivisor` (`8`), `EnableSharedPhysicsCaching`.
- **`[4. Level 3 - Sleeping]`**: `EnableAutomaticRigidbodySleeping`, `DebrisSimulationDistance` (`4000m`), `StationarySpeedThresholdKmh` (`0.5 km/h`).
- **`[5. Fallen Pilots]`**: `EnableFallenPilotOptimization`, `FallenPilotDespawnSec` (`300s`), `FallenPilotCheckIntervalSec` (`60s`), `PlayerRescueDistance` (`100m`), `DisableFriendlyRescueCollision`.
- **`[6. Diagnostics]`**: `PerformanceStatistics` (`false` by default), `ProfileGameMethods`, `SampleRigidbodies`, `AutoRecordInMission`, `ToggleOverlayKey`, `ToggleBenchmarkKey`.

</details>

</details>

<details>
<summary><strong>Installation</strong></summary>

1. Install **BepInEx 5** (Mono x64) into your Nuclear Option game directory.
2. Copy `NuclearOption.AdaptiveSim.dll` into `BepInEx/plugins/NuclearOption-AdaptiveSim/`.
3. Launch the game once to generate `BepInEx/config/com.nuclearoption.adaptivesim.cfg`.

</details>

<details>
<summary><strong>Building from Source</strong></summary>

Requires **.NET SDK** (targeting `net472`), **BepInEx 5**, and a local installation of **Nuclear Option**:

```bash
dotnet build NuclearOption-AdaptiveSim.csproj -c Release
```

The project references Nuclear Option's `Managed` and `BepInEx/core` assemblies and copies the compiled `NuclearOption.AdaptiveSim.dll` to `BepInEx/plugins/NuclearOption-AdaptiveSim/`.

</details>

## License

This project is licensed under the [MIT License](LICENSE).
