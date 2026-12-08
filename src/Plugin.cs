using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace DOW4UnitTester
{
    internal static class PluginInfo
    {
        public const string Guid = "com.local.dow4.unittester";
        public const string Name = "DOW4UnitTester";
        public const string Version = "0.1.2";
    }

    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource Logger;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> ToggleKey;
        internal static ConfigEntry<string> ToggleModifier;
        internal static ConfigEntry<string> SwapSidesKey;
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
        internal static ConfigEntry<bool> ArmyValueAlwaysVisible;
        internal static ConfigEntry<bool> SidePanelAlwaysVisible;
        internal static ConfigEntry<bool> SpawnCollapsed;
        internal static ConfigEntry<bool> SettingsCollapsed;
        internal static ConfigEntry<bool> ArmyCollapsed;
        internal static ConfigEntry<bool> SideCollapsed;
        internal static ConfigEntry<bool> ExclusivePanels;
        internal static ConfigEntry<bool> ShowSelectionOverlay;
        internal static ConfigEntry<bool> SpawnSectionsHorizontal;
        internal static ConfigEntry<bool> ShowToggleBar;
        internal static ConfigEntry<float> ColumnWidth;
        internal static ConfigEntry<float> SpawnHeight;
        internal static ConfigEntry<bool> SelectionCollapsed;

        public override void Load()
        {
            Logger = Log;
            Bootstrap.Start(Log, Config);
        }

        public override bool Unload()
        {
            Bootstrap.Stop();
            return true;
        }
    }
}
