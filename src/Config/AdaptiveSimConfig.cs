using BepInEx.Configuration;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Config
{
    public sealed class AdaptiveSimConfig
    {
        // General
        public ConfigEntry<bool> EnableAdaptiveSimulation { get; }
        public ConfigEntry<bool> DebugLogging { get; }

        // Distances (meters)
        public ConfigEntry<float> AircraftSimulationDistance { get; }
        public ConfigEntry<float> MissileSimulationDistance { get; }
        public ConfigEntry<float> GroundVehicleSimulationDistance { get; }
        public ConfigEntry<float> DebrisSimulationDistance { get; }

        // Update Rates (Hz or tick divisors; 1 = every tick)
        public ConfigEntry<int> FullSimulationUpdateRate { get; }
        public ConfigEntry<int> ReducedSimulationUpdateRate { get; }
        public ConfigEntry<int> MinimalSimulationUpdateRate { get; }

        // Feature Toggles (independently configurable)
        public ConfigEntry<bool> EnableAiUpdateReduction { get; }
        public ConfigEntry<bool> EnableProjectileSimplification { get; }
        public ConfigEntry<bool> EnableAutomaticRigidbodySleeping { get; }
        public ConfigEntry<bool> EnableSimpleAircraftPhysicsLod { get; }

        // Diagnostics & Benchmarking
        public ConfigEntry<bool> PerformanceStatistics { get; }
        public ConfigEntry<bool> ProfileGameMethods { get; }
        public ConfigEntry<bool> SampleRigidbodies { get; }
        public ConfigEntry<bool> AutoRecordInMission { get; }
        public ConfigEntry<KeyCode> ToggleOverlayKey { get; }
        public ConfigEntry<KeyCode> ToggleBenchmarkKey { get; }

        public AdaptiveSimConfig(ConfigFile config)
        {
            EnableAdaptiveSimulation = config.Bind(
                "1. General",
                "EnableAdaptiveSimulation",
                false,
                "Master switch for Adaptive Simulation optimizations. Keep false to capture a pure vanilla baseline."
            );

            DebugLogging = config.Bind(
                "1. General",
                "DebugLogging",
                false,
                "Enable verbose debug logging for state transitions and compatibility checks."
            );

            AircraftSimulationDistance = config.Bind(
                "2. Distances",
                "AircraftSimulationDistance",
                12000f,
                new ConfigDescription("Distance (m) beyond which non-combat aircraft may enter Reduced Simulation.", new AcceptableValueRange<float>(3000f, 50000f))
            );

            MissileSimulationDistance = config.Bind(
                "2. Distances",
                "MissileSimulationDistance",
                15000f,
                new ConfigDescription("Distance (m) beyond which mid-course missiles may use reduced-rate guidance.", new AcceptableValueRange<float>(3000f, 60000f))
            );

            GroundVehicleSimulationDistance = config.Bind(
                "2. Distances",
                "GroundVehicleSimulationDistance",
                8000f,
                new ConfigDescription("Distance (m) beyond which non-combat ground vehicles/turrets may enter Reduced Simulation.", new AcceptableValueRange<float>(2000f, 30000f))
            );

            DebrisSimulationDistance = config.Bind(
                "2. Distances",
                "DebrisSimulationDistance",
                4000f,
                new ConfigDescription("Distance (m) beyond which debris/wreckage may enter Minimal/Sleeping Simulation.", new AcceptableValueRange<float>(500f, 20000f))
            );

            FullSimulationUpdateRate = config.Bind(
                "3. Update Divisors",
                "FullSimulationUpdateRate",
                1,
                new ConfigDescription("FixedUpdate tick divisor for Level 0 (Full). 1 = every physics tick.", new AcceptableValueRange<int>(1, 4))
            );

            ReducedSimulationUpdateRate = config.Bind(
                "3. Update Divisors",
                "ReducedSimulationUpdateRate",
                2,
                new ConfigDescription("FixedUpdate tick divisor for Level 1 (Reduced). 2 = every 2nd physics tick.", new AcceptableValueRange<int>(1, 8))
            );

            MinimalSimulationUpdateRate = config.Bind(
                "3. Update Divisors",
                "MinimalSimulationUpdateRate",
                4,
                new ConfigDescription("FixedUpdate tick divisor for Level 2 (Minimal). 4 = every 4th physics tick.", new AcceptableValueRange<int>(2, 16))
            );

            EnableAiUpdateReduction = config.Bind(
                "4. Optimizations",
                "EnableAIUpdateReduction",
                false,
                "Reduce Pilot_OnAeroInputsApplied and Turret FixedUpdate frequency for distant non-combat units."
            );

            EnableProjectileSimplification = config.Bind(
                "4. Optimizations",
                "EnableProjectileSimplification",
                false,
                "Reduce mid-course update frequency for distant missiles with scaled swept collision checks."
            );

            EnableAutomaticRigidbodySleeping = config.Bind(
                "4. Optimizations",
                "EnableAutomaticRigidbodySleeping",
                false,
                "Put distant settled debris/wreckage Rigidbodies to sleep early."
            );

            EnableSimpleAircraftPhysicsLod = config.Bind(
                "4. Optimizations",
                "EnableSimpleAircraftPhysicsLod",
                false,
                "Use Aircraft.SetSimplePhysics() for distant non-combat low-G AI aircraft."
            );

            PerformanceStatistics = config.Bind(
                "5. Diagnostics",
                "PerformanceStatistics",
                true,
                "Show the on-screen performance diagnostics overlay (toggleable in-game)."
            );

            ProfileGameMethods = config.Bind(
                "5. Diagnostics",
                "ProfileGameMethods",
                true,
                "Instrument key game FixedUpdate/JobManager methods to measure exact CPU time per method."
            );

            SampleRigidbodies = config.Bind(
                "5. Diagnostics",
                "SampleRigidbodies",
                true,
                "Periodically count total and sleeping Rigidbodies every 2 seconds."
            );

            AutoRecordInMission = config.Bind(
                "5. Diagnostics",
                "AutoRecordInMission",
                true,
                "Automatically record benchmark CSV and summary files whenever a mission is active."
            );

            ToggleOverlayKey = config.Bind(
                "5. Diagnostics",
                "ToggleOverlayKey",
                KeyCode.F9,
                "Hotkey to toggle the on-screen diagnostics overlay."
            );

            ToggleBenchmarkKey = config.Bind(
                "5. Diagnostics",
                "ToggleBenchmarkKey",
                KeyCode.F10,
                "Hotkey to manually start/stop a benchmark recording session."
            );
        }
    }
}
