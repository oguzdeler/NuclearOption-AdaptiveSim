using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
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
        private readonly SpatialGrid _cameraGrid = new SpatialGrid(2500f);

        private readonly Dictionary<int, TrackedUnitState> _tracked = new Dictionary<int, TrackedUnitState>(1024);
        private readonly List<int> _staleKeys = new List<int>(128);
        private readonly HashSet<int> _missileTargets = new HashSet<int>();
        private readonly HashSet<int> _weaponRangeHotUnits = new HashSet<int>();
        private struct ArmedEntry
        {
            public int InstanceId;
            public int HqId;
            public Vector3 Pos;
            public float MaxRange;
        }

        private readonly List<ArmedEntry> _armedGroundSea = new List<ArmedEntry>(256);
        private readonly Dictionary<int, float> _defMaxWeaponRange = new Dictionary<int, float>(128);

        private float _evalTimer;
        private int _evalTickCount;
        private const float EvalIntervalSec = 0.25f;
        private const float MinDwellInL0Sec = 3.0f;
        private const float LocalCombatHotspotRadius = 2500f;
        private const int MaxAircraftPhysicsLodTransitionsPerTick = 2;

        private static readonly FieldInfo WreckDebrisRbField =
            typeof(Wreckage).GetField("debrisRB", BindingFlags.NonPublic | BindingFlags.Instance);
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
            _cameraGrid.Clear();
            _combatGrid.Clear();
            _missileTargets.Clear();
            if (runWeaponRangeCheck)
            {
                _weaponRangeHotUnits.Clear();
                _armedGroundSea.Clear();
            }

            // Freecam is only used for Aircraft awareness, NOT for ground/sea viewer checks
            if (SceneSingleton<CameraStateManager>.i != null)
            {
                _cameraGrid.AddHotspot(SceneSingleton<CameraStateManager>.i.transform.position);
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
                        _armedGroundSea.Add(new ArmedEntry
                        {
                            InstanceId = u.GetInstanceID(),
                            HqId = u.NetworkHQ.GetInstanceID(),
                            Pos = u.transform.position,
                            MaxRange = r
                        });
                    }
                }
            }

            // Case 1: Opposing ground/sea units carrying long-range weapons (cached every 1.0s)
            if (runWeaponRangeCheck)
            {
                for (int i = 0; i < _armedGroundSea.Count; i++)
                {
                    var a = _armedGroundSea[i];
                    for (int j = i + 1; j < _armedGroundSea.Count; j++)
                    {
                        var b = _armedGroundSea[j];
                        if (a.HqId == b.HqId) continue;
                        float maxR = a.MaxRange > b.MaxRange ? a.MaxRange : b.MaxRange;
                        if ((a.Pos - b.Pos).sqrMagnitude <= maxR * maxR)
                        {
                            _weaponRangeHotUnits.Add(a.InstanceId);
                            _weaponRangeHotUnits.Add(b.InstanceId);
                        }
                    }
                }
            }

            float now = Time.unscaledTime;
            bool inMatchStartGrace = Time.timeSinceLevelLoad < _config.MatchStartGracePeriodSec.Value;
            float acDist = _config.AircraftSimulationDistance.Value;
            float gvDist = _config.GroundVehicleSimulationDistance.Value;
            float shipDist = _config.ShipSimulationDistance.Value;
            float debrisDist = _config.DebrisSimulationDistance.Value;

            int l0 = 0, l1 = 0, l2 = 0, l3 = 0;
            int acPhysLodBudget = MaxAircraftPhysicsLodTransitionsPerTick;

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
                    : ComputeDesiredLevel(u, state, now, acDist, gvDist, shipDist, debrisDist);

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

        private SimLevel ComputeDesiredLevel(Unit u, TrackedUnitState state, float now, float acDist, float gvDist, float shipDist, float debrisDist)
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

            // Air units: kept updated regularly (L0 near player/camera/combat, L1 when distant & non-combat)
            if (u is Aircraft ac)
            {
                if (inDangerOrCombat) return SimLevel.Full;
                if (ac.Player != null || GameManager.IsLocalAircraft(ac)) return SimLevel.Full;
                if (ac.gForce >= 2f || ac.radarAlt < 120f) return SimLevel.Full;
                if (_playerGrid.IsNearAnyHotspot(pos, acDist * hysteresis)) return SimLevel.Full;
                if (_cameraGrid.IsNearAnyHotspot(pos, acDist * hysteresis)) return SimLevel.Full;
                if (_combatGrid.IsNearAnyHotspot(pos, LocalCombatHotspotRadius * hysteresis)) return SimLevel.Full;
                return SimLevel.Reduced;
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
            Patches.GroundSeaOptimizationPatches.ClearCache();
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
