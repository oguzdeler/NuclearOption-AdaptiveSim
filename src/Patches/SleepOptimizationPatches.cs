using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class SleepOptimizationPatches
    {
        private static AdaptiveSimManager _manager;
        private static AdaptiveSimConfig _config;

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, AdaptiveSimConfig config, ManualLogSource log)
        {
            _manager = manager;
            _config = config;

            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            try
            {
                var applyJobFields = typeof(GroundVehicle).GetMethod("ApplyJobFields", any);
                if (applyJobFields != null)
                {
                    harmony.Patch(applyJobFields, prefix: new HarmonyMethod(typeof(SleepOptimizationPatches), nameof(GroundVehicleApplyJobFieldsPrefix)));
                }
                else
                {
                    log.LogWarning("[SleepOptimizationPatches] Could not find GroundVehicle.ApplyJobFields.");
                }

                log.LogInfo("[SleepOptimizationPatches] Automatic Rigidbody sleeping hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[SleepOptimizationPatches] Failed to apply patches: {ex}");
            }
        }

        private static readonly AccessTools.FieldRef<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>> JobFieldsRef =
            AccessTools.FieldRefAccess<GroundVehicle, NuclearOption.Jobs.PtrAllocation<NuclearOption.Jobs.GroundVehicleFields>>("JobFields");

        private static bool GroundVehicleApplyJobFieldsPrefix(GroundVehicle __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableAutomaticRigidbodySleeping.Value) return true;

            if (_manager.GetLevel(__instance) != SimLevel.Sleeping) return true;

            // Wake immediately if the vehicle receives throttle input
            ref var jobFieldsAlloc = ref JobFieldsRef(__instance);
            if (jobFieldsAlloc.IsCreated && Mathf.Abs(jobFieldsAlloc.Ref().inputs.throttle) > 0.05f)
            {
                _manager.WakeSleepingUnit(__instance);
                return true;
            }

            if (__instance.rb != null && !__instance.rb.isKinematic && !__instance.rb.IsSleeping())
            {
                __instance.rb.Sleep();
            }

            // Skip ApplyForce(rb) so PhysX doesn't immediately re-wake the settled Rigidbody
            return false;
        }
    }
}
