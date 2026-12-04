using System;
using System.Collections.Concurrent;
using HarmonyLib;
using KingArt.BattleLib.AI;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Factions;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Skirmish AI control. Operations are queued from the main thread and executed in a postfix on
    /// KingArt.BattleLib.AI.AISystem.Prepare(int tick), i.e. on the simulation thread at a known point in the tick.
    /// Uses AISystem.LateDisableAi/LateEnableAi(slot[, difficulty]) and LockUnit(entityId, slot).
    /// Whether LockUnit removes a unit from AI control is an ASSUMPTION based on its name; verified only by observation.
    /// </summary>
    internal static class AiControl
    {
        private static readonly ConcurrentQueue<Action<AISystem>> _ops = new ConcurrentQueue<Action<AISystem>>();
        private static volatile bool _seen;
        private static readonly ConcurrentDictionary<int, bool> _disabled = new ConcurrentDictionary<int, bool>();

        internal static bool Available => _seen;
        internal static bool IsDisabled(int slot) => _disabled.TryGetValue(slot, out var v) && v;

        internal static void Install(Harmony harmony)
        {
            try
            {
                var target = AccessTools.Method(typeof(AISystem), "Prepare");
                if (target == null) { Plugin.Logger.LogError("AISystem.Prepare not found."); return; }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(AiControl), nameof(PreparePostfix)));
                Plugin.Logger.LogInfo("Hooked AISystem.Prepare.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"AiControl hook failed: {ex}");
            }
        }

        /// <summary>Latest simulation tick (from AISystem.Prepare(int tick)).</summary>
        internal static volatile int CurrentTick;

        private static void PreparePostfix(AISystem __instance, int tick)
        {
            CurrentTick = tick;
            if (!_seen) { _seen = true; }
            HealthSampler.SampleOnSimThread();
            while (_ops.TryDequeue(out var op))
            {
                try { op(__instance); }
                catch (Exception ex) { Plugin.Logger.LogError($"AI op failed: {ex}"); }
            }
        }

        /// <summary>Run arbitrary read-only work on the simulation thread at the next AISystem.Prepare.</summary>
        internal static void RunOnSim(Action work) => _ops.Enqueue(_ => work());

        internal static void Disable(int slot)
        {
            _disabled[slot] = true;
            _ops.Enqueue(ai =>
            {
                ai.LateDisableAi((BattleSlotId)slot); Plugin.Logger.LogInfo($"AISystem.LateDisableAi({slot})");
                ai.DisableUpdate((BattleSlotId)slot); Plugin.Logger.LogInfo($"AISystem.DisableUpdate({slot})");
            });
        }

        internal static void Enable(int slot, AIDifficulty difficulty)
        {
            _disabled[slot] = false;
            _ops.Enqueue(ai =>
            {
                ai.LateEnableAi((BattleSlotId)slot, difficulty); Plugin.Logger.LogInfo($"AISystem.LateEnableAi({slot}, {difficulty})");
                ai.EnableUpdate((BattleSlotId)slot); Plugin.Logger.LogInfo($"AISystem.EnableUpdate({slot})");
            });
        }

        internal static void Lock(int entityId, int slot)
        {
            _ops.Enqueue(ai => ai.LockUnit(entityId, (BattleSlotId)slot));
        }
    }
}
