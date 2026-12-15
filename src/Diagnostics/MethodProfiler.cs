using System;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.Jobs;

namespace NuclearOption.AdaptiveSim.Diagnostics
{
    public enum ProfiledMethod
    {
        JobManager_FixedUpdateEarly = 0,
        JobManager_FixedUpdateLate,
        JobManager_PilotAeroInputs,
        AeroJob_Schedule,
        AeroJob_FinishJob,
        GroundVehicleJob_Schedule1,
        GroundVehicleJob_Schedule2,
        DetectorManager_Schedule,
        DetectorManager_FinishJob,
        Aircraft_FixedUpdate,
        Aircraft_LocalSimFixedUpdate,
        Missile_FixedUpdate,
        Missile_ServerFixedUpdate,
        BulletSim_FixedUpdate,
        Turret_FixedUpdate,
        Pilot_OnAeroInputsApplied,
        SlowUpdateRunner_Update,
        AdaptiveSimManager_Update,
        Count
    }

    public struct MethodStatsSnapshot
    {
        public ProfiledMethod Method;
        public string Name;
        public long TicksTotal;
        public long Calls;
        public double MsPerFrame;
        public double UsPerCall;
        public double CallsPerFrame;
    }

    public static class MethodProfiler
    {
        public static readonly string[] MethodNames = new string[(int)ProfiledMethod.Count]
        {
            "JobManager.FixedUpdateEarly",
            "JobManager.FixedUpdateLate",
            "JobManager.PilotAeroInputs",
            "AeroJob.Schedule",
            "AeroJob.FinishJob",
            "GroundVehicleJob.Schedule_1",
            "GroundVehicleJob.Schedule_2",
            "DetectorManager.Schedule",
            "DetectorManager.FinishJob",
            "Aircraft.FixedUpdate",
            "Aircraft.LocalSimFixedUpdate",
            "Missile.FixedUpdate",
            "Missile.ServerFixedUpdate",
            "BulletSim.FixedUpdate",
            "Turret.FixedUpdate",
            "Pilot.AeroInputsApplied",
            "SlowUpdateRunner.Update",
            "AdaptiveSimManager.Update"
        };

        private static readonly long[] _windowTicks = new long[(int)ProfiledMethod.Count];
        private static readonly long[] _windowCalls = new long[(int)ProfiledMethod.Count];
        private static readonly long[] _sessionTicks = new long[(int)ProfiledMethod.Count];
        private static readonly long[] _sessionCalls = new long[(int)ProfiledMethod.Count];

        public static bool Enabled { get; set; } = true;
        public static int PatchedMethodCount { get; private set; }

        public static void Record(ProfiledMethod method, long elapsedTicks)
        {
            int idx = (int)method;
            _windowTicks[idx] += elapsedTicks;
            _windowCalls[idx]++;
            _sessionTicks[idx] += elapsedTicks;
            _sessionCalls[idx]++;
        }

        public static void ResetWindow()
        {
            Array.Clear(_windowTicks, 0, _windowTicks.Length);
            Array.Clear(_windowCalls, 0, _windowCalls.Length);
        }

        public static void ResetSession()
        {
            Array.Clear(_sessionTicks, 0, _sessionTicks.Length);
            Array.Clear(_sessionCalls, 0, _sessionCalls.Length);
            ResetWindow();
        }

        public static void GetWindowSnapshot(MethodStatsSnapshot[] dest, int windowFrames)
        {
            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            double invFrames = windowFrames > 0 ? 1.0 / windowFrames : 0.0;

            for (int i = 0; i < (int)ProfiledMethod.Count; i++)
            {
                long ticks = _windowTicks[i];
                long calls = _windowCalls[i];
                double totalMs = ticks * ticksToMs;
                dest[i] = new MethodStatsSnapshot
                {
                    Method = (ProfiledMethod)i,
                    Name = MethodNames[i],
                    TicksTotal = ticks,
                    Calls = calls,
                    MsPerFrame = totalMs * invFrames,
                    UsPerCall = calls > 0 ? (totalMs * 1000.0) / calls : 0.0,
                    CallsPerFrame = calls * invFrames
                };
            }
        }

        public static void GetSessionSnapshot(MethodStatsSnapshot[] dest, int sessionFrames)
        {
            double ticksToMs = 1000.0 / Stopwatch.Frequency;
            double invFrames = sessionFrames > 0 ? 1.0 / sessionFrames : 0.0;

            for (int i = 0; i < (int)ProfiledMethod.Count; i++)
            {
                long ticks = _sessionTicks[i];
                long calls = _sessionCalls[i];
                double totalMs = ticks * ticksToMs;
                dest[i] = new MethodStatsSnapshot
                {
                    Method = (ProfiledMethod)i,
                    Name = MethodNames[i],
                    TicksTotal = ticks,
                    Calls = calls,
                    MsPerFrame = totalMs * invFrames,
                    UsPerCall = calls > 0 ? (totalMs * 1000.0) / calls : 0.0,
                    CallsPerFrame = calls * invFrames
                };
            }
        }

        public static void ApplyPatches(Harmony harmony, ManualLogSource log)
        {
            PatchedMethodCount = 0;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            TryPatch(harmony, log, typeof(JobManager).GetMethod("FixedUpdateEarly", any), nameof(Pre_0), nameof(Post_0));
            TryPatch(harmony, log, typeof(JobManager).GetMethod("FixedUpdateLate", any), nameof(Pre_1), nameof(Post_1));
            TryPatch(harmony, log, typeof(JobManager).GetMethod("PilotAeroInputs", any), nameof(Pre_2), nameof(Post_2));
            TryPatch(harmony, log, typeof(AeroJobSettings).GetMethod("Schedule", any), nameof(Pre_3), nameof(Post_3));
            TryPatch(harmony, log, typeof(AeroJobSettings).GetMethod("FinishJob", any), nameof(Pre_4), nameof(Post_4));
            TryPatch(harmony, log, typeof(GroundVehicleJobSettings).GetMethod("Schedule_1", any), nameof(Pre_5), nameof(Post_5));
            TryPatch(harmony, log, typeof(GroundVehicleJobSettings).GetMethod("Schedule_2", any), nameof(Pre_6), nameof(Post_6));
            TryPatch(harmony, log, typeof(DetectorManager).GetMethod("Schedule", any), nameof(Pre_7), nameof(Post_7));
            TryPatch(harmony, log, typeof(DetectorManager).GetMethod("FinishJob", any), nameof(Pre_8), nameof(Post_8));
            TryPatch(harmony, log, typeof(Aircraft).GetMethod("FixedUpdate", any), nameof(Pre_9), nameof(Post_9));
            TryPatch(harmony, log, typeof(Aircraft).GetMethod("LocalSimFixedUpdate", any), nameof(Pre_10), nameof(Post_10));
            TryPatch(harmony, log, typeof(Missile).GetMethod("FixedUpdate", any), nameof(Pre_11), nameof(Post_11));
            TryPatch(harmony, log, typeof(Missile).GetMethod("ServerFixedUpdate", any), nameof(Pre_12), nameof(Post_12));
            TryPatch(harmony, log, typeof(BulletSim).GetMethod("FixedUpdate", any), nameof(Pre_13), nameof(Post_13));
            TryPatch(harmony, log, typeof(Turret).GetMethod("FixedUpdate", any), nameof(Pre_14), nameof(Post_14));
            TryPatch(harmony, log, typeof(Pilot).GetMethod("Pilot_OnAeroInputsApplied", any), nameof(Pre_15), nameof(Post_15));

            var runnerType = typeof(SlowUpdateExtensions).GetNestedType("Runner", BindingFlags.NonPublic);
            if (runnerType != null)
            {
                TryPatch(harmony, log, runnerType.GetMethod("Update", any), nameof(Pre_16), nameof(Post_16));
            }
            else
            {
                log.LogWarning("[MethodProfiler] Could not find SlowUpdateExtensions.Runner nested type.");
            }

            log.LogInfo($"[MethodProfiler] Successfully patched {PatchedMethodCount}/17 target methods.");
        }

        private static void TryPatch(Harmony harmony, ManualLogSource log, MethodInfo target, string prefixName, string postfixName)
        {
            if (target == null)
            {
                log.LogWarning($"[MethodProfiler] Target method missing for {prefixName}.");
                return;
            }
            try
            {
                var pre = new HarmonyMethod(typeof(MethodProfiler).GetMethod(prefixName, BindingFlags.NonPublic | BindingFlags.Static));
                var post = new HarmonyMethod(typeof(MethodProfiler).GetMethod(postfixName, BindingFlags.NonPublic | BindingFlags.Static));
                harmony.Patch(target, prefix: pre, postfix: post);
                PatchedMethodCount++;
            }
            catch (Exception ex)
            {
                log.LogWarning($"[MethodProfiler] Failed to patch {target.DeclaringType?.Name}.{target.Name}: {ex.Message}");
            }
        }

        private static void Pre_0(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_0(long __state) { if (__state != 0L) Record(ProfiledMethod.JobManager_FixedUpdateEarly, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_1(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_1(long __state) { if (__state != 0L) Record(ProfiledMethod.JobManager_FixedUpdateLate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_2(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_2(long __state) { if (__state != 0L) Record(ProfiledMethod.JobManager_PilotAeroInputs, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_3(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_3(long __state) { if (__state != 0L) Record(ProfiledMethod.AeroJob_Schedule, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_4(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_4(long __state) { if (__state != 0L) Record(ProfiledMethod.AeroJob_FinishJob, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_5(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_5(long __state) { if (__state != 0L) Record(ProfiledMethod.GroundVehicleJob_Schedule1, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_6(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_6(long __state) { if (__state != 0L) Record(ProfiledMethod.GroundVehicleJob_Schedule2, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_7(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_7(long __state) { if (__state != 0L) Record(ProfiledMethod.DetectorManager_Schedule, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_8(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_8(long __state) { if (__state != 0L) Record(ProfiledMethod.DetectorManager_FinishJob, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_9(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_9(long __state) { if (__state != 0L) Record(ProfiledMethod.Aircraft_FixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_10(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_10(long __state) { if (__state != 0L) Record(ProfiledMethod.Aircraft_LocalSimFixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_11(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_11(long __state) { if (__state != 0L) Record(ProfiledMethod.Missile_FixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_12(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_12(long __state) { if (__state != 0L) Record(ProfiledMethod.Missile_ServerFixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_13(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_13(long __state) { if (__state != 0L) Record(ProfiledMethod.BulletSim_FixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_14(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_14(long __state) { if (__state != 0L) Record(ProfiledMethod.Turret_FixedUpdate, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_15(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_15(long __state) { if (__state != 0L) Record(ProfiledMethod.Pilot_OnAeroInputsApplied, Stopwatch.GetTimestamp() - __state); }

        private static void Pre_16(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0L;
        private static void Post_16(long __state) { if (__state != 0L) Record(ProfiledMethod.SlowUpdateRunner_Update, Stopwatch.GetTimestamp() - __state); }
    }
}
