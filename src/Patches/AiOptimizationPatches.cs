using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;
using NuclearOption.Jobs;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class AiOptimizationPatches
    {
        private static AdaptiveSimManager _manager;
        private static AdaptiveSimConfig _config;
        private static readonly AccessTools.FieldRef<Turret, Unit> TurretAttachedUnitRef =
            AccessTools.FieldRefAccess<Turret, Unit>("attachedUnit");
        private static readonly AccessTools.FieldRef<Turret, Unit> TurretTargetRef =
            AccessTools.FieldRefAccess<Turret, Unit>("target");
        private static readonly AccessTools.FieldRef<Turret, bool> TurretManualRef =
            AccessTools.FieldRefAccess<Turret, bool>("manual");

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, AdaptiveSimConfig config, ManualLogSource log)
        {
            _manager = manager;
            _config = config;

            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            try
            {
                var turretMethod = typeof(Turret).GetMethod("FixedUpdate", any);
                if (turretMethod != null)
                {
                    harmony.Patch(turretMethod, prefix: new HarmonyMethod(typeof(AiOptimizationPatches), nameof(TurretFixedUpdatePrefix)));
                }
                else
                {
                    log.LogWarning("[AiOptimizationPatches] Could not find Turret.FixedUpdate.");
                }

                log.LogInfo("[AiOptimizationPatches] Turret tick-slicing hook applied (aircraft pilot inputs untouched).");
            }
            catch (Exception ex)
            {
                log.LogError($"[AiOptimizationPatches] Failed to apply patches: {ex}");
            }
        }

        private static bool TurretFixedUpdatePrefix(Turret __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableAiUpdateReduction.Value) return true;

            if (TurretManualRef(__instance)) return true;

            var target = TurretTargetRef(__instance);
            if (target is Missile) return true; // Never throttle anti-missile defense turrets

            var attachedUnit = TurretAttachedUnitRef(__instance);
            if (attachedUnit == null || !attachedUnit.LocalSim || attachedUnit is Aircraft) return true;

            var state = _manager.GetState(attachedUnit);
            if (state == null || state.Level == SimLevel.Full) return true;

            // Static/stationary units in L3 keep weapon systems active at Reduced rate
            int divisor = state.Level == SimLevel.Sleeping
                ? _config.ReducedSimulationUpdateRate.Value
                : _manager.GetUpdateDivisor(state);

            return _manager.ShouldRunThisPhysicsTick(attachedUnit, divisor);
        }
    }
}
