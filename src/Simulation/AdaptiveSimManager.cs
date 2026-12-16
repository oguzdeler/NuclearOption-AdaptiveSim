using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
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
        public float LastBlastTime;
        public float LastRepairTime;
        public float LastTransitionTime;
        public bool IsTargetedByMissile;
        public bool HasTakenDamage;
        public int SpeedDivisor;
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
        private readonly HashSet<int> _weaponRangeHotUnits = new HashSet<int>();
        private struct ArmedEntry
        {
            public int InstanceId;
            public Vector3 Pos;
            public float MaxRange;
        }

        private readonly Dictionary<int, List<ArmedEntry>> _armedByHq = new Dictionary<int, List<ArmedEntry>>(8);
        private readonly List<List<ArmedEntry>> _armedHqBuckets = new List<List<ArmedEntry>>(8);
        private readonly Dictionary<int, float> _defMaxWeaponRange = new Dictionary<int, float>(128);

        private float _evalTimer;
        private int _evalTickCount;
        private const float EvalIntervalSec = 0.25f;
        private const float MinDwellInL0Sec = 3.0f;
        private const float LocalCombatHotspotRadius = 2500f;

        private static readonly AccessTools.FieldRef<Wreckage, Rigidbody> WreckDebrisRbRef =
            AccessTools.FieldRefAccess<Wreckage, Rigidbody>("debrisRB");
        private static readonly FieldInfo DebrisListField =
            typeof(DebrisManager).GetField("debrisObjects", BindingFlags.NonPublic | BindingFlags.Static);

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

        public void NotifyCombatEvent(Unit unit, bool damaged = false)
        {
            if (unit == null) return;
            int id = unit.GetInstanceID();
            if (_tracked.TryGetValue(id, out var state))
            {
                state.LastCombatTime = Time.unscaledTime;
                if (damaged) state.HasTakenDamage = true;
                if (state.Level != SimLevel.Full)
                {
                    TransitionUnit(state, SimLevel.Full);
                }
            }
        }

        public void NotifyRepairEvent(Unit unit)
        {
            if (unit == null) return;
            int id = unit.GetInstanceID();
            if (_tracked.TryGetValue(id, out var state))
            {
                state.LastRepairTime = Time.unscaledTime;
                state.HasTakenDamage = false;
                if (state.Level != SimLevel.Full)
                {
                    TransitionUnit(state, SimLevel.Full);
                }
            }
        }

        public void NotifyBlastZone(Vector3 origin, float radius)
        {
            float rSq = radius * radius;
            float now = Time.unscaledTime;
            foreach (var kvp in _tracked)
            {
                var state = kvp.Value;
                if (state.Unit == null) continue;
                if ((state.Unit.transform.position - origin).sqrMagnitude <= rSq)
                {
                    state.LastBlastTime = now;
                    if (state.Level != SimLevel.Full)
                    {
                        TransitionUnit(state, SimLevel.Full);
                    }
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

        public TrackedUnitState GetState(Unit unit)
        {
            if (unit == null) return null;
            _tracked.TryGetValue(unit.GetInstanceID(), out var state);
            return state;
        }

        public int GetUpdateDivisor(Unit unit)
        {
            if (unit == null || !_config.EnableAdaptiveSimulation.Value) return 1;
            if (!_tracked.TryGetValue(unit.GetInstanceID(), out var state)) return 1;
            return GetUpdateDivisor(state);
        }

        public int GetUpdateDivisor(TrackedUnitState state)
        {
            if (state == null || !_config.EnableAdaptiveSimulation.Value) return 1;

            switch (state.Level)
            {
                case SimLevel.Full:
                    return 1;
                case SimLevel.Reduced:
                    return state.HasTakenDamage
                        ? _config.DamagedUnitUpdateDivisor.Value
                        : _config.ReducedSimulationUpdateRate.Value;
                case SimLevel.Minimal:
                    return state.SpeedDivisor > 1 ? state.SpeedDivisor : _config.MinMovingUpdateDivisor.Value;
                case SimLevel.Sleeping:
                    return int.MaxValue;
                default:
                    return 1;
            }
        }

        public bool ShouldRunThisPhysicsTick(Unit unit, int divisor)
        {
            if (divisor <= 1 || unit == null) return true;
            if (divisor == int.MaxValue) return false;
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

        private float GetMaxWeaponRange(Unit u)
        {
            if (u.definition == null) return 0f;
            int defId = u.definition.GetInstanceID();
            if (_defMaxWeaponRange.TryGetValue(defId, out float cached)) return cached;

            float maxR = 0f;
            if (u.weaponStations != null)
            {
                for (int i = 0; i < u.weaponStations.Count; i++)
                {
                    var ws = u.weaponStations[i];
                    if (ws?.WeaponInfo != null && ws.WeaponInfo.targetRequirements.maxRange > maxR)
                    {
                        maxR = ws.WeaponInfo.targetRequirements.maxRange;
                    }
                }
            }
            _defMaxWeaponRange[defId] = maxR;
            return maxR;
        }

        private int ComputeSpeedDivisor(float speedMps)
        {
            float kmh = speedMps * 3.6f;
            int minDiv = _config.MinMovingUpdateDivisor.Value;
            int maxDiv = _config.MaxMovingUpdateDivisor.Value;
            if (maxDiv < minDiv) maxDiv = minDiv;

            if (kmh >= 45f) return minDiv;
            if (kmh <= 15f) return maxDiv;
            float t = (kmh - 15f) / 30f;
            return Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(maxDiv, minDiv, t)), minDiv, maxDiv);
        }

        private void EvaluateAllUnits()
        {
            _evalTickCount++;
            bool runWeaponRangeCheck = (_evalTickCount & 3) == 1; // every 1.0s
            bool runDebrisSleep = (_evalTickCount & 7) == 2;      // every 2.0s

            _playerGrid.Clear();
            _combatGrid.Clear();
            _missileTargets.Clear();
            if (runWeaponRangeCheck)
            {
                _weaponRangeHotUnits.Clear();
                for (int i = 0; i < _armedHqBuckets.Count; i++)
                {
                    _armedHqBuckets[i].Clear();
                }
            }

            var allUnits = UnitRegistry.allUnits;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u == null || u.disabled) continue;

                if (u is Aircraft ac && (ac.Player != null || GameManager.IsLocalAircraft(ac)))
                {
                    _playerGrid.AddHotspot(ac.transform.position);
                }
                else if (u is Missile m)
                {
                    if (m.targetID.IsValid && UnitRegistry.TryGetUnit(m.targetID, out var mTarget) && mTarget != null)
                    {
                        _missileTargets.Add(mTarget.GetInstanceID());
                        _combatGrid.AddHotspot(mTarget.transform.position);
                    }
                }
                else if (runWeaponRangeCheck && (u is GroundVehicle || u is Ship) && u.NetworkHQ != null)
                {
                    float r = GetMaxWeaponRange(u);
                    if (r > 2000f)
                    {
                        int hqId = u.NetworkHQ.GetInstanceID();
                        if (!_armedByHq.TryGetValue(hqId, out var bucket))
                        {
                            bucket = new List<ArmedEntry>(64);
                            _armedByHq[hqId] = bucket;
                            _armedHqBuckets.Add(bucket);
                        }
                        bucket.Add(new ArmedEntry
                        {
                            InstanceId = u.GetInstanceID(),
                            Pos = u.transform.position,
                            MaxRange = r
                        });
                    }
                }
            }

            // Case 1: Opposing ground/sea units carrying long-range weapons (partitioned by HQ, cached every 1.0s)
            if (runWeaponRangeCheck && _armedHqBuckets.Count > 1)
            {
                for (int h1 = 0; h1 < _armedHqBuckets.Count; h1++)
                {
                    var listA = _armedHqBuckets[h1];
                    if (listA.Count == 0) continue;
                    for (int h2 = h1 + 1; h2 < _armedHqBuckets.Count; h2++)
                    {
                        var listB = _armedHqBuckets[h2];
                        if (listB.Count == 0) continue;
                        for (int i = 0; i < listA.Count; i++)
                        {
                            var a = listA[i];
                            bool aHot = _weaponRangeHotUnits.Contains(a.InstanceId);
                            for (int j = 0; j < listB.Count; j++)
                            {
                                var b = listB[j];
                                if (aHot && _weaponRangeHotUnits.Contains(b.InstanceId)) continue;
                                float maxR = a.MaxRange > b.MaxRange ? a.MaxRange : b.MaxRange;
                                if ((a.Pos - b.Pos).sqrMagnitude <= maxR * maxR)
                                {
                                    _weaponRangeHotUnits.Add(a.InstanceId);
                                    _weaponRangeHotUnits.Add(b.InstanceId);
                                    aHot = true;
                                }
                            }
                        }
                    }
                }
            }

            float now = Time.unscaledTime;
            bool inMatchStartGrace = Time.timeSinceLevelLoad < _config.MatchStartGracePeriodSec.Value;
            float gvDist = _config.GroundVehicleSimulationDistance.Value;
            float shipDist = _config.ShipSimulationDistance.Value;
            float debrisDist = _config.DebrisSimulationDistance.Value;

            int l0 = 0, l1 = 0, l2 = 0, l3 = 0;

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
                        LastBlastTime = -100f,
                        LastRepairTime = -100f,
                        LastTransitionTime = now,
                        SpeedDivisor = 1
                    };
                    _tracked[id] = state;
                }

                state.IsTargetedByMissile = _missileTargets.Contains(id);
                if (u is Building bld && bld.needsRepair)
                {
                    state.HasTakenDamage = true;
                }

                SimLevel desired = inMatchStartGrace
                    ? SimLevel.Full
                    : ComputeDesiredLevel(u, state, now, gvDist, shipDist, debrisDist);

                if (desired == SimLevel.Minimal)
                {
                    state.SpeedDivisor = ComputeSpeedDivisor(u.speed);
                }
                else if (desired == SimLevel.Reduced && state.HasTakenDamage)
                {
                    state.SpeedDivisor = _config.DamagedUnitUpdateDivisor.Value;
                }
                else
                {
                    state.SpeedDivisor = 1;
                }

                if (desired != state.Level)
                {
                    bool demoting = desired > state.Level;
                    if (demoting && (now - state.LastTransitionTime) < MinDwellInL0Sec)
                    {
                        desired = state.Level;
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

            // Prune destroyed units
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

            if (_config.EnableAutomaticRigidbodySleeping.Value && runDebrisSleep)
            {
                SleepDistantWreckageAndDebris(debrisDist);
            }
        }

        private SimLevel ComputeDesiredLevel(Unit u, TrackedUnitState state, float now, float gvDist, float shipDist, float debrisDist)
        {
            if (!u.LocalSim) return SimLevel.Full;

            // Missiles & projectiles always run Full Simulation
            if (u is Missile) return SimLevel.Full;

            // Wreckage / disabled units -> L3 Sleeping when settled & distant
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

            float cooldown = _config.CombatWakeCooldownSec.Value;
            bool inDangerOrCombat = state.IsTargetedByMissile
                || (now - state.LastCombatTime < cooldown)
                || (now - state.LastBlastTime < cooldown)
                || (now - state.LastRepairTime < cooldown);

            Vector3 pos = u.transform.position;
            float hysteresis = state.Level == SimLevel.Full ? 1.15f : 1.0f;

            // Air units: never touch aircraft physics or flight controls
            if (u is Aircraft)
            {
                return SimLevel.Full;
            }

            // Case 4: Damaged units not in immediate danger -> L1 Reduced (own calculations, can blow up/sink)
            if (state.HasTakenDamage && !inDangerOrCombat)
            {
                return SimLevel.Reduced;
            }

            if (inDangerOrCombat) return SimLevel.Full;

            // Static units (Buildings & ground radar installations - Case 2):
            // Never update full physics unless match start, repaired, targeted, or blast/shockwave.
            if (u is Building)
            {
                return _config.EnableAutomaticRigidbodySleeping.Value ? SimLevel.Sleeping : SimLevel.Full;
            }

            // Ground & Sea units: freecamera is NOT included in _playerGrid
            if (u is GroundVehicle gv)
            {
                if (_weaponRangeHotUnits.Contains(gv.GetInstanceID())) return SimLevel.Full;
                if (_playerGrid.IsNearAnyHotspot(pos, gvDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;

                float speedKmh = gv.speed * 3.6f;
                if (_config.EnableAutomaticRigidbodySleeping.Value && gv.rb != null && gv.rb.isKinematic && speedKmh <= _config.StationarySpeedThresholdKmh.Value)
                {
                    return SimLevel.Sleeping;
                }
                return _config.EnableSpeedScaledGroundSeaUpdates.Value ? SimLevel.Minimal : SimLevel.Reduced;
            }

            if (u is Ship ship)
            {
                if (_weaponRangeHotUnits.Contains(ship.GetInstanceID())) return SimLevel.Full;
                if (_playerGrid.IsNearAnyHotspot(pos, shipDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;

                // Case 3: Ships carrying radars when not targeted/damaged use placeholder/minimal physics
                return _config.EnableSpeedScaledGroundSeaUpdates.Value ? SimLevel.Minimal : SimLevel.Reduced;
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

            if (state.Unit != null && state.Unit.rb != null && !state.Unit.rb.isKinematic && !(state.Unit is Aircraft && !state.Unit.disabled))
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
            Patches.GroundSeaOptimizationPatches.ClearCache();
        }

        private void SleepDistantWreckageAndDebris(float debrisDist)
        {
            var missionMgr = NetworkSceneSingleton<MissionManager>.i;
            if (missionMgr != null && missionMgr.listWrecks != null)
            {
                var wrecks = missionMgr.listWrecks;
                for (int i = 0; i < wrecks.Count; i++)
                {
                    var w = wrecks[i];
                    if (w == null) continue;
                    var rb = WreckDebrisRbRef(w);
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
