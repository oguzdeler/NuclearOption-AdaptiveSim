using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.Jobs;
using Unity.Profiling;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Diagnostics
{
    public sealed class BenchmarkDiagnostics
    {
        private AdaptiveSimConfig _config;
        private ManualLogSource _log;
        private bool _overlayVisible;
        private bool _loggedFirstUpdate;

        // Frame time tracking (1-second rolling window for HUD + full session list for 1% lows)
        private const int RollingCapacity = 300;
        private readonly float[] _rollingFrameMs = new float[RollingCapacity];
        private int _rollingIdx;
        private int _rollingCount;

        private float _sampleTimer;
        private int _windowFrames;
        private float _windowTimeSum;

        // Session recording
        private bool _recording;
        private float _sessionStartTime;
        private int _sessionFrames;
        private readonly List<float> _sessionFrameMs = new List<float>(36000);
        private StreamWriter _csvWriter;
        private string _csvPath;
        private string _summaryPath;
        private bool _wasInMission;

        // Cached reflection for JobManager internal counts
        private FieldInfo _jmAeroPartsField;
        private FieldInfo _jmControlSurfacesField;
        private FieldInfo _jmVehiclesField;
        private FieldInfo _jmPilotsField;
        private FieldInfo _jmShipsField;

        // Sampled scene counts
        private int _totalUnits;
        private int _totalAircraft;
        private int _localSimAircraft;
        private int _simplePhysicsAircraft;
        private int _activeMissiles;
        private int _activeGroundVehicles;
        private int _activeShips;
        private int _wreckCount;
        private int _rbTotal;
        private int _rbSleeping;
        private float _rbSampleTimer;

        // Session accumulators for summary
        private long _sampleIntervals;
        private long _sumUnits;
        private int _maxUnits;
        private long _sumAircraft;
        private int _maxAircraft;
        private long _sumMissiles;
        private int _maxMissiles;
        private long _sumVehicles;
        private int _maxVehicles;
        private long _sumWrecks;
        private int _maxWrecks;
        private long _sumRbTotal;
        private int _maxRbTotal;
        private long _sumRbSleeping;

        // Unity native ProfilerRecorders (nanoseconds per frame)
        private ProfilerRecorder _prPhysicsSim;
        private ProfilerRecorder _prFixedScripts;
        private ProfilerRecorder _prUpdateScripts;
        private ProfilerRecorder _prCameraRender;

        private double _winPhysNs;
        private double _winFixedNs;
        private double _winUpdateNs;
        private double _winRenderNs;

        private double _sessPhysNs;
        private double _sessFixedNs;
        private double _sessUpdateNs;
        private double _sessRenderNs;

        private float _hudPhysMs;
        private float _hudFixedMs;
        private float _hudUpdateMs;
        private float _hudRenderMs;

        // HUD metrics
        private float _hudAvgFps;
        private float _hudOnePercentLowFps;
        private float _hudAvgFrameMs;
        private readonly MethodStatsSnapshot[] _hudMethods = new MethodStatsSnapshot[(int)ProfiledMethod.Count];
        private readonly MethodStatsSnapshot[] _sortedMethods = new MethodStatsSnapshot[(int)ProfiledMethod.Count];
        private GUIStyle _boxStyle;
        private GUIStyle _labelStyle;
        private Rect _windowRect = new Rect(14, 14, 560, 410);

        public void Initialize(AdaptiveSimConfig config, ManualLogSource log)
        {
            _config = config;
            _log = log;
            _overlayVisible = config.PerformanceStatistics.Value;
            MethodProfiler.Enabled = config.ProfileGameMethods.Value;

            const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Instance;
            _jmAeroPartsField = typeof(JobManager).GetField("aeroParts", priv);
            _jmControlSurfacesField = typeof(JobManager).GetField("controlSurfaces", priv);
            _jmVehiclesField = typeof(JobManager).GetField("vehicles", priv);
            _jmPilotsField = typeof(JobManager).GetField("pilots", priv);
            _jmShipsField = typeof(JobManager).GetField("ships", priv);

            _prPhysicsSim = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Simulate");
            _prFixedScripts = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "FixedUpdate.ScriptRunBehaviourFixedUpdate");
            _prUpdateScripts = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "Update.ScriptRunBehaviourUpdate");
            _prCameraRender = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Camera.Render");
        }

        public void TickUpdate()
        {
            if (_config == null) return;

            if (!_loggedFirstUpdate)
            {
                _loggedFirstUpdate = true;
                _log.LogInfo($"[BenchmarkDiagnostics] Update loop active. OverlayVisible={_overlayVisible}, AutoRecordInMission={_config.AutoRecordInMission.Value}");
            }

            if (Input.GetKeyDown(_config.ToggleOverlayKey.Value))
            {
                _overlayVisible = !_overlayVisible;
            }

            if (Input.GetKeyDown(_config.ToggleBenchmarkKey.Value))
            {
                if (_recording)
                {
                    StopRecording("Manual stop (F10)");
                }
                else
                {
                    StartRecording();
                }
            }

            // Detect mission state transitions for auto-recording
            bool inMission = NetworkSceneSingleton<MissionManager>.i != null && UnitRegistry.allUnits.Count > 0;
            if (_config.AutoRecordInMission.Value)
            {
                if (inMission && !_wasInMission && !_recording)
                {
                    StartRecording();
                }
                else if (!inMission && _wasInMission && _recording)
                {
                    StopRecording("Mission ended");
                }
            }
            _wasInMission = inMission;

            float dt = Time.unscaledDeltaTime;
            float frameMs = dt * 1000f;

            _rollingFrameMs[_rollingIdx] = frameMs;
            _rollingIdx = (_rollingIdx + 1) % RollingCapacity;
            if (_rollingCount < RollingCapacity) _rollingCount++;

            _windowFrames++;
            _windowTimeSum += dt;
            _sampleTimer += dt;
            _rbSampleTimer += dt;

            long physNs = _prPhysicsSim.Valid ? _prPhysicsSim.LastValue : 0L;
            long fixedNs = _prFixedScripts.Valid ? _prFixedScripts.LastValue : 0L;
            long updateNs = _prUpdateScripts.Valid ? _prUpdateScripts.LastValue : 0L;
            long renderNs = _prCameraRender.Valid ? _prCameraRender.LastValue : 0L;

            _winPhysNs += physNs;
            _winFixedNs += fixedNs;
            _winUpdateNs += updateNs;
            _winRenderNs += renderNs;

            if (_recording)
            {
                _sessionFrames++;
                _sessionFrameMs.Add(frameMs);
                _sessPhysNs += physNs;
                _sessFixedNs += fixedNs;
                _sessUpdateNs += updateNs;
                _sessRenderNs += renderNs;
            }

            if (_sampleTimer >= 1.0f)
            {
                SampleSceneCounts();
                UpdateHudStats();
                if (_recording)
                {
                    WriteCsvRow();
                }
                MethodProfiler.ResetWindow();
                _windowFrames = 0;
                _windowTimeSum = 0f;
                _winPhysNs = _winFixedNs = _winUpdateNs = _winRenderNs = 0.0;
                _sampleTimer = 0f;
            }
        }

        public void Shutdown()
        {
            if (_recording)
            {
                StopRecording("Plugin unloaded / Game exit");
            }
            if (_prPhysicsSim.Valid) _prPhysicsSim.Dispose();
            if (_prFixedScripts.Valid) _prFixedScripts.Dispose();
            if (_prUpdateScripts.Valid) _prUpdateScripts.Dispose();
            if (_prCameraRender.Valid) _prCameraRender.Dispose();
        }

        private void SampleSceneCounts()
        {
            _totalUnits = UnitRegistry.allUnits.Count;
            _totalAircraft = UnitRegistry.allAircraft.Count;

            int localAc = 0;
            int simpleAc = 0;
            var allAc = UnitRegistry.allAircraft;
            for (int i = 0; i < allAc.Count; i++)
            {
                var ac = allAc[i];
                if (ac == null) continue;
                if (ac.LocalSim) localAc++;
                if (ac.simplePhysics) simpleAc++;
            }
            _localSimAircraft = localAc;
            _simplePhysicsAircraft = simpleAc;

            int missiles = 0;
            int vehicles = 0;
            int ships = 0;
            var allUnits = UnitRegistry.allUnits;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u == null || u.disabled) continue;
                if (u is Missile) missiles++;
                else if (u is GroundVehicle) vehicles++;
                else if (u is Ship) ships++;
            }
            _activeMissiles = missiles;
            _activeGroundVehicles = vehicles;
            _activeShips = ships;

            _wreckCount = NetworkSceneSingleton<MissionManager>.i != null
                ? NetworkSceneSingleton<MissionManager>.i.listWrecks.Count
                : 0;

            if (_config.SampleRigidbodies.Value && _rbSampleTimer >= 2.0f)
            {
                _rbSampleTimer = 0f;
                var rbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
                int sleeping = 0;
                for (int i = 0; i < rbs.Length; i++)
                {
                    if (rbs[i] != null && rbs[i].IsSleeping()) sleeping++;
                }
                _rbTotal = rbs.Length;
                _rbSleeping = sleeping;
            }

            if (_recording)
            {
                _sampleIntervals++;
                _sumUnits += _totalUnits;
                if (_totalUnits > _maxUnits) _maxUnits = _totalUnits;
                _sumAircraft += _totalAircraft;
                if (_totalAircraft > _maxAircraft) _maxAircraft = _totalAircraft;
                _sumMissiles += _activeMissiles;
                if (_activeMissiles > _maxMissiles) _maxMissiles = _activeMissiles;
                _sumVehicles += _activeGroundVehicles;
                if (_activeGroundVehicles > _maxVehicles) _maxVehicles = _activeGroundVehicles;
                _sumWrecks += _wreckCount;
                if (_wreckCount > _maxWrecks) _maxWrecks = _wreckCount;
                _sumRbTotal += _rbTotal;
                if (_rbTotal > _maxRbTotal) _maxRbTotal = _rbTotal;
                _sumRbSleeping += _rbSleeping;
            }
        }

        private void UpdateHudStats()
        {
            _hudAvgFrameMs = _windowFrames > 0 ? (_windowTimeSum * 1000f) / _windowFrames : 0f;
            _hudAvgFps = _hudAvgFrameMs > 0.001f ? 1000f / _hudAvgFrameMs : 0f;

            double invWin = _windowFrames > 0 ? 1.0 / (_windowFrames * 1_000_000.0) : 0.0;
            _hudPhysMs = (float)(_winPhysNs * invWin);
            _hudFixedMs = (float)(_winFixedNs * invWin);
            _hudUpdateMs = (float)(_winUpdateNs * invWin);
            _hudRenderMs = (float)(_winRenderNs * invWin);

            // Compute rolling 1% low
            if (_rollingCount > 0)
            {
                float[] tmp = new float[_rollingCount];
                Array.Copy(_rollingFrameMs, tmp, _rollingCount);
                Array.Sort(tmp);
                int top1PctStart = Math.Max(0, (int)(_rollingCount * 0.99f));
                float sum = 0f;
                int cnt = 0;
                for (int i = top1PctStart; i < _rollingCount; i++)
                {
                    sum += tmp[i];
                    cnt++;
                }
                float avgTop1Ms = cnt > 0 ? sum / cnt : _hudAvgFrameMs;
                _hudOnePercentLowFps = avgTop1Ms > 0.001f ? 1000f / avgTop1Ms : 0f;
            }

            MethodProfiler.GetWindowSnapshot(_hudMethods, _windowFrames);
            Array.Copy(_hudMethods, _sortedMethods, _hudMethods.Length);
            Array.Sort(_sortedMethods, (a, b) => b.MsPerFrame.CompareTo(a.MsPerFrame));
        }

        public void StartRecording()
        {
            if (_recording) return;

            string dir = Path.Combine(Paths.BepInExRootPath, "telemetry");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string modeTag = _config.EnableAdaptiveSimulation.Value ? "modded" : "vanilla";
            _csvPath = Path.Combine(dir, $"AdaptiveSim_{modeTag}_{stamp}.csv");
            _summaryPath = Path.Combine(dir, $"AdaptiveSim_{modeTag}_{stamp}_summary.txt");

            _csvWriter = new StreamWriter(_csvPath, false, Encoding.UTF8);
            _csvWriter.WriteLine(
                "ElapsedSec,AvgFPS,OnePercentLowFPS,AvgFrameMs,Units,Aircraft,LocalSimAc,SimplePhysAc,Missiles,GroundVehicles,Ships,Wrecks,RBsTotal,RBsSleeping," +
                "JobEarlyMs,JobLateMs,PilotInputsMs,AeroSchedMs,AeroFinishMs,VehSched1Ms,VehSched2Ms,DetSchedMs,DetFinishMs,AcFixedMs,MissileFixedMs,BulletFixedMs,TurretFixedMs,SlowUpdateMs"
            );

            MethodProfiler.ResetSession();
            _sessionFrameMs.Clear();
            _sessionFrames = 0;
            _sessionStartTime = Time.unscaledTime;
            _sampleIntervals = 0;
            _sumUnits = _maxUnits = 0;
            _sumAircraft = _maxAircraft = 0;
            _sumMissiles = _maxMissiles = 0;
            _sumVehicles = _maxVehicles = 0;
            _sumWrecks = _maxWrecks = 0;
            _sumRbTotal = _maxRbTotal = 0;
            _sumRbSleeping = 0;
            _sessPhysNs = _sessFixedNs = _sessUpdateNs = _sessRenderNs = 0.0;
            _recording = true;

            _log.LogInfo($"[Benchmark] Started {modeTag} recording -> {_csvPath}");
        }

        private void WriteCsvRow()
        {
            if (_csvWriter == null) return;
            float elapsed = Time.unscaledTime - _sessionStartTime;
            _csvWriter.WriteLine(
                $"{elapsed:F1},{_hudAvgFps:F1},{_hudOnePercentLowFps:F1},{_hudAvgFrameMs:F2}," +
                $"{_totalUnits},{_totalAircraft},{_localSimAircraft},{_simplePhysicsAircraft},{_activeMissiles},{_activeGroundVehicles},{_activeShips},{_wreckCount},{_rbTotal},{_rbSleeping}," +
                $"{_hudMethods[(int)ProfiledMethod.JobManager_FixedUpdateEarly].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.JobManager_FixedUpdateLate].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.JobManager_PilotAeroInputs].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.AeroJob_Schedule].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.AeroJob_FinishJob].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.GroundVehicleJob_Schedule1].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.GroundVehicleJob_Schedule2].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.DetectorManager_Schedule].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.DetectorManager_FinishJob].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.Aircraft_FixedUpdate].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.Missile_FixedUpdate].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.BulletSim_FixedUpdate].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.Turret_FixedUpdate].MsPerFrame:F3}," +
                $"{_hudMethods[(int)ProfiledMethod.SlowUpdateRunner_Update].MsPerFrame:F3}"
            );
            _csvWriter.Flush();
        }

        public void StopRecording(string reason)
        {
            if (!_recording) return;
            _recording = false;

            try
            {
                _csvWriter?.Flush();
                _csvWriter?.Close();
                _csvWriter = null;

                WriteSummary(reason);
                _log.LogInfo($"[Benchmark] Stopped ({reason}). Summary -> {_summaryPath}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[Benchmark] Error writing summary: {ex}");
            }
        }

        private void WriteSummary(string reason)
        {
            if (_sessionFrames == 0) return;

            float totalMs = 0f;
            for (int i = 0; i < _sessionFrameMs.Count; i++) totalMs += _sessionFrameMs[i];
            float avgFrameMs = totalMs / _sessionFrames;
            float avgFps = 1000f / Math.Max(avgFrameMs, 0.001f);

            _sessionFrameMs.Sort();
            float p95Ms = _sessionFrameMs[Math.Min(_sessionFrameMs.Count - 1, (int)(_sessionFrameMs.Count * 0.95f))];
            float p99Ms = _sessionFrameMs[Math.Min(_sessionFrameMs.Count - 1, (int)(_sessionFrameMs.Count * 0.99f))];

            int start1Pct = Math.Max(0, (int)(_sessionFrameMs.Count * 0.99f));
            float sum1Pct = 0f;
            int cnt1Pct = 0;
            for (int i = start1Pct; i < _sessionFrameMs.Count; i++)
            {
                sum1Pct += _sessionFrameMs[i];
                cnt1Pct++;
            }
            float onePctLowFps = cnt1Pct > 0 ? 1000f / Math.Max(sum1Pct / cnt1Pct, 0.001f) : avgFps;

            var sessionMethods = new MethodStatsSnapshot[(int)ProfiledMethod.Count];
            MethodProfiler.GetSessionSnapshot(sessionMethods, _sessionFrames);
            Array.Sort(sessionMethods, (a, b) => b.MsPerFrame.CompareTo(a.MsPerFrame));

            var sb = new StringBuilder();
            sb.AppendLine("=== Nuclear Option AdaptiveSim Benchmark Summary ===");
            sb.AppendLine($"Timestamp:            {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Stop Reason:          {reason}");
            sb.AppendLine($"Game Version:         {Application.version} (Unity {Application.unityVersion})");
            sb.AppendLine($"AdaptiveSim Enabled:  {_config.EnableAdaptiveSimulation.Value}");
            sb.AppendLine($"Opt Toggles:          AI={_config.EnableAiUpdateReduction.Value}, Proj={_config.EnableProjectileSimplification.Value}, Sleep={_config.EnableAutomaticRigidbodySleeping.Value}, SimpleAero={_config.EnableSimpleAircraftPhysicsLod.Value}");
            sb.AppendLine($"Duration:             {totalMs / 1000f:F1} s ({_sessionFrames} frames)");
            sb.AppendLine();
            sb.AppendLine("--- Frame Time & FPS ---");
            sb.AppendLine($"Avg FPS:              {avgFps:F2}");
            sb.AppendLine($"1% Low FPS:           {onePctLowFps:F2}");
            sb.AppendLine($"Avg Frame Time:       {avgFrameMs:F2} ms");
            sb.AppendLine($"P95 Frame Time:       {p95Ms:F2} ms");
            sb.AppendLine($"P99 Frame Time:       {p99Ms:F2} ms");
            sb.AppendLine();
            if (_sampleIntervals > 0)
            {
                double inv = 1.0 / _sampleIntervals;
                sb.AppendLine("--- Scene Object Counts (Avg / Max) ---");
                sb.AppendLine($"Total Units:          {_sumUnits * inv:F1} / {_maxUnits}");
                sb.AppendLine($"Aircraft:             {_sumAircraft * inv:F1} / {_maxAircraft}");
                sb.AppendLine($"Active Missiles:      {_sumMissiles * inv:F1} / {_maxMissiles}");
                sb.AppendLine($"Ground Vehicles:      {_sumVehicles * inv:F1} / {_maxVehicles}");
                sb.AppendLine($"Wreckage:             {_sumWrecks * inv:F1} / {_maxWrecks}");
                sb.AppendLine($"Rigidbodies Total:    {_sumRbTotal * inv:F1} / {_maxRbTotal}");
                sb.AppendLine($"Rigidbodies Sleeping: {_sumRbSleeping * inv:F1}");
                sb.AppendLine();
            }
            double invSess = _sessionFrames > 0 ? 1.0 / (_sessionFrames * 1_000_000.0) : 0.0;
            sb.AppendLine("--- Unity Subsystem Breakdown (ProfilerRecorder) ---");
            sb.AppendLine($"Physics.Simulate:     {_sessPhysNs * invSess:F3} ms/frame");
            sb.AppendLine($"FixedUpdate Scripts:  {_sessFixedNs * invSess:F3} ms/frame");
            sb.AppendLine($"Update Scripts:       {_sessUpdateNs * invSess:F3} ms/frame");
            sb.AppendLine($"Camera.Render:        {_sessRenderNs * invSess:F3} ms/frame");
            sb.AppendLine();
            sb.AppendLine("--- Profiled Method CPU Breakdown (Sorted Hottest First) ---");
            sb.AppendLine($"{"Method",-30} | {"ms/frame",9} | {"% frame",7} | {"us/call",9} | {"calls/f",7}");
            sb.AppendLine(new string('-', 74));
            for (int i = 0; i < sessionMethods.Length; i++)
            {
                var m = sessionMethods[i];
                if (m.Calls == 0) continue;
                double pct = avgFrameMs > 0.001 ? (m.MsPerFrame / avgFrameMs) * 100.0 : 0.0;
                sb.AppendLine($"{m.Name,-30} | {m.MsPerFrame,9:F3} | {pct,6:F1}% | {m.UsPerCall,9:F1} | {m.CallsPerFrame,7:F2}");
            }

            File.WriteAllText(_summaryPath, sb.ToString(), Encoding.UTF8);
        }

        public void DrawGUI()
        {
            if (_boxStyle == null)
            {
                _boxStyle = new GUIStyle(GUI.skin.box);
                _boxStyle.normal.background = MakeTex(2, 2, new Color(0.05f, 0.07f, 0.1f, 0.85f));
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 13,
                    richText = false
                };
                _labelStyle.normal.textColor = Color.white;
            }

            if (!_overlayVisible)
            {
                if (_recording)
                {
                    float elapsed = Time.unscaledTime - _sessionStartTime;
                    GUI.Box(new Rect(14, 14, 290, 26), $"AdaptiveSim [REC {elapsed:F0}s] (F9: Overlay | F10: Stop)", _boxStyle);
                }
                return;
            }

            GUILayout.BeginArea(_windowRect, _boxStyle);
            string mode = _config.EnableAdaptiveSimulation.Value ? "ADAPTIVE ON" : "BASELINE (VANILLA)";
            string rec = _recording ? $" [REC {Time.unscaledTime - _sessionStartTime:F0}s]" : " [IDLE]";
            GUILayout.Label($"Nuclear Option AdaptiveSim [{mode}]{rec}  (F9: UI | F10: Rec)", _labelStyle);
            GUILayout.Label($"FPS: {_hudAvgFps:F1}  |  1% Low: {_hudOnePercentLowFps:F1}  |  Frame: {_hudAvgFrameMs:F2} ms", _labelStyle);
            GUILayout.Label($"Subsystems: PhysX {_hudPhysMs:F2} ms | Fixed {_hudFixedMs:F2} ms | Update {_hudUpdateMs:F2} ms | Render {_hudRenderMs:F2} ms", _labelStyle);
            GUILayout.Label(
                $"Units: {_totalUnits} | AC: {_totalAircraft} (Local:{_localSimAircraft}, Simple:{_simplePhysicsAircraft}) | Msl: {_activeMissiles} | Veh: {_activeGroundVehicles} | Wreck: {_wreckCount}",
                _labelStyle
            );
            GUILayout.Label($"Rigidbodies: {_rbTotal} total / {_rbSleeping} sleeping", _labelStyle);
            GUILayout.Space(4);
            GUILayout.Label("Top Profiled Methods (ms/frame | us/call | calls/f):", _labelStyle);

            int shown = 0;
            for (int i = 0; i < _sortedMethods.Length && shown < 10; i++)
            {
                var m = _sortedMethods[i];
                if (m.Calls == 0) continue;
                GUILayout.Label($"  {m.Name,-28} {m.MsPerFrame,6:F3} ms | {m.UsPerCall,7:F1} us | {m.CallsPerFrame,5:F1}/f", _labelStyle);
                shown++;
            }
            GUILayout.EndArea();
        }

        private static Texture2D MakeTex(int width, int height, Color col)
        {
            var pix = new Color[width * height];
            for (int i = 0; i < pix.Length; i++) pix[i] = col;
            var result = new Texture2D(width, height);
            result.SetPixels(pix);
            result.Apply();
            return result;
        }
    }
}
