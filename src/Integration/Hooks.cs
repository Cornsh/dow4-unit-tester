using System;
using HarmonyLib;
using KingArt.GameLib;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Update/OnGUI hooks follow DoW4-debug-UI (ApplicationUpdateBehaviour postfixes), which avoids
    /// injecting a custom MonoBehaviour (reported to crash coreclr). Game.Update is hooked only to
    /// capture the live KingArt.GameLib.Game instance.
    /// </summary>
    internal static class Hooks
    {
        internal static void Install(Harmony harmony)
        {
            var behaviour = FindType("KingArt.GameCore.Internal.ApplicationUpdater.ApplicationUpdateBehaviour");
            if (behaviour == null)
            {
                Plugin.Logger.LogError("ApplicationUpdateBehaviour not found; UI hooks not installed.");
            }
            else
            {
                Patch(harmony, behaviour, "Update", nameof(UpdatePostfix));
                Patch(harmony, behaviour, "OnGUI", nameof(OnGuiPostfix));
            }

            // Game.Update alone never fired during a skirmish (2026-12-02 test), so several candidates are
            // hooked; the log line "Captured ... via X" shows which one works.
            Patch(harmony, typeof(Game), "Update", nameof(GameUpdatePostfix));
            Patch(harmony, typeof(Game), "ProcessTickTime", nameof(GameTickPostfix));
            Patch(harmony, typeof(Game), "InvokeOnNextTick", nameof(GameNextTickPostfix));
            PatchGetter(harmony, typeof(Game), nameof(Game.IsBattleRunning), nameof(GameBattleRunningPostfix));
            PatchGetter(harmony, typeof(Game), nameof(Game.LocalPlayerId), nameof(GameLocalPlayerPostfix));

            // The game treats the selection overlay like its own UI: clicks on it do not deselect or issue orders.
            OverUiHooked = PatchGetter(harmony, typeof(KingArt.Input.PickingSystem), nameof(KingArt.Input.PickingSystem.OverUI), nameof(OverUiPostfix));
        }

        /// <summary>True when the PickingSystem.OverUI postfix is installed (otherwise the overlay falls back to disabling input on hover).</summary>
        internal static bool OverUiHooked { get; private set; }

        private static bool PatchGetter(Harmony harmony, Type type, string property, string postfix)
        {
            try
            {
                var target = AccessTools.PropertyGetter(type, property);
                if (target == null)
                {
                    Plugin.Logger.LogError($"{type.FullName}.{property} getter not found.");
                    return false;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(Hooks), postfix));
                Plugin.Logger.LogInfo($"Hooked {type.FullName}.get_{property}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"Failed to hook {type.FullName}.get_{property}: {ex}");
                return false;
            }
        }

        private static void OverUiPostfix(ref bool __result)
        {
            if (UI.OverlayHover.Any && !GameBridge.IsMultiplayerGame) __result = true;
        }

        private static void Patch(Harmony harmony, Type type, string method, string postfix)
        {
            try
            {
                var target = AccessTools.Method(type, method);
                if (target == null)
                {
                    Plugin.Logger.LogError($"{type.FullName}.{method} not found.");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(Hooks), postfix));
                Plugin.Logger.LogInfo($"Hooked {type.FullName}.{method}");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"Failed to hook {type.FullName}.{method}: {ex}");
            }
        }

        private static Type FindType(string fullName)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(fullName, false);
                if (type != null) return type;
            }
            return null;
        }

        private static void UpdatePostfix()
        {
            try { UI.TesterWindow.Instance.Update(); }
            catch (Exception ex) { Plugin.Logger.LogError($"Update: {ex}"); }
        }

        private static void OnGuiPostfix()
        {
            try { UI.TesterWindow.Instance.Draw(); }
            catch (Exception ex) { Plugin.Logger.LogError($"OnGUI: {ex}"); }
        }

        private static void GameUpdatePostfix(Game __instance) => GameBridge.Capture(__instance, "Game.Update");
        private static void GameTickPostfix(Game __instance) => GameBridge.Capture(__instance, "Game.ProcessTickTime");
        private static void GameNextTickPostfix(Game __instance) => GameBridge.Capture(__instance, "Game.InvokeOnNextTick");
        private static void GameBattleRunningPostfix(Game __instance) => GameBridge.Capture(__instance, "Game.get_IsBattleRunning");
        private static void GameLocalPlayerPostfix(Game __instance) => GameBridge.Capture(__instance, "Game.get_LocalPlayerId");
    }
}
