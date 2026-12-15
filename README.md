# Nuclear Option – Adaptive Simulation Mod

A **BepInEx 5** plugin for **Nuclear Option** (Unity Mono) that reduces CPU physics and AI overhead during large battles by dynamically scaling unit simulation rates across four levels (`Level 0` to `Level 3`) without altering combat outcomes, targeting, or damage calculations.

## What It Does

- **Level 0 – Full Simulation**
  - Player-controlled aircraft, missiles/projectiles, high-G or low-altitude aircraft, units near the player, and units in active combat, targeted by missiles, repaired, or inside an explosion/shockwave blast radius.
  - Opposing ground/sea units carrying long-range weapons (e.g., AGM-48) automatically promote each other to Full Simulation when within the longest weapon range between them.
- **Level 1 – Reduced Simulation**
  - Distant non-combat aircraft (`Aircraft.SetSimplePhysics()` + reduced AI pilot input rate).
  - Damaged ground/sea units when not in immediate danger (exempt from shared caching so they can still sink or detonate).
- **Level 2 – Minimal Simulation**
  - Distant, undamaged, non-combat ground and sea units (when no spawned player aircraft is nearby—freecamera is excluded).
  - Update frequency scales inversely with unit speed (`km/h`), and undamaged units of the same type can reuse recent physics outcomes (`EnableSharedPhysicsCaching`).
- **Level 3 – Sleeping**
  - Static buildings, ground radar installations, stationary kinematic vehicles, and settled distant wreckage/debris.
  - Rigidbodies sleep while weapon turrets and radars stay active.
- **Fallen Pilots**
  - Replaces the 5s AI capture/rescue poll with a configurable 60s check (picking the closest friendly or enemy unit), keeps player rescues responsive within 100m, disables collisions with rescuing friendlies, and despawns unrescued pilots after 300s.
- **Vehicle Spawn Pre-Calculation Caching**
  - Caches initial `GroundVehicleFields` (mass, inertia tensor, suspension/speed parameters) per vehicle type on first spawn and reuses them on subsequent spawns.
- **Multiplayer Support (Host, Dedicated Server, Client)**
  - **Host & Dedicated Server**: Full support—all simulation levels, AI/ground/sea optimizations, and fallen-pilot rules run server-side (`Unit.LocalSim`), automatically keeping `Level 0` around all connected human players.
  - **Client**: Safe to install—only runs on client-owned local aircraft (always `Level 0`) and client-side debris sleeping, never interfering with server authority or Mirage network sync.
- **Diagnostics & Benchmarking**
  - On-screen HUD overlay (`F9` default; configurable) and CSV + summary telemetry exported to `BepInEx/telemetry/`.

## Configuration (`BepInEx/config/com.nuclearoption.adaptivesim.cfg`)

Settings are grouped by simulation level so every feature can be tuned or toggled independently:

- **`[0. General]`**: `EnableAdaptiveSimulation` (set `false` for pure vanilla baseline), `DebugLogging`, `MatchStartGracePeriodSec` (`15s`).
- **`[1. Level 0 - Full]`**: `PlayerViewDistance` (`8000m`), `CombatWakeCooldownSec` (`10s`), `ShockwaveWakeMultiplier` (`1.5x`).
- **`[2. Level 1 - Reduced]`**: `EnableSimpleAircraftPhysicsLod`, `EnableAIUpdateReduction`, `AircraftSimulationDistance` (`12000m`), `ReducedSimulationUpdateRate` (`2`), `DamagedUnitUpdateDivisor` (`2`).
- **`[3. Level 2 - Minimal]`**: `EnableSpeedScaledGroundSeaUpdates`, `GroundVehicleSimulationDistance` (`8000m`), `ShipSimulationDistance` (`12000m`), `MinMovingUpdateDivisor` (`2`), `MaxMovingUpdateDivisor` (`8`), `EnableSharedPhysicsCaching`.
- **`[4. Level 3 - Sleeping]`**: `EnableAutomaticRigidbodySleeping`, `DebrisSimulationDistance` (`4000m`), `StationarySpeedThresholdKmh` (`0.5 km/h`).
- **`[5. Fallen Pilots]`**: `EnableFallenPilotOptimization`, `FallenPilotDespawnSec` (`300s`), `FallenPilotCheckIntervalSec` (`60s`), `DisableFriendlyRescueCollision`.
- **`[6. Diagnostics]`**: `PerformanceStatistics`, `ProfileGameMethods`, `SampleRigidbodies`, `AutoRecordInMission`, `ToggleOverlayKey`, `ToggleBenchmarkKey`.

## Building from Source

Requires **.NET SDK** (targeting `net472`), **BepInEx 5**, and a local installation of **Nuclear Option**:

```bash
dotnet build NuclearOption-AdaptiveSim.csproj -c Release
```

The project references Nuclear Option's `Managed` and `BepInEx/core` assemblies and copies the compiled `NuclearOption.AdaptiveSim.dll` to `BepInEx/plugins/NuclearOption-AdaptiveSim/`.

## License

This project is licensed under the [MIT License](LICENSE).
