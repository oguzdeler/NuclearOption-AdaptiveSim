using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class ProjectileOptimizationPatches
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
                var serverFixedUpdate = typeof(Missile).GetMethod("ServerFixedUpdate", any);
                if (serverFixedUpdate != null)
                {
                    harmony.Patch(serverFixedUpdate, prefix: new HarmonyMethod(typeof(ProjectileOptimizationPatches), nameof(MissileServerFixedUpdatePrefix)));
                }
                else
                {
                    log.LogWarning("[ProjectileOptimizationPatches] Could not find Missile.ServerFixedUpdate.");
                }

                log.LogInfo("[ProjectileOptimizationPatches] Mid-course missile tick-slicing hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[ProjectileOptimizationPatches] Failed to apply patches: {ex}");
            }
        }

        private static bool MissileServerFixedUpdatePrefix(Missile __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableProjectileSimplification.Value) return true;

            var level = _manager.GetLevel(__instance);
            if (level == SimLevel.Full) return true;

            int divisor = level == SimLevel.Reduced
                ? _config.ReducedSimulationUpdateRate.Value
                : _config.MinimalSimulationUpdateRate.Value;

            return _manager.ShouldRunThisPhysicsTick(__instance, divisor);
        }
    }
}
