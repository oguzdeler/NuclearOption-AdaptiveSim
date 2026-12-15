using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Diagnostics;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Simulation
{
    public sealed class TrackedUnitState
    {
        public Unit Unit;
        public SimLevel Level;
        public float LastCombatTime;
        public float LastTransitionTime;
        public bool IsTargetedByMissile;
    }

    public sealed class AdaptiveSimManager
    {
        private readonly AdaptiveSimConfig _config;
        private readonly ManualLogSource _log;
        private readonly SpatialGrid _combatGrid = new SpatialGrid(2500f);

        // Keyed by Unity instance ID for O(1) lookup without touching Unit fields
        private readonly Dictionary<int, TrackedUnitState> _tracked = new Dictionary<int, TrackedUnitState>(1024);
        private readonly List<int> _staleKeys = new List<int>(128);
        private readonly HashSet<int> _missileTargets = new HashSet<int>();

        private float _evalTimer;
        private const float EvalIntervalSec = 0.25f;
        private const float CombatWakeCooldownSec = 10f;

        // Diagnostics counters
        public int TotalTracked { get; private set; }
        public int CountL0 { get; private set; }
        public int CountL1 { get; private set; }
        public int CountL2 { get; private set; }
        public int CountL3 { get; private set; }
        public long TotalTransitions { get; private set; }
        public int PhysicsTick { get; private set; }

        public AdaptiveSimManager(AdaptiveSimConfig config, ManualLogSource log)
        {
            _config = config;
            _log = log;
        }

        public void OnFixedUpdateTick()
        {
            PhysicsTick++;
        }

        public void NotifyCombatEvent(Unit unit)
        {
            if (unit == null) return;
            int id = unit.GetInstanceID();
            if (_tracked.TryGetValue(id, out var state))
            {
                state.LastCombatTime = Time.unscaledTime;
                if (state.Level != SimLevel.Full)
                {
                    TransitionUnit(state, SimLevel.Full);
                }
            }
        }

        public SimLevel GetLevel(Unit unit)
        {
            if (unit == null || !_config.EnableAdaptiveSimulation.Value) return SimLevel.Full;
            if (_tracked.TryGetValue(unit.GetInstanceID(), out var state))
            {
                return state.Level;
            }
            return SimLevel.Full;
        }

        public bool ShouldRunThisPhysicsTick(Unit unit, int divisor)
        {
            if (divisor <= 1 || unit == null) return true;
            // Stagger across units by instance ID so load is spread evenly across ticks
            return ((PhysicsTick + (unit.GetInstanceID() & 0xFF)) % divisor) == 0;
        }

        public void Update()
        {
            if (!_config.EnableAdaptiveSimulation.Value)
            {
                if (TotalTracked > 0)
                {
                    RestoreAllToFull();
                }
                return;
            }

            _evalTimer += Time.unscaledDeltaTime;
            if (_evalTimer < EvalIntervalSec) return;
            _evalTimer = 0f;

            long t0 = Stopwatch.GetTimestamp();
            EvaluateAllUnits();
            MethodProfiler.Record(ProfiledMethod.AdaptiveSimManager_Update, Stopwatch.GetTimestamp() - t0);
        }

        private void EvaluateAllUnits()
        {
            _combatGrid.Clear();
            _missileTargets.Clear();

            // 1. Seed combat hotspots: camera, player aircraft, active missiles & their targets
            if (SceneSingleton<CameraStateManager>.i != null)
            {
                _combatGrid.AddHotspot(SceneSingleton<CameraStateManager>.i.transform.position);
            }

            var allUnits = UnitRegistry.allUnits;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u == null || u.disabled) continue;

                if (u is Aircraft ac && ac.Player != null)
                {
                    _combatGrid.AddHotspot(ac.transform.position);
                }
                else if (u is Missile m)
                {
                    _combatGrid.AddHotspot(m.transform.position);
                    if (m.targetID.IsValid && UnitRegistry.TryGetUnit(m.targetID, out var mTarget) && mTarget != null)
                    {
                        _missileTargets.Add(mTarget.GetInstanceID());
                        _combatGrid.AddHotspot(mTarget.transform.position);
                    }
                }
            }

            float now = Time.unscaledTime;
            float acDist = _config.AircraftSimulationDistance.Value;
            float gvDist = _config.GroundVehicleSimulationDistance.Value;
            float mslDist = _config.MissileSimulationDistance.Value;

            int l0 = 0, l1 = 0, l2 = 0, l3 = 0;

            // 2. Evaluate each unit against spatial hotspots & combat state
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u == null) continue;

                int id = u.GetInstanceID();
                if (!_tracked.TryGetValue(id, out var state))
                {
                    state = new TrackedUnitState
                    {
                        Unit = u,
                        Level = SimLevel.Full,
                        LastCombatTime = -100f,
                        LastTransitionTime = now
                    };
                    _tracked[id] = state;
                }

                state.IsTargetedByMissile = _missileTargets.Contains(id);
                SimLevel desired = ComputeDesiredLevel(u, state, now, acDist, gvDist, mslDist);
                if (desired != state.Level)
                {
                    TransitionUnit(state, desired);
                }

                switch (state.Level)
                {
                    case SimLevel.Full: l0++; break;
                    case SimLevel.Reduced: l1++; break;
                    case SimLevel.Minimal: l2++; break;
                    case SimLevel.Sleeping: l3++; break;
                }
            }

            // 3. Prune destroyed/disabled units from _tracked
            _staleKeys.Clear();
            foreach (var kvp in _tracked)
            {
                if (kvp.Value.Unit == null)
                {
                    _staleKeys.Add(kvp.Key);
                }
            }
            for (int i = 0; i < _staleKeys.Count; i++)
            {
                _tracked.Remove(_staleKeys[i]);
            }

            TotalTracked = _tracked.Count;
            CountL0 = l0;
            CountL1 = l1;
            CountL2 = l2;
            CountL3 = l3;
        }

        private SimLevel ComputeDesiredLevel(Unit u, TrackedUnitState state, float now, float acDist, float gvDist, float mslDist)
        {
            if (u.disabled || !u.LocalSim) return SimLevel.Full;
            if (state.IsTargetedByMissile) return SimLevel.Full;
            if (now - state.LastCombatTime < CombatWakeCooldownSec) return SimLevel.Full;

            Vector3 pos = u.transform.position;
            float hysteresis = state.Level == SimLevel.Full ? 1.15f : 1.0f;

            if (u is Aircraft ac)
            {
                if (ac.Player != null || GameManager.IsLocalAircraft(ac)) return SimLevel.Full;
                if (ac.gForce >= 2f || ac.radarAlt < 120f) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, acDist * hysteresis)) return SimLevel.Full;
                return SimLevel.Reduced;
            }

            if (u is Missile)
            {
                if (_combatGrid.IsNearAnyHotspot(pos, mslDist * hysteresis)) return SimLevel.Full;
                return SimLevel.Reduced;
            }

            if (u is GroundVehicle gv)
            {
                if (_combatGrid.IsNearAnyHotspot(pos, gvDist * hysteresis)) return SimLevel.Full;
                if (gv.rb != null && gv.rb.velocity.sqrMagnitude < 0.05f && !gv.rb.IsSleeping())
                {
                    return SimLevel.Sleeping;
                }
                return SimLevel.Reduced;
            }

            return SimLevel.Full;
        }

        private void TransitionUnit(TrackedUnitState state, SimLevel newLevel)
        {
            SimLevel oldLevel = state.Level;
            state.Level = newLevel;
            state.LastTransitionTime = Time.unscaledTime;
            TotalTransitions++;

            if (_config.DebugLogging.Value)
            {
                _log.LogInfo($"[AdaptiveSim] {state.Unit?.name} ({state.Unit?.GetType().Name}): {oldLevel} -> {newLevel}");
            }

            // Wake Rigidbody immediately on promotion to Full
            if (newLevel == SimLevel.Full && state.Unit != null && state.Unit.rb != null && state.Unit.rb.IsSleeping())
            {
                state.Unit.rb.WakeUp();
            }

            // Apply Aircraft SimplePhysics LOD if enabled
            if (_config.EnableSimpleAircraftPhysicsLod.Value && state.Unit is Aircraft ac && ac.LocalSim && !ac.disabled && ac.Player == null)
            {
                if (newLevel >= SimLevel.Reduced && !ac.simplePhysics)
                {
                    ac.SetSimplePhysics();
                }
                else if (newLevel == SimLevel.Full && ac.simplePhysics)
                {
                    ac.SetComplexPhysics();
                }
            }
        }

        private void RestoreAllToFull()
        {
            foreach (var kvp in _tracked)
            {
                var state = kvp.Value;
                if (state.Level != SimLevel.Full)
                {
                    TransitionUnit(state, SimLevel.Full);
                }
            }
            _tracked.Clear();
            TotalTracked = CountL0 = CountL1 = CountL2 = CountL3 = 0;
        }
    }
}
