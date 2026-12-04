using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using DOW4UnitTester.Integration;
using HarmonyLib;

namespace DOW4UnitTester
{
    internal static class PluginInfo
    {
        public const string Guid = "com.local.dow4.unittester";
        public const string Name = "DOW4UnitTester";
        public const string Version = "0.1.0";
    }

    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> ToggleKey;
        internal static ConfigEntry<string> ToggleModifier;
        /// <summary>Validated ToggleModifier: "None", "Ctrl", "Alt" or "Shift" (invalid values fall back to "Ctrl").</summary>
        internal static string ToggleModifierName = "Ctrl";
        /// <summary>User-facing toggle combination, e.g. "Ctrl+F9".</summary>
        internal static string ToggleText => ToggleModifierName == "None" ? ToggleKey.Value : $"{ToggleModifierName}+{ToggleKey.Value}";
        internal static ConfigEntry<bool> DisableEnemyAiOnStart;
        internal static ConfigEntry<int> ProductionOptionModelId;
        internal static ConfigEntry<float> ModelSpread;
        internal static ConfigEntry<float> PowerWeight;
        internal static ConfigEntry<float> SpawnJitter;
        internal static ConfigEntry<bool> LogLocalization;

        private Harmony _harmony;

        public override void Load()
        {
            Logger = Log;
            Enabled = Config.Bind("General", "Enabled", true, "Master switch. false = the plugin loads but installs no hooks and shows nothing.");
            if (!Enabled.Value)
            {
                Logger.LogInfo("DOW4UnitTester disabled by config (General.Enabled=false)");
                return;
            }
            ToggleKey = Config.Bind("General", "ToggleKey", "F9", "UnityEngine.InputSystem key name that toggles the tester window.");
            ToggleModifier = Config.Bind("General", "ToggleModifier", "Ctrl",
                "Modifier that must be held with ToggleKey: None, Ctrl, Alt or Shift. Default Ctrl, because plain F9 is the game's quick-load key.");
            ToggleModifierName = NormalizeModifier(ToggleModifier.Value);
            DisableEnemyAiOnStart = Config.Bind("General", "DisableEnemyAiOnStart", true,
                "Switch off the skirmish AI of slot B (local slot + 1) once when a battle is first detected, so manually controlled enemy units are not overridden by the AI.");
            ProductionOptionModelId = Config.Bind("Spawn", "ProductionOptionModelId", -1,
                "Passed to Game.SpawnUnit. Meaning not yet verified; -1 = assumed 'none'.");
            ModelSpread = Config.Bind("Spawn", "ModelSpread", 2f, "Passed to Game.SpawnUnit (model spread).");
            SpawnJitter = Config.Bind("Stats", "SpawnJitter", 5f, "Random horizontal offset (metres) per team and spawn, to vary terrain/cover between iterations. 0 = off (fully deterministic positions).");
            LogLocalization = Config.Bind("Debug", "LogLocalization", true, "Log detailed localized-name lookups (first few entities and some well-known ones) to diagnose missing player-facing names.");
            PowerWeight = Config.Bind("Stats", "PowerWeight", 1f, "Weight of Power relative to Requisition when combining costs (total = req + power x weight).");

            _harmony = new Harmony(PluginInfo.Guid);
            Hooks.Install(_harmony);
            Simulation.SpawnTracker.Install(_harmony);
            Simulation.BattleMonitor.Install(_harmony);
            AiControl.Install(_harmony);
            VisionControl.Install(_harmony);
            Logger.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded. Toggle: {ToggleText}");
        }

        private static string NormalizeModifier(string value)
        {
            foreach (var m in new[] { "None", "Ctrl", "Alt", "Shift" })
                if (string.Equals((value ?? "").Trim(), m, System.StringComparison.OrdinalIgnoreCase)) return m;
            if (string.Equals((value ?? "").Trim(), "Control", System.StringComparison.OrdinalIgnoreCase)) return "Ctrl";
            Logger.LogWarning($"Invalid ToggleModifier '{value}' (allowed: None, Ctrl, Alt, Shift); using Ctrl.");
            return "Ctrl";
        }

        public override bool Unload()
        {
            _harmony?.UnpatchSelf();
            return true;
        }
    }
}
