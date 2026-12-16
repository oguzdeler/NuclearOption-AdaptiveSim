using BepInEx.Configuration;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Config
{
    public sealed class AdaptiveSimConfig
    {
        // 0. General
        public ConfigEntry<bool> EnableAdaptiveSimulation { get; }
        public ConfigEntry<bool> DebugLogging { get; }
        public ConfigEntry<float> MatchStartGracePeriodSec { get; }

        // 1. Level 0 - Full Simulation
        public ConfigEntry<float> PlayerViewDistance { get; }
        public ConfigEntry<float> CombatWakeCooldownSec { get; }
        public ConfigEntry<float> ShockwaveWakeMultiplier { get; }

        // 2. Level 1 - Reduced Simulation
        public ConfigEntry<bool> EnableSimpleAircraftPhysicsLod { get; }
        public ConfigEntry<bool> EnableAiUpdateReduction { get; }
        public ConfigEntry<float> AircraftSimulationDistance { get; }
        public ConfigEntry<int> ReducedSimulationUpdateRate { get; }
        public ConfigEntry<int> DamagedUnitUpdateDivisor { get; }

        // 3. Level 2 - Minimal Simulation (Speed-scaled Ground/Sea & Shared Physics)
        public ConfigEntry<bool> EnableSpeedScaledGroundSeaUpdates { get; }
        public ConfigEntry<float> GroundVehicleSimulationDistance { get; }
        public ConfigEntry<float> ShipSimulationDistance { get; }
        public ConfigEntry<int> MinMovingUpdateDivisor { get; }
        public ConfigEntry<int> MaxMovingUpdateDivisor { get; }
        public ConfigEntry<bool> EnableSharedPhysicsCaching { get; }

        // 4. Level 3 - Sleeping (Static, Stationary & Wreckage/Debris)
        public ConfigEntry<bool> EnableAutomaticRigidbodySleeping { get; }
        public ConfigEntry<float> DebrisSimulationDistance { get; }
        public ConfigEntry<float> StationarySpeedThresholdKmh { get; }

        // 5. Fallen Pilots
        public ConfigEntry<bool> EnableFallenPilotOptimization { get; }
        public ConfigEntry<float> FallenPilotDespawnSec { get; }
        public ConfigEntry<float> FallenPilotCheckIntervalSec { get; }
        public ConfigEntry<float> PlayerRescueDistance { get; }
        public ConfigEntry<bool> DisableFriendlyRescueCollision { get; }

        // 6. Diagnostics & Benchmarking
        public ConfigEntry<bool> PerformanceStatistics { get; }
        public ConfigEntry<bool> EnableBenchmarkRecording { get; }
        public ConfigEntry<bool> ProfileGameMethods { get; }
        public ConfigEntry<bool> SampleRigidbodies { get; }
        public ConfigEntry<bool> AutoRecordInMission { get; }
        public ConfigEntry<KeyCode> ToggleOverlayKey { get; }
        public ConfigEntry<KeyCode> ToggleBenchmarkKey { get; }

        public AdaptiveSimConfig(ConfigFile config)
        {
            // 0. General
            EnableAdaptiveSimulation = config.Bind(
                "0. General",
                "EnableAdaptiveSimulation",
                true,
                "Master switch for Adaptive Simulation optimizations. Keep false to capture a pure vanilla baseline."
            );

            DebugLogging = config.Bind(
                "0. General",
                "DebugLogging",
                false,
                "Enable verbose debug logging for state transitions and compatibility checks."
            );

            MatchStartGracePeriodSec = config.Bind(
                "0. General",
                "MatchStartGracePeriodSec",
                15f,
                new ConfigDescription("Seconds at mission start where all units remain in Level 0 (Full) for clean spawning and settling.", new AcceptableValueRange<float>(0f, 120f))
            );

            // 1. Level 0 - Full Simulation
            PlayerViewDistance = config.Bind(
                "1. Level 0 - Full",
                "PlayerViewDistance",
                8000f,
                new ConfigDescription("Base distance (m) around the spawned player aircraft (freecam excluded) for ground/sea Full Simulation.", new AcceptableValueRange<float>(1000f, 50000f))
            );

            CombatWakeCooldownSec = config.Bind(
                "1. Level 0 - Full",
                "CombatWakeCooldownSec",
                10f,
                new ConfigDescription("Seconds a unit remains in Level 0 (Full) after taking damage, being targeted, or experiencing a blast.", new AcceptableValueRange<float>(1f, 60f))
            );

            ShockwaveWakeMultiplier = config.Bind(
                "1. Level 0 - Full",
                "ShockwaveWakeMultiplier",
                1.5f,
                new ConfigDescription("Multiplier on explosion blastRadius used to wake nearby units to Level 0 (Full).", new AcceptableValueRange<float>(1.0f, 5.0f))
            );

            // 2. Level 1 - Reduced Simulation
            EnableSimpleAircraftPhysicsLod = config.Bind(
                "2. Level 1 - Reduced",
                "EnableSimpleAircraftPhysicsLod",
                false,
                "Deprecated/unused: active aircraft physics are never modified so flight controls remain untouched."
            );

            EnableAiUpdateReduction = config.Bind(
                "2. Level 1 - Reduced",
                "EnableAIUpdateReduction",
                true,
                "Reduce Turret FixedUpdate frequency for distant non-combat ground/sea/static units."
            );

            AircraftSimulationDistance = config.Bind(
                "2. Level 1 - Reduced",
                "AircraftSimulationDistance",
                12000f,
                new ConfigDescription("Distance (m) beyond which non-combat aircraft enter Level 1 (Reduced). Air units are kept updated regularly.", new AcceptableValueRange<float>(2000f, 60000f))
            );

            ReducedSimulationUpdateRate = config.Bind(
                "2. Level 1 - Reduced",
                "ReducedSimulationUpdateRate",
                2,
                new ConfigDescription("FixedUpdate tick divisor for Level 1 (Reduced). 2 = every 2nd physics tick.", new AcceptableValueRange<int>(1, 16))
            );

            DamagedUnitUpdateDivisor = config.Bind(
                "2. Level 1 - Reduced",
                "DamagedUnitUpdateDivisor",
                2,
                new ConfigDescription("FixedUpdate tick divisor for damaged units in Level 1 (exempt from shared caching so they can blow up/sink).", new AcceptableValueRange<int>(1, 8))
            );

            // 3. Level 2 - Minimal Simulation
            EnableSpeedScaledGroundSeaUpdates = config.Bind(
                "3. Level 2 - Minimal",
                "EnableSpeedScaledGroundSeaUpdates",
                true,
                "Scale distant non-combat GroundVehicle and Ship physics update rates based on speed (km/h)."
            );

            GroundVehicleSimulationDistance = config.Bind(
                "3. Level 2 - Minimal",
                "GroundVehicleSimulationDistance",
                8000f,
                new ConfigDescription("Distance (m) beyond which non-combat ground vehicles enter Level 2/3 (expanded dynamically by opposing max weapon range).", new AcceptableValueRange<float>(1000f, 50000f))
            );

            ShipSimulationDistance = config.Bind(
                "3. Level 2 - Minimal",
                "ShipSimulationDistance",
                12000f,
                new ConfigDescription("Distance (m) beyond which non-combat ships enter Level 2/3 (expanded dynamically by opposing max weapon range).", new AcceptableValueRange<float>(1000f, 60000f))
            );

            MinMovingUpdateDivisor = config.Bind(
                "3. Level 2 - Minimal",
                "MinMovingUpdateDivisor",
                2,
                new ConfigDescription("Minimum tick divisor for fast-moving (>45 km/h) distant ground/sea units in Level 2.", new AcceptableValueRange<int>(1, 16))
            );

            MaxMovingUpdateDivisor = config.Bind(
                "3. Level 2 - Minimal",
                "MaxMovingUpdateDivisor",
                8,
                new ConfigDescription("Maximum tick divisor for slow-moving (<15 km/h) distant ground/sea units in Level 2.", new AcceptableValueRange<int>(2, 32))
            );

            EnableSharedPhysicsCaching = config.Bind(
                "3. Level 2 - Minimal",
                "EnableSharedPhysicsCaching",
                false,
                "Deprecated/unused: each vehicle always runs its own terrain/physics calculations at its speed-scaled tick rate."
            );

            // 4. Level 3 - Sleeping
            EnableAutomaticRigidbodySleeping = config.Bind(
                "4. Level 3 - Sleeping",
                "EnableAutomaticRigidbodySleeping",
                true,
                "Sleep static units (keeping weapons/radars active), stationary non-combat ground units, wreckage, and debris in Level 3."
            );

            DebrisSimulationDistance = config.Bind(
                "4. Level 3 - Sleeping",
                "DebrisSimulationDistance",
                4000f,
                new ConfigDescription("Distance (m) beyond which debris/wreckage Rigidbodies are put to sleep.", new AcceptableValueRange<float>(500f, 30000f))
            );

            StationarySpeedThresholdKmh = config.Bind(
                "4. Level 3 - Sleeping",
                "StationarySpeedThresholdKmh",
                0.5f,
                new ConfigDescription("Speed threshold (km/h) below which distant non-combat units are treated as stationary for Level 3 sleeping.", new AcceptableValueRange<float>(0.05f, 5.0f))
            );

            // 5. Fallen Pilots
            EnableFallenPilotOptimization = config.Bind(
                "5. Fallen Pilots",
                "EnableFallenPilotOptimization",
                true,
                "Optimize fallen pilot checks (60s interval, closest rescue/capture, 300s despawn, no friendly rescue collision)."
            );

            FallenPilotDespawnSec = config.Bind(
                "5. Fallen Pilots",
                "FallenPilotDespawnSec",
                300f,
                new ConfigDescription("Seconds after spawning before an unrescued fallen pilot disappears.", new AcceptableValueRange<float>(30f, 1800f))
            );

            FallenPilotCheckIntervalSec = config.Bind(
                "5. Fallen Pilots",
                "FallenPilotCheckIntervalSec",
                60f,
                new ConfigDescription("Interval (seconds) between AI fallen pilot capture/rescue checks (vanilla is 5s).", new AcceptableValueRange<float>(5f, 180f))
            );

            PlayerRescueDistance = config.Bind(
                "5. Fallen Pilots",
                "PlayerRescueDistance",
                100f,
                new ConfigDescription("Distance (m) within which a player in a rescue-capable vehicle immediately rescues a fallen pilot.", new AcceptableValueRange<float>(25f, 500f))
            );

            DisableFriendlyRescueCollision = config.Bind(
                "5. Fallen Pilots",
                "DisableFriendlyRescueCollision",
                true,
                "Prevent physics collisions between fallen pilots and rescuing friendly units."
            );

            // 6. Diagnostics & Benchmarking
            PerformanceStatistics = config.Bind(
                "6. Diagnostics",
                "PerformanceStatistics",
                false,
                "Show the on-screen performance diagnostics overlay on startup (toggleable in-game)."
            );

            EnableBenchmarkRecording = config.Bind(
                "6. Diagnostics",
                "EnableBenchmarkRecording",
                false,
                "Opt-in: allow writing benchmark CSV/summary files to BepInEx/telemetry/ via ToggleBenchmarkKey (F10) or AutoRecordInMission."
            );

            ProfileGameMethods = config.Bind(
                "6. Diagnostics",
                "ProfileGameMethods",
                false,
                "Opt-in: instrument key game FixedUpdate/JobManager methods to measure exact CPU time per method (adds profiling overhead)."
            );

            SampleRigidbodies = config.Bind(
                "6. Diagnostics",
                "SampleRigidbodies",
                false,
                "Opt-in: periodically count total and sleeping Rigidbodies every 2 seconds when the diagnostics overlay or recording is active."
            );

            AutoRecordInMission = config.Bind(
                "6. Diagnostics",
                "AutoRecordInMission",
                false,
                "Automatically record benchmark CSV and summary files whenever a mission is active (requires EnableBenchmarkRecording)."
            );

            ToggleOverlayKey = config.Bind(
                "6. Diagnostics",
                "ToggleOverlayKey",
                KeyCode.F9,
                "Hotkey to toggle the on-screen diagnostics overlay."
            );

            ToggleBenchmarkKey = config.Bind(
                "6. Diagnostics",
                "ToggleBenchmarkKey",
                KeyCode.F10,
                "Hotkey to manually start/stop a benchmark recording session."
            );
        }
    }
}
