using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using BepInEx.Logging;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class FallenPilotPatches
    {
        private static AdaptiveSimConfig _config;
        private static FieldInfo _checkingForCaptureField;
        private static FieldInfo _slungField;
        private static FieldInfo _hitPointsField;
        private static FieldInfo _capturedField;
        private static FieldInfo _pilotColliderField;

        public static void Apply(Harmony harmony, AdaptiveSimConfig config, ManualLogSource log)
        {
            _config = config;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            _checkingForCaptureField = typeof(PilotDismounted).GetField("checkingForCapture", any);
            _slungField = typeof(PilotDismounted).GetField("slung", any);
            _hitPointsField = typeof(PilotDismounted).GetField("hitPoints", any);
            _capturedField = typeof(PilotDismounted).GetField("captured", any);
            _pilotColliderField = typeof(PilotDismounted).GetField("pilotCollider", any);

            try
            {
                var startMethod = typeof(PilotDismounted).GetMethod("Start", any);
                if (startMethod != null)
                {
                    harmony.Patch(startMethod, postfix: new HarmonyMethod(typeof(FallenPilotPatches), nameof(PilotStartPostfix)));
                }

                var checkCaptureMethod = typeof(PilotDismounted).GetMethod("CheckForCapture", any);
                if (checkCaptureMethod != null)
                {
                    harmony.Patch(checkCaptureMethod, prefix: new HarmonyMethod(typeof(FallenPilotPatches), nameof(CheckForCapturePrefix)));
                }
                else
                {
                    log.LogWarning("[FallenPilotPatches] Could not find PilotDismounted.CheckForCapture.");
                }

                var onCollisionMethod = typeof(PilotDismounted).GetMethod("OnCollisionEnter", any);
                if (onCollisionMethod != null)
                {
                    harmony.Patch(onCollisionMethod, prefix: new HarmonyMethod(typeof(FallenPilotPatches), nameof(OnCollisionEnterPrefix)));
                }

                log.LogInfo("[FallenPilotPatches] Fallen pilot 300s despawn, 60s closest-unit check, and rescue collision hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[FallenPilotPatches] Failed to apply patches: {ex}");
            }
        }

        private static void PilotStartPostfix(PilotDismounted __instance)
        {
            if (_config == null || !_config.EnableAdaptiveSimulation.Value || !_config.EnableFallenPilotOptimization.Value) return;
            if (__instance == null || !__instance.IsServer) return;

            ScheduleDespawn(__instance, _config.FallenPilotDespawnSec.Value).Forget();
        }

        private static async UniTaskVoid ScheduleDespawn(PilotDismounted pilot, float delaySec)
        {
            if (pilot == null) return;
            await UniTask.Delay(TimeSpan.FromSeconds(delaySec), ignoreTimeScale: false, cancellationToken: pilot.destroyCancellationToken).SuppressCancellationThrow();
            if (pilot == null || pilot.gameObject == null) return;
            if (_capturedField != null && (bool)_capturedField.GetValue(pilot)) return;
            UnityEngine.Object.Destroy(pilot.gameObject);
        }

        private static bool OnCollisionEnterPrefix(PilotDismounted __instance, Collision collision)
        {
            if (_config == null || !_config.EnableAdaptiveSimulation.Value || !_config.EnableFallenPilotOptimization.Value) return true;
            if (!_config.DisableFriendlyRescueCollision.Value || __instance == null || collision == null) return true;

            var otherUnit = collision.gameObject.GetComponentInParent<Unit>();
            if (otherUnit != null && otherUnit.NetworkHQ != null && otherUnit.NetworkHQ == __instance.NetworkHQ)
            {
                var pilotCol = _pilotColliderField?.GetValue(__instance) as Collider;
                if (pilotCol != null && collision.collider != null)
                {
                    Physics.IgnoreCollision(pilotCol, collision.collider, true);
                }
                return false;
            }
            return true;
        }

        private static bool CheckForCapturePrefix(PilotDismounted __instance, ref UniTask __result)
        {
            if (_config == null || !_config.EnableAdaptiveSimulation.Value || !_config.EnableFallenPilotOptimization.Value) return true;

            __result = RunOptimizedCaptureLoop(__instance);
            return false;
        }

        private static async UniTask RunOptimizedCaptureLoop(PilotDismounted pilot)
        {
            if (pilot == null) return;
            _checkingForCaptureField?.SetValue(pilot, true);

            if (pilot.Networkplayer != null)
            {
                pilot.Networkplayer.RemovePilotDismounted(pilot);
            }

            List<GridSquare> gridSquares = BattlefieldGrid.GetGridSquaresInRange(pilot.transform.GlobalPosition(), 1000f);
            UnitRegistry.TryGetUnit(pilot.parentUnit, out var parentAircraft);
            CancellationToken cancel = pilot.destroyCancellationToken;

            await UniTask.Delay(3000);
            if (cancel.IsCancellationRequested || pilot == null) return;

            if (pilot.NetworkHQ != null && pilot.NetworkHQ.AnyNearAirbase(pilot.transform.position, out _))
            {
                pilot.NetworkunitState = Unit.UnitState.Returned;
                _capturedField?.SetValue(pilot, true);
                pilot.Networkdisabled = true;
                await UniTask.Delay(2000);
                if (!cancel.IsCancellationRequested && pilot != null)
                {
                    UnityEngine.Object.Destroy(pilot.gameObject);
                }
                return;
            }

            int intervalSec = Mathf.Max(1, Mathf.RoundToInt(_config.FallenPilotCheckIntervalSec.Value));
            int aiElapsedSec = intervalSec; // run initial AI check immediately once landed
            float playerRescueDistSq = _config.PlayerRescueDistance.Value * _config.PlayerRescueDistance.Value;
            var pilotCol = _pilotColliderField?.GetValue(pilot) as Collider;

            while (pilot != null && !cancel.IsCancellationRequested)
            {
                float hp = _hitPointsField != null ? (float)_hitPointsField.GetValue(pilot) : 1f;
                if (hp <= 0f) break;

                bool slung = _slungField != null && (bool)_slungField.GetValue(pilot);
                if (!slung)
                {
                    Vector3 pilotPos = pilot.transform.position;
                    Unit closestUnit = null;

                    // Fast 1s check for human players within PlayerRescueDistance (100m default)
                    var allUnits = UnitRegistry.allUnits;
                    float bestPlayerDistSq = playerRescueDistSq;
                    for (int i = 0; i < allUnits.Count; i++)
                    {
                        if (allUnits[i] is Aircraft pAc && pAc.Player != null && !pAc.disabled && pAc.NetworkHQ != null
                            && pAc.definition.captureCapacity != 0 && pAc != parentAircraft
                            && pAc.speed <= 1f && pAc.radarAlt <= pAc.definition.spawnOffset.y + 1f)
                        {
                            float dSq = (pilotPos - pAc.transform.position).sqrMagnitude;
                            if (dSq <= bestPlayerDistSq)
                            {
                                bestPlayerDistSq = dSq;
                                closestUnit = pAc;
                            }
                        }
                    }

                    // Full AI capture/rescue scan only every FallenPilotCheckIntervalSec (60s default)
                    if (closestUnit == null && aiElapsedSec >= intervalSec)
                    {
                        aiElapsedSec = 0;
                        float closestDistSq = 500f * 500f;
                        gridSquares = BattlefieldGrid.GetGridSquaresInRange(pilot.transform.GlobalPosition(), 1000f);

                        for (int i = 0; i < gridSquares.Count; i++)
                        {
                            var units = gridSquares[i].units;
                            for (int j = 0; j < units.Count; j++)
                            {
                                Unit unit = units[j];
                                if (unit == null || unit.disabled || unit.NetworkHQ == null || unit.radarAlt > 3f || unit.definition.captureCapacity == 0 || unit == parentAircraft)
                                    continue;

                                if (unit is Aircraft ac && (ac.speed > 1f || ac.radarAlt > ac.definition.spawnOffset.y + 1f))
                                    continue;

                                float distSq = (pilotPos - unit.transform.position).sqrMagnitude;
                                if (distSq < closestDistSq)
                                {
                                    closestDistSq = distSq;
                                    closestUnit = unit;
                                }
                            }
                        }
                    }

                    if (closestUnit != null)
                    {
                        if (_config.DisableFriendlyRescueCollision.Value && closestUnit.NetworkHQ == pilot.NetworkHQ && pilotCol != null)
                        {
                            var unitCol = closestUnit.GetComponentInChildren<Collider>();
                            if (unitCol != null) Physics.IgnoreCollision(pilotCol, unitCol, true);
                        }

                        await UniTask.Delay(2000);
                        if (!cancel.IsCancellationRequested && pilot != null)
                        {
                            pilot.Capture(closestUnit);
                        }
                        break;
                    }
                }

                await UniTask.Delay(1000, ignoreTimeScale: true);
                aiElapsedSec++;
            }
        }
    }
}
