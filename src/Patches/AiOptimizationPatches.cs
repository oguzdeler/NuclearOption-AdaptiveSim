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
        private static FieldInfo _pilotAircraftField;
        private static FieldInfo _turretAttachedUnitField;
        private static FieldInfo _turretTargetField;
        private static FieldInfo _turretManualField;

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, AdaptiveSimConfig config, ManualLogSource log)
        {
            _manager = manager;
            _config = config;

            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _pilotAircraftField = typeof(Pilot).GetField("aircraft", any);
            _turretAttachedUnitField = typeof(Turret).GetField("attachedUnit", any);
            _turretTargetField = typeof(Turret).GetField("target", any);
            _turretManualField = typeof(Turret).GetField("manual", any);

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

            var ac = _pilotAircraftField?.GetValue(__instance) as Aircraft;
            if (ac == null || ac.Player != null || !ac.LocalSim) return true;

            var level = _manager.GetLevel(ac);
            if (level == SimLevel.Full) return true;

            int divisor = level == SimLevel.Reduced
                ? _config.ReducedSimulationUpdateRate.Value
                : _config.MinimalSimulationUpdateRate.Value;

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

            if (_turretManualField != null && (bool)_turretManualField.GetValue(__instance)) return true;

            var target = _turretTargetField?.GetValue(__instance) as Unit;
            if (target is Missile) return true; // Never throttle anti-missile defense turrets

            var attachedUnit = _turretAttachedUnitField?.GetValue(__instance) as Unit;
            if (attachedUnit == null || !attachedUnit.LocalSim) return true;

            var level = _manager.GetLevel(attachedUnit);
            if (level == SimLevel.Full) return true;

            int divisor = level == SimLevel.Reduced
                ? _config.ReducedSimulationUpdateRate.Value
                : _config.MinimalSimulationUpdateRate.Value;

            return _manager.ShouldRunThisPhysicsTick(attachedUnit, divisor);
        }
    }
}
