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
        private readonly SpatialGrid _playerGrid = new SpatialGrid(2500f);
        private readonly SpatialGrid _combatGrid = new SpatialGrid(2000f);

        private readonly Dictionary<int, TrackedUnitState> _tracked = new Dictionary<int, TrackedUnitState>(1024);
        private readonly List<int> _staleKeys = new List<int>(128);
        private readonly HashSet<int> _missileTargets = new HashSet<int>();

        private float _evalTimer;
        private const float EvalIntervalSec = 0.25f;
        private const float CombatWakeCooldownSec = 10f;
        private const float MinDwellInL0Sec = 3.0f;
        private const float LocalCombatHotspotRadius = 2500f;
        private const int MaxAircraftPhysicsLodTransitionsPerTick = 2;

        private static readonly System.Reflection.FieldInfo WreckDebrisRbField =
            typeof(Wreckage).GetField("debrisRB", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.FieldInfo DebrisListField =
            typeof(DebrisManager).GetField("debrisObjects", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        private static readonly HarmonyLib.AccessTools.FieldRef<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>> GvJobFieldsRef =
            HarmonyLib.AccessTools.FieldRefAccess<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>>("JobFields");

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

        public void WakeSleepingUnit(Unit unit)
        {
            if (unit == null) return;
            if (_tracked.TryGetValue(unit.GetInstanceID(), out var state) && state.Level == SimLevel.Sleeping)
            {
                TransitionUnit(state, SimLevel.Reduced);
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
            _playerGrid.Clear();
            _combatGrid.Clear();
            _missileTargets.Clear();

            // 1. Player/Camera grid uses full configured distances; Combat grid uses tight 2.5km radius
            if (SceneSingleton<CameraStateManager>.i != null)
            {
                _playerGrid.AddHotspot(SceneSingleton<CameraStateManager>.i.transform.position);
            }

            var allUnits = UnitRegistry.allUnits;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u == null || u.disabled) continue;

                if (u is Aircraft ac && ac.Player != null)
                {
                    _playerGrid.AddHotspot(ac.transform.position);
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
            float debrisDist = _config.DebrisSimulationDistance.Value;

            int l0 = 0, l1 = 0, l2 = 0, l3 = 0;
            int acPhysLodBudget = MaxAircraftPhysicsLodTransitionsPerTick;

            // 2. Evaluate each unit against player & combat grids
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
                SimLevel desired = ComputeDesiredLevel(u, state, now, acDist, gvDist, mslDist, debrisDist);
                if (desired != state.Level)
                {
                    bool demoting = desired > state.Level;
                    if (demoting && (now - state.LastTransitionTime) < MinDwellInL0Sec)
                    {
                        desired = state.Level;
                    }
                    else if (u is Aircraft && _config.EnableSimpleAircraftPhysicsLod.Value)
                    {
                        if (acPhysLodBudget > 0 || desired == SimLevel.Full)
                        {
                            if (desired != SimLevel.Full) acPhysLodBudget--;
                            TransitionUnit(state, desired);
                        }
                    }
                    else
                    {
                        TransitionUnit(state, desired);
                    }
                }

                switch (state.Level)
                {
                    case SimLevel.Full: l0++; break;
                    case SimLevel.Reduced: l1++; break;
                    case SimLevel.Minimal: l2++; break;
                    case SimLevel.Sleeping: l3++; break;
                }
            }

            // 3. Prune destroyed units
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

            if (_config.EnableAutomaticRigidbodySleeping.Value)
            {
                SleepDistantWreckageAndDebris(debrisDist);
            }
        }

        private SimLevel ComputeDesiredLevel(Unit u, TrackedUnitState state, float now, float acDist, float gvDist, float mslDist, float debrisDist)
        {
            if (!u.LocalSim) return SimLevel.Full;
            if (u.disabled)
            {
                if (_config.EnableAutomaticRigidbodySleeping.Value && u.rb != null && !u.rb.isKinematic
                    && u.rb.velocity.sqrMagnitude < 0.25f && u.rb.angularVelocity.sqrMagnitude < 0.25f)
                {
                    Vector3 dPos = u.transform.position;
                    if (!_playerGrid.IsNearAnyHotspot(dPos, debrisDist) && !_combatGrid.IsNearAnyHotspot(dPos, LocalCombatHotspotRadius))
                    {
                        return SimLevel.Sleeping;
                    }
                }
                return SimLevel.Full;
            }
            if (state.IsTargetedByMissile) return SimLevel.Full;
            if (now - state.LastCombatTime < CombatWakeCooldownSec) return SimLevel.Full;

            Vector3 pos = u.transform.position;
            float hysteresis = state.Level == SimLevel.Full ? 1.15f : 1.0f;

            if (u is Aircraft ac)
            {
                if (ac.Player != null || GameManager.IsLocalAircraft(ac)) return SimLevel.Full;
                if (ac.gForce >= 2f || ac.radarAlt < 120f) return SimLevel.Full;
                if (_playerGrid.IsNearAnyHotspot(pos, acDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;
                return SimLevel.Reduced;
            }

            if (u is Missile)
            {
                if (_playerGrid.IsNearAnyHotspot(pos, mslDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;
                return SimLevel.Reduced;
            }

            if (u is GroundVehicle gv)
            {
                if (_playerGrid.IsNearAnyHotspot(pos, gvDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;
                if (_config.EnableAutomaticRigidbodySleeping.Value && gv.rb != null && !gv.rb.isKinematic
                    && gv.rb.velocity.sqrMagnitude < 0.05f && gv.rb.angularVelocity.sqrMagnitude < 0.05f)
                {
                    ref var jobFieldsAlloc = ref GvJobFieldsRef(gv);
                    if (!jobFieldsAlloc.IsCreated || Mathf.Abs(jobFieldsAlloc.Ref().inputs.throttle) < 0.05f)
                    {
                        return SimLevel.Sleeping;
                    }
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

            if (state.Unit != null && state.Unit.rb != null && !state.Unit.rb.isKinematic)
            {
                if (newLevel == SimLevel.Sleeping && !state.Unit.rb.IsSleeping())
                {
                    state.Unit.rb.Sleep();
                }
                else if (newLevel < SimLevel.Sleeping && oldLevel == SimLevel.Sleeping && state.Unit.rb.IsSleeping())
                {
                    state.Unit.rb.WakeUp();
                }
            }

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

        private void SleepDistantWreckageAndDebris(float debrisDist)
        {
            var missionMgr = NetworkSceneSingleton<MissionManager>.i;
            if (missionMgr != null && missionMgr.listWrecks != null && WreckDebrisRbField != null)
            {
                var wrecks = missionMgr.listWrecks;
                for (int i = 0; i < wrecks.Count; i++)
                {
                    var w = wrecks[i];
                    if (w == null) continue;
                    var rb = WreckDebrisRbField.GetValue(w) as Rigidbody;
                    if (rb == null || rb.isKinematic || rb.IsSleeping()) continue;
                    if (rb.velocity.sqrMagnitude < 0.25f && rb.angularVelocity.sqrMagnitude < 0.25f)
                    {
                        Vector3 pos = w.transform.position;
                        if (!_playerGrid.IsNearAnyHotspot(pos, debrisDist) && !_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius))
                        {
                            rb.Sleep();
                        }
                    }
                }
            }

            if (DebrisListField?.GetValue(null) is List<GameObject> debrisList)
            {
                for (int i = 0; i < debrisList.Count; i++)
                {
                    var go = debrisList[i];
                    if (go == null) continue;
                    var rb = go.GetComponent<Rigidbody>();
                    if (rb == null || rb.isKinematic || rb.IsSleeping()) continue;
                    if (rb.velocity.sqrMagnitude < 0.25f && rb.angularVelocity.sqrMagnitude < 0.25f)
                    {
                        Vector3 pos = go.transform.position;
                        if (!_playerGrid.IsNearAnyHotspot(pos, debrisDist) && !_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius))
                        {
                            rb.Sleep();
                        }
                    }
                }
            }
        }
    }
}
