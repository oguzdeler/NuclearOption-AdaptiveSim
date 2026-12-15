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
        private static readonly AccessTools.FieldRef<Pilot, Aircraft> PilotAircraftRef =
            AccessTools.FieldRefAccess<Pilot, Aircraft>("aircraft");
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
                var pilotMethod = typeof(Pilot).GetMethod("Pilot_OnAeroInputsApplied", any);
                if (pilotMethod != null)
                {
                    harmony.Patch(pilotMethod, prefix: new HarmonyMethod(typeof(AiOptimizationPatches), nameof(PilotAeroInputsPrefix)));
                }
                else
                {
                    log.LogWarning("[AiOptimizationPatches] Could not find Pilot.Pilot_OnAeroInputsApplied.");
                }

                var turretMethod = typeof(Turret).GetMethod("FixedUpdate", any);
                if (turretMethod != null)
                {
                    harmony.Patch(turretMethod, prefix: new HarmonyMethod(typeof(AiOptimizationPatches), nameof(TurretFixedUpdatePrefix)));
                }
                else
                {
                    log.LogWarning("[AiOptimizationPatches] Could not find Turret.FixedUpdate.");
                }

                log.LogInfo("[AiOptimizationPatches] AI & Turret tick-slicing hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[AiOptimizationPatches] Failed to apply patches: {ex}");
            }
        }

        private static bool PilotAeroInputsPrefix(Pilot __instance, ref PartResult __result)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableAiUpdateReduction.Value) return true;

            var ac = PilotAircraftRef(__instance);
            if (ac == null || ac.Player != null || !ac.LocalSim) return true;

            var level = _manager.GetLevel(ac);
            if (level == SimLevel.Full) return true;

            int divisor = _manager.GetUpdateDivisor(ac);

            if (_manager.ShouldRunThisPhysicsTick(ac, divisor))
            {
                return true;
            }

            __result = PartResult.None;
            return false;
        }

        private static bool TurretFixedUpdatePrefix(Turret __instance)
        {
            if (_manager == null || _config == null) return true;
            if (!_config.EnableAdaptiveSimulation.Value || !_config.EnableAiUpdateReduction.Value) return true;

            if (TurretManualRef(__instance)) return true;

            var target = TurretTargetRef(__instance);
            if (target is Missile) return true; // Never throttle anti-missile defense turrets

            var attachedUnit = TurretAttachedUnitRef(__instance);
            if (attachedUnit == null || !attachedUnit.LocalSim) return true;

            var level = _manager.GetLevel(attachedUnit);
            if (level == SimLevel.Full) return true;

            // Static/stationary units in L3 keep weapon systems active at Reduced rate
            int divisor = level == SimLevel.Sleeping
                ? _config.ReducedSimulationUpdateRate.Value
                : _manager.GetUpdateDivisor(attachedUnit);

            return _manager.ShouldRunThisPhysicsTick(attachedUnit, divisor);
        }
    }
}
