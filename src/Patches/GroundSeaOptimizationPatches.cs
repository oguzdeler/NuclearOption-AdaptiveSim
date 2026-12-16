using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class GroundSeaOptimizationPatches
    {
        private static AdaptiveSimManager _manager;
        private static AdaptiveSimConfig _config;

        public static void ClearCache()
        {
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
                        prefix: new HarmonyMethod(typeof(GroundSeaOptimizationPatches), nameof(GroundVehicleApplyPrefix))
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

                log.LogInfo("[GroundSeaOptimizationPatches] Ground/Sea speed-scaled and sleeping hooks applied.");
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
            return _manager.ShouldRunThisPhysicsTick(__instance, divisor);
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
