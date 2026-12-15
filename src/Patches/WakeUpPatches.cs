using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Simulation;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class WakeUpPatches
    {
        private static AdaptiveSimManager _manager;
        private static AdaptiveSimConfig _config;
        private static FieldInfo _shockwaveYieldField;

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, AdaptiveSimConfig config, ManualLogSource log)
        {
            _manager = manager;
            _config = config;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _shockwaveYieldField = typeof(Shockwave).GetField("yieldKilotons", any);

            try
            {
                var damageMethod = typeof(Unit).GetMethod("Damage", any, null, new[] { typeof(byte), typeof(DamageInfo) }, null);
                if (damageMethod != null)
                {
                    harmony.Patch(damageMethod, prefix: new HarmonyMethod(typeof(WakeUpPatches), nameof(OnUnitDamagePrefix)));
                }
                else
                {
                    log.LogWarning("[WakeUpPatches] Could not find Unit.Damage(byte, DamageInfo).");
                }

                var setTargetMethod = typeof(Missile).GetMethod("SetTarget", any, null, new[] { typeof(Unit) }, null);
                if (setTargetMethod != null)
                {
                    harmony.Patch(setTargetMethod, prefix: new HarmonyMethod(typeof(WakeUpPatches), nameof(OnMissileSetTargetPrefix)));
                }
                else
                {
                    log.LogWarning("[WakeUpPatches] Could not find Missile.SetTarget(Unit).");
                }

                var shockwaveStart = typeof(Shockwave).GetMethod("Start", any);
                if (shockwaveStart != null)
                {
                    harmony.Patch(shockwaveStart, postfix: new HarmonyMethod(typeof(WakeUpPatches), nameof(OnShockwaveStartPostfix)));
                }
                else
                {
                    log.LogWarning("[WakeUpPatches] Could not find Shockwave.Start.");
                }

                var buildingRepair = typeof(Building).GetMethod("Repair", any, null, new[] { typeof(Unit), typeof(float) }, null);
                if (buildingRepair != null)
                {
                    harmony.Patch(buildingRepair, prefix: new HarmonyMethod(typeof(WakeUpPatches), nameof(OnBuildingRepairPrefix)));
                }

                var buildingRepairComplete = typeof(Building).GetMethod("OnRepairComplete", any);
                if (buildingRepairComplete != null)
                {
                    harmony.Patch(buildingRepairComplete, prefix: new HarmonyMethod(typeof(WakeUpPatches), nameof(OnBuildingRepairPrefix)));
                }

                log.LogInfo("[WakeUpPatches] Combat, shockwave, and repair wake-up hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[WakeUpPatches] Failed to apply wake-up hooks: {ex}");
            }
        }

        private static void OnUnitDamagePrefix(Unit __instance)
        {
            _manager?.NotifyCombatEvent(__instance, damaged: true);
        }

        private static void OnMissileSetTargetPrefix(Unit target)
        {
            if (target != null)
            {
                _manager?.NotifyCombatEvent(target, damaged: false);
            }
        }

        private static void OnBuildingRepairPrefix(Building __instance)
        {
            _manager?.NotifyRepairEvent(__instance);
        }

        private static void OnShockwaveStartPostfix(Shockwave __instance)
        {
            if (_manager == null || _config == null || __instance == null) return;
            float yieldKt = _shockwaveYieldField != null ? (float)_shockwaveYieldField.GetValue(__instance) : 0f;
            if (yieldKt <= 0f) return;

            float blastPower = Mathf.Pow(yieldKt * 1000000f, 0.3333f);
            float blastRadius = blastPower * 13f * _config.ShockwaveWakeMultiplier.Value;
            _manager.NotifyBlastZone(__instance.transform.position, blastRadius);
        }
    }
}
