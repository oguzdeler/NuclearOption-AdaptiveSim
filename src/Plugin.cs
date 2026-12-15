using BepInEx;
using HarmonyLib;
using NuclearOption.AdaptiveSim.Config;
using NuclearOption.AdaptiveSim.Diagnostics;
using UnityEngine;

namespace NuclearOption.AdaptiveSim
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.nuclearoption.adaptivesim";
        public const string PluginName = "Nuclear Option Adaptive Simulation";
        public const string PluginVersion = "0.1.0";

        public static Plugin Instance { get; private set; }
        public AdaptiveSimConfig SimConfig { get; private set; }
        public BenchmarkDiagnostics Diagnostics { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            SimConfig = new AdaptiveSimConfig(Config);

            Logger.LogInfo($"{PluginName} v{PluginVersion} loading on Nuclear Option {Application.version} (Unity {Application.unityVersion})");

            _harmony = new Harmony(PluginGuid);

            if (SimConfig.ProfileGameMethods.Value)
            {
                MethodProfiler.ApplyPatches(_harmony, Logger);
            }

            Diagnostics = new BenchmarkDiagnostics();
            Diagnostics.Initialize(SimConfig, Logger);

            Logger.LogInfo($"Initialization complete. EnableAdaptiveSimulation={SimConfig.EnableAdaptiveSimulation.Value}. Telemetry outputs to BepInEx/telemetry/");
        }

        private void Update()
        {
            Diagnostics?.TickUpdate();
        }

        private void OnGUI()
        {
            Diagnostics?.DrawGUI();
        }

        private void OnDestroy()
        {
            Diagnostics?.Shutdown();
            _harmony?.UnpatchSelf();
        }
    }
}
