using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using DOW4UnitTester.Integration;
using HarmonyLib;

namespace DOW4UnitTester
{
    /// <summary>
    /// Entry point used by both the release plugin (Plugin.Load/Unload) and the dev hot-reload loader
    /// (devloader/, which calls Start/Stop via reflection on each freshly loaded copy of this assembly).
    /// Keep the public signatures stable: the dev loader looks them up by name.
    /// </summary>
    public static class Bootstrap
    {
        private static Harmony _harmony;

        /// <summary>True while this copy of the assembly has its Harmony hooks installed.</summary>
        public static bool IsRunning => _harmony != null;

        /// <summary>Set by the TesterWindow constructor, so Stop can release game state without creating the window.</summary>
        internal static bool WindowCreated;

        /// <summary>Binds the config entries on <paramref name="config"/> and installs all hooks. Returns false if nothing was installed.</summary>
        public static bool Start(ManualLogSource log, ConfigFile config)
        {
            Plugin.Logger = log;
            if (_harmony != null)
            {
                log.LogWarning("Bootstrap.Start called while already running; ignored.");
                return true;
            }
            // Harmony's patch registry is process-wide, so this also catches a second copy of the assembly
            // (release DLL and dev loader installed at the same time).
            if (Harmony.HasAnyPatches(PluginInfo.Guid))
            {
                log.LogWarning($"Hooks with Harmony id {PluginInfo.Guid} are already installed by another copy of {PluginInfo.Name}; this copy stays inactive.");
                return false;
            }

            BindConfig(config);
            if (!Plugin.Enabled.Value)
            {
                log.LogInfo("DOW4UnitTester disabled by config (General.Enabled=false)");
                return false;
            }

            _harmony = new Harmony(PluginInfo.Guid);
            Hooks.Install(_harmony);
            Simulation.SpawnTracker.Install(_harmony);
            Simulation.BattleMonitor.Install(_harmony);
            AiControl.Install(_harmony);
            VisionControl.Install(_harmony);
            log.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loaded. Toggle: {Plugin.ToggleText}");
            return true;
        }

        /// <summary>Removes this copy's hooks and gives back game input state it may hold. Safe to call when not running.</summary>
        public static void Stop()
        {
            if (_harmony == null) return;
            try { _harmony.UnpatchSelf(); }
            catch (Exception ex) { Plugin.Logger?.LogError($"UnpatchSelf failed: {ex}"); }
            _harmony = null;
            try
            {
                if (WindowCreated) UI.TesterWindow.Instance.ReleaseGameState();
                UI.OverlayHover.Clear();
            }
            catch (Exception ex) { Plugin.Logger?.LogError($"Releasing game state failed: {ex}"); }
            Plugin.Logger?.LogInfo($"{PluginInfo.Name} stopped (hooks removed).");
        }

        /// <summary>
        /// ConfigFile.Bind returns the existing entry when the key is already bound with the same type, so binding again
        /// on the same ConfigFile after a hot reload is safe and keeps the current values.
        /// </summary>
        private static void BindConfig(ConfigFile config)
        {
            Plugin.Enabled = config.Bind("General", "Enabled", true, "Master switch. false = the plugin loads but installs no hooks and shows nothing.");
            if (!Plugin.Enabled.Value) return;
            Plugin.ToggleKey = config.Bind("General", "ToggleKey", "F9", "UnityEngine.InputSystem key name that toggles the tester window.");
            Plugin.ToggleModifier = config.Bind("General", "ToggleModifier", "Ctrl",
                "Modifier that must be held with ToggleKey: None, Ctrl, Alt or Shift. Default Ctrl, because plain F9 is the game's quick-load key.");
            Plugin.ToggleModifierName = NormalizeModifier(Plugin.ToggleModifier.Value);
            Plugin.SwapSidesKey = config.Bind("General", "SwapSidesKey", "F10",
                "UnityEngine.InputSystem key name that switches control to the other test side (same as the SWAP SIDES button), held together with ToggleModifier. Empty = no hotkey.");
            Plugin.DisableEnemyAiOnStart = config.Bind("General", "DisableEnemyAiOnStart", true,
                "Switch off the skirmish AI of slot B (local slot + 1) once when a battle is first detected, so manually controlled enemy units are not overridden by the AI.");
            Plugin.ArmyValueAlwaysVisible = config.Bind("UI", "ArmyValueAlwaysVisible", false,
                "false = the Army value panel is shown only while the tester window is open (toggle key). true = always shown during a battle.");
            Plugin.SidePanelAlwaysVisible = config.Bind("UI", "SidePanelAlwaysVisible", false,
                "false = the 'Playing: faction' panel is shown only while the tester window is open (toggle key). true = always shown during a battle.");
            Plugin.SpawnCollapsed = config.Bind("UI", "SpawnCollapsed", false, "Spawn panel folded to its title bar (click the title bar to toggle).");
            Plugin.SettingsCollapsed = config.Bind("UI", "SettingsCollapsed", false, "Settings panel folded to its title bar (click the title bar to toggle).");
            Plugin.ArmyCollapsed = config.Bind("UI", "ArmyCollapsed", false, "Army value panel folded to its title bar (click the title bar to toggle).");
            Plugin.SideCollapsed = config.Bind("UI", "SideCollapsed", false, "'Playing' panel folded to a slim bar (click its label to toggle).");
            Plugin.ColumnWidth = config.Bind("UI", "ColumnWidth", 0f,
                "Width of the Spawn/Settings/Army value column in logical pixels (1080p scale). 0 = automatic. Set by dragging the column's left edge.");
            Plugin.SpawnHeight = config.Bind("UI", "SpawnHeight", 780f,
                "Height of the Spawn panel in logical pixels (1080p scale). Set by dragging its bottom edge.");
            Plugin.ShowToggleBar = config.Bind("UI", "ShowToggleBar", true,
                "Always-visible 'Unit Tester' bar at the top right during a battle; clicking it opens/closes the tester window (same as the toggle key).");
            Plugin.ShowSelectionOverlay = config.Bind("UI", "ShowSelectionOverlay", true,
                "Show the selected-units panel (veterancy, switch side, delete) when units are selected. Also a checkbox in Settings > View.");
            Plugin.SpawnSectionsHorizontal = config.Bind("UI", "SpawnSectionsHorizontal", true,
                "Spawn panel: Structures / Skirmish units / Game units as horizontal tabs (true) or as a vertical accordion (false). Also a checkbox in Settings > View.");
            Plugin.ExclusivePanels = config.Bind("UI", "ExclusivePanels", true,
                "Accordion: opening Spawn, Settings or Army value folds the other two. false = fold each panel independently.");
            if (Plugin.ExclusivePanels.Value && !Plugin.SpawnCollapsed.Value) UI.UiStyle.FoldOthersInGroup(Plugin.SpawnCollapsed);
            else if (Plugin.ExclusivePanels.Value && !Plugin.SettingsCollapsed.Value) UI.UiStyle.FoldOthersInGroup(Plugin.SettingsCollapsed);
            Plugin.SelectionCollapsed = config.Bind("UI", "SelectionCollapsed", false, "Selection panel folded to its title bar (click the title bar to toggle).");
            Plugin.ProductionOptionModelId = config.Bind("Spawn", "ProductionOptionModelId", -1,
                "Passed to Game.SpawnUnit. Meaning not yet verified; -1 = assumed 'none'.");
            Plugin.ModelSpread = config.Bind("Spawn", "ModelSpread", 2f, "Passed to Game.SpawnUnit (model spread).");
            Plugin.SpawnJitter = config.Bind("Stats", "SpawnJitter", 5f, "Random horizontal offset (metres) per team and spawn, to vary terrain/cover between iterations. 0 = off (fully deterministic positions).");
            Plugin.LogLocalization = config.Bind("Debug", "LogLocalization", true, "Log detailed localized-name lookups (first few entities and some well-known ones) to diagnose missing player-facing names.");
            Plugin.PowerWeight = config.Bind("Stats", "PowerWeight", 1f, "Weight of Power relative to Requisition when combining costs (total = req + power x weight).");
        }

        private static string NormalizeModifier(string value)
        {
            foreach (var m in new[] { "None", "Ctrl", "Alt", "Shift" })
                if (string.Equals((value ?? "").Trim(), m, StringComparison.OrdinalIgnoreCase)) return m;
            if (string.Equals((value ?? "").Trim(), "Control", StringComparison.OrdinalIgnoreCase)) return "Ctrl";
            Plugin.Logger.LogWarning($"Invalid ToggleModifier '{value}' (allowed: None, Ctrl, Alt, Shift); using Ctrl.");
            return "Ctrl";
        }
    }
}
