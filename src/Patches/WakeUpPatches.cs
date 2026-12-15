using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Simulation;

namespace NuclearOption.AdaptiveSim.Patches
{
    public static class WakeUpPatches
    {
        private static AdaptiveSimManager _manager;

        public static void Apply(Harmony harmony, AdaptiveSimManager manager, ManualLogSource log)
        {
            _manager = manager;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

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

                log.LogInfo("[WakeUpPatches] Combat wake-up hooks applied.");
            }
            catch (Exception ex)
            {
                log.LogError($"[WakeUpPatches] Failed to apply wake-up hooks: {ex}");
            }
        }

        private static void OnUnitDamagePrefix(Unit __instance)
        {
            _manager?.NotifyCombatEvent(__instance);
        }

        private static void OnMissileSetTargetPrefix(Unit target)
        {
            if (target != null)
            {
                _manager?.NotifyCombatEvent(target);
            }
        }
    }
}
