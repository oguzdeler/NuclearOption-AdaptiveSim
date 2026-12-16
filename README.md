# Nuclear Option – Adaptive Simulation Mod

> **Status: Concluded / Archived** — Profiling and code analysis showed that *Nuclear Option* (`0.34.6`) is already heavily optimized out of the box, leaving little room for safe, meaningful FPS gains from adaptive simulation.

### Findings (Summary)
- **CPU-bound, not GPU-bound:** Heavy battles are limited by Unity's main CPU thread (`~35–50+ ms/frame`), not GPU wait time.
- **Vanilla is already well-optimized:** Core simulation math (`AeroJob`, `ControlSurfaceJob`, `GroundVehicleJob`, `WaterJob`) already runs multi-threaded with Unity Burst, radar/LoS raycasts (`DetectorManager`) are already batched, terrain details run on GPU compute, and stationary ground vehicles already switch to kinematic physics automatically.
- **No single big bottleneck to cut:** Roughly half the frame goes to native Unity physics (`PhysicsFixedUpdate`) across active aircraft, missiles, and moving vehicles, while the rest is spread thinly across dozens of small `FixedUpdate`, `Update`, `LateUpdate`, and UI/rendering passes.
- **Conclusion:** Throttling distant ground/sea units or turrets only saves a few milliseconds per frame because the underlying game systems are already efficient and intertwined with combat/physics.

<details>
<summary><strong>Original Description</strong></summary>

### What It Does
- Reduces unnecessary CPU work on distant, stationary, or non-combat ground, sea, and static units while keeping combat, targeting, missiles, and all active aircraft at full fidelity.
- Optimizes fallen pilots with a 60s AI capture/rescue interval (closest unit), immediate 100m human-player rescue responsiveness, no friendly-rescue collisions, and a 300s despawn timer.
- **Multiplayer:** Runs full optimizations server-side on **Hosts** and **Dedicated Servers** (`Unit.LocalSim`), automatically protecting `Level 0` around all connected human players. Safe on **Clients** (only affects local client debris).
- Includes a toggleable diagnostics HUD (hidden by default; `F9`) and opt-in CSV/summary benchmark recording (disabled by default with no keybind; configurable in Configuration Manager).

<details>
<summary><strong>Levels (Level 0 – Level 3)</strong></summary>

- **Level 0 – Full Simulation:** All active aircraft (player and AI, keeping flight physics and controls completely untouched), missiles/projectiles, units near players, and units in active combat, targeted by missiles, repaired, or inside an explosion/shockwave blast radius. Opposing ground/sea units with long-range weapons (e.g., AGM-48) wake each other when within their longest weapon range.
- **Level 1 – Reduced Simulation:** Damaged ground/sea units outside immediate danger (still running their own physics so they can blow up or sink).
- **Level 2 – Minimal Simulation:** Distant, undamaged, non-combat ground vehicles and ships (freecamera excluded from ground/sea viewer checks). Update frequency scales with speed (`km/h`), while each unit continues running its own terrain and physics calculations.
- **Level 3 – Sleeping:** Static buildings, ground radar installations, stationary kinematic vehicles, and settled distant wreckage/debris. Rigidbodies sleep while weapon turrets and radars stay active.

</details>

<details>
<summary><strong>Configuration</strong></summary>

Settings are generated in `BepInEx/config/com.nuclearoption.adaptivesim.cfg` and grouped by simulation level so every feature can be tuned or toggled independently:

- **`[0. General]`**: `EnableAdaptiveSimulation` (set `false` for pure vanilla baseline), `DebugLogging`, `MatchStartGracePeriodSec` (`15s`).
- **`[1. Level 0 - Full]`**: `PlayerViewDistance` (`8000m`), `CombatWakeCooldownSec` (`10s`), `ShockwaveWakeMultiplier` (`1.5x`).
- **`[2. Level 1 - Reduced]`**: `EnableAIUpdateReduction`, `ReducedSimulationUpdateRate` (`2`), `DamagedUnitUpdateDivisor` (`2`).
- **`[3. Level 2 - Minimal]`**: `EnableSpeedScaledGroundSeaUpdates`, `GroundVehicleSimulationDistance` (`8000m`), `ShipSimulationDistance` (`12000m`), `MinMovingUpdateDivisor` (`2`), `MaxMovingUpdateDivisor` (`8`).
- **`[4. Level 3 - Sleeping]`**: `EnableAutomaticRigidbodySleeping`, `DebrisSimulationDistance` (`4000m`), `StationarySpeedThresholdKmh` (`0.5 km/h`).
- **`[5. Fallen Pilots]`**: `EnableFallenPilotOptimization`, `FallenPilotDespawnSec` (`300s`), `FallenPilotCheckIntervalSec` (`60s`), `PlayerRescueDistance` (`100m`), `DisableFriendlyRescueCollision`.
- **`[6. Diagnostics]`**: `PerformanceStatistics` (`false`), `EnableBenchmarkRecording` (`false`), `ProfileGameMethods` (`false`), `SampleRigidbodies` (`false`), `AutoRecordInMission` (`false`), `ToggleOverlayKey` (`F9`), `ToggleBenchmarkKey` (`None`).

</details>

<details>
<summary><strong>Benchmark Recording (Opt-In)</strong></summary>

Benchmark recording is **disabled by default** (`EnableBenchmarkRecording = false`, `ToggleBenchmarkKey = None`) so no files or folders are created on your computer unless you opt in.

1. Open **BepInEx Configuration Manager** (or edit `BepInEx/config/com.nuclearoption.adaptivesim.cfg`) under `[6. Diagnostics]`:
   - Set `EnableBenchmarkRecording = true`.
   - Bind `ToggleBenchmarkKey` (e.g., `F10`) to start/stop recording manually, or set `AutoRecordInMission = true` to record automatically during active missions.
   - Optionally enable `ProfileGameMethods = true` or `SampleRigidbodies = true` for deeper per-method/Rigidbody telemetry.
2. When a recording session is started and stopped, the mod writes two timestamped files into `BepInEx/telemetry/`:
   - `AdaptiveSim_<modded|vanilla>_<timestamp>.csv` — per-second samples of Avg FPS, 1% Low FPS, frame time (`ms`), unit/vehicle/wreck counts, and (if enabled) profiled method timings.
   - `AdaptiveSim_<modded|vanilla>_<timestamp>_summary.txt` — overall session averages, 1% lows, unit/Rigidbody stats, and active config toggles.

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
