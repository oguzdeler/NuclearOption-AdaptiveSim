using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;
using NuclearOption.Jobs;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class GroundSeaOptimizationPatches
    {
        private struct CachedVehiclePhysics
        {
            public float Timestamp;
            public float ForwardSpeedDelta;
            public float Speed;
            public float RadarAlt;
        }

        private static AdaptiveSimManager _manager;
        private static AdaptiveSimConfig _config;
        private static readonly Dictionary<int, CachedVehiclePhysics> _sharedPhysicsCache = new Dictionary<int, CachedVehiclePhysics>(64);
        private static readonly Dictionary<int, Vector3> _preVelocity = new Dictionary<int, Vector3>(64);

        public static void ClearCache()
        {
            _sharedPhysicsCache.Clear();
            _preVelocity.Clear();
        }

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, AdaptiveSimConfig config, ManualLogSource log)
        {
            _manager = manager;
            _config = config;

            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            try
            {
                var gvApply = typeof(GroundVehicle).GetMethod("ApplyJobFields", any);
                if (gvApply != null)
                {
                    harmony.Patch(
                        gvApply,
                        prefix: new HarmonyMethod(typeof(GroundSeaOptimizationPatches), nameof(GroundVehicleApplyPrefix)),
                        postfix: new HarmonyMethod(typeof(GroundSeaOptimizationPatches), nameof(GroundVehicleApplyPostfix))
                    );
                }
                else
                {
                    log.LogWarning("[GroundSeaOptimizationPatches] Could not find GroundVehicle.ApplyJobFields.");
                }

                var shipApply = typeof(Ship).GetMethod("ApplyJobResults", any);
                if (shipApply != null)
                {
                    harmony.Patch(shipApply, prefix: new HarmonyMethod(typeof(GroundSeaOptimizationPatches), nameof(ShipApplyPrefix)));
                }
                else
                {
                    log.LogWarning("[GroundSeaOptimizationPatches] Could not find Ship.ApplyJobResults.");
                }

                log.LogInfo("[GroundSeaOptimizationPatches] Ground/Sea speed-scaled, shared-physics, and sleeping hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[GroundSeaOptimizationPatches] Failed to apply patches: {ex}");
            }
        }

        private static bool GroundVehicleApplyPrefix(GroundVehicle __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value) return true;

            var state = _manager.GetState(__instance);
            if (state == null || state.Level == SimLevel.Full) return true;

            if (state.Level == SimLevel.Sleeping)
            {
                if (_config.EnableAutomaticRigidbodySleeping.Value && __instance.rb != null && !__instance.rb.isKinematic && !__instance.rb.IsSleeping())
                {
                    __instance.rb.Sleep();
                }
                return false;
            }

            int divisor = _manager.GetUpdateDivisor(__instance);
            if (!_manager.ShouldRunThisPhysicsTick(__instance, divisor))
            {
                return false;
            }

            // Case 4: Share calculated physics outcome for undamaged, non-combat units of the same UnitDefinition
            if (_config.EnableSharedPhysicsCaching.Value && !state.HasTakenDamage && state.Level == SimLevel.Minimal && __instance.definition != null)
            {
                int defId = __instance.definition.GetInstanceID();
                float now = Time.unscaledTime;
                if (_sharedPhysicsCache.TryGetValue(defId, out var cached) && (now - cached.Timestamp) < 1.0f)
                {
                    if (__instance.rb != null && !__instance.rb.isKinematic && cached.ForwardSpeedDelta != 0f)
                    {
                        __instance.rb.AddForce(__instance.transform.forward * cached.ForwardSpeedDelta, ForceMode.VelocityChange);
                    }
                    __instance.speed = cached.Speed;
                    __instance.radarAlt = cached.RadarAlt;
                    return false;
                }

                if (__instance.rb != null)
                {
                    _preVelocity[__instance.GetInstanceID()] = __instance.rb.velocity;
                }
            }

            return true;
        }

        private static void GroundVehicleApplyPostfix(GroundVehicle __instance)
        {
            if (_manager == null || _config == null) return;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableSharedPhysicsCaching.Value) return;
            if (__instance.definition == null || __instance.rb == null) return;

            int id = __instance.GetInstanceID();
            if (_preVelocity.TryGetValue(id, out var preVel))
            {
                _preVelocity.Remove(id);
                _sharedPhysicsCache[__instance.definition.GetInstanceID()] = new CachedVehiclePhysics
                {
                    Timestamp = Time.unscaledTime,
                    ForwardSpeedDelta = Vector3.Dot(__instance.rb.velocity - preVel, __instance.transform.forward),
                    Speed = __instance.speed,
                    RadarAlt = __instance.radarAlt
                };
            }
        }

        private static bool ShipApplyPrefix(Ship __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableSpeedScaledGroundSeaUpdates.Value) return true;

            var state = _manager.GetState(__instance);
            if (state == null || state.Level == SimLevel.Full) return true;

            if (state.Level == SimLevel.Sleeping) return false;

            int divisor = _manager.GetUpdateDivisor(__instance);
            return _manager.ShouldRunThisPhysicsTick(__instance, divisor);
        }
    }
}
