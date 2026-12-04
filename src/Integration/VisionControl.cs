using System;
using HarmonyLib;
using Assets.Code.Vision;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Fog of war via Assets.Code.Vision.VisionService.ToggleFogOfWar(bool). The instance is taken from
    /// ServiceLocator.GetService&lt;VisionService&gt;() or, as fallback, captured by a postfix on its constructor
    /// (VisionService(Game, EntityService, SpatialService, IUpdateProvider)). Side switching via Game.SwitchBattleSlot.
    /// </summary>
    internal static class VisionControl
    {
        private static VisionService _vision;
        internal static bool FogEnabled { get; private set; } = true;

        internal static void Install(Harmony harmony)
        {
            try
            {
                foreach (var ctor in AccessTools.GetDeclaredConstructors(typeof(VisionService)))
                {
                    if (ctor.GetParameters().Length != 4) continue;
                    harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(VisionControl), nameof(CtorPostfix)));
                    Plugin.Logger.LogInfo("Hooked VisionService constructor.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"VisionService hook failed: {ex.Message}");
            }
        }

        private static void CtorPostfix(VisionService __instance) { _vision = __instance; FogEnabled = true; }

        private static VisionService Resolve()
        {
            if (_vision != null) return _vision;
            try { _vision = KingArt.GameCore.ServiceLocator.GetService<VisionService>(); }
            catch { /* not registered */ }
            return _vision;
        }

        internal static bool SetFog(bool enabled)
        {
            var v = Resolve();
            if (v == null) { Plugin.Logger.LogWarning("VisionService not available; cannot toggle fog of war."); return false; }
            try
            {
                v.ToggleFogOfWar(enabled);
                FogEnabled = enabled;
                Plugin.Logger.LogInfo($"Fog of war {(enabled ? "on" : "off")}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"ToggleFogOfWar failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Game.SwitchBattleSlot(slot): the local player takes control of that slot (offline).</summary>
        internal static bool SwitchControl(int slot)
        {
            var game = GameBridge.Game;
            if (game == null) return false;
            try
            {
                game.SwitchBattleSlot((KingArt.BattleLib.Factions.BattleSlotId)slot);
                Plugin.Logger.LogInfo($"SwitchBattleSlot({slot})");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"SwitchBattleSlot({slot}) failed: {ex.Message}");
                return false;
            }
        }
    }
}
