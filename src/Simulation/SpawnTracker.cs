using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;

namespace DOW4UnitTester.Simulation
{
    /// <summary>
    /// Records entity ids of units spawned by this tester. Hooks the constructor of
    /// KingArt.BattleLib.Messages.Public.UnitSpawnedMessage(UnitId unitId, int entityId, BattleSlotId battleSlotId,
    /// EntitySpawnedSource spawnSource, int sourceEntityId) and keeps spawns whose source is Debug (what Game.SpawnUnit
    /// is called with). The message may be built on the simulation thread, so events go through a concurrent queue.
    /// </summary>
    internal static class SpawnTracker
    {
        private static readonly ConcurrentQueue<(int entityId, int slot)> _incoming = new ConcurrentQueue<(int, int)>();
        private static readonly Dictionary<int, List<int>> _bySlot = new Dictionary<int, List<int>>();

        internal static void Install(Harmony harmony)
        {
            // 1) UnitSpawnedMessage 5-arg constructor: hooked fine but never fired in the 2026-12-02 test.
            // 2) StructureTransitSystem.HandleUnitSpawnedMessage(UnitSpawnedMessage): a listener present in skirmish.
            TryPatch(harmony, () => AccessTools.GetDeclaredConstructors(typeof(UnitSpawnedMessage))
                .FirstOrDefault(c => c.GetParameters().Length == 5), nameof(CtorPostfix), "UnitSpawnedMessage..ctor");
            TryPatch(harmony, () => AccessTools.Method(typeof(Assets.Code.Gameplay.StructureTransit.StructureTransitSystem),
                "HandleUnitSpawnedMessage"), nameof(HandlerPostfix), "StructureTransitSystem.HandleUnitSpawnedMessage");
        }

        private static void TryPatch(Harmony harmony, Func<System.Reflection.MethodBase> find, string postfix, string label)
        {
            try
            {
                var target = find();
                if (target == null) { Plugin.Logger.LogError($"{label} not found."); return; }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(SpawnTracker), postfix));
                Plugin.Logger.LogInfo($"Hooked {label}.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"Hook {label} failed: {ex}");
            }
        }

        private static readonly ConcurrentDictionary<int, byte> _seen = new ConcurrentDictionary<int, byte>();

        private static void Record(int entityId, BattleSlotId slot, EntitySpawnedSource source, string via)
        {
            if (source != EntitySpawnedSource.Debug) return;
            if (!_seen.TryAdd(entityId, 0)) return;
            _incoming.Enqueue((entityId, (int)slot));
            if (_firstVia == null) { _firstVia = via; }
        }

        private static string _firstVia;

        private static void CtorPostfix(int entityId, BattleSlotId battleSlotId, EntitySpawnedSource spawnSource)
            => Record(entityId, battleSlotId, spawnSource, "ctor");

        private static void HandlerPostfix(UnitSpawnedMessage msg)
        {
            try
            {
                if (msg == null) return;
                if (msg.SpawnSource == EntitySpawnedSource.Debug)
                    Record(msg.EntityId, msg.BattleSlotId, msg.SpawnSource, "StructureTransitSystem");
                else
                    MaybeReDisable(msg.EntityId, (int)msg.BattleSlotId, msg.SpawnSource);
            }
            catch { /* never throw into game code */ }
        }

        // Safety net: a non-tester spawn (e.g. a unit the AI had already queued in production) on a slot whose AI the
        // user disabled re-issues the disable. Stopwatch, not UnityEngine.Time: this may run on the simulation thread.
        private static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private static readonly ConcurrentDictionary<int, long> _lastReDisableMs = new ConcurrentDictionary<int, long>();
        private const long ReDisableDebounceMs = 2000;

        private static void MaybeReDisable(int entityId, int slot, EntitySpawnedSource source)
        {
            try
            {
                if (!Integration.AiControl.IsDisabled(slot)) return;
                long now = _clock.ElapsedMilliseconds;
                if (_lastReDisableMs.TryGetValue(slot, out var last) && now - last < ReDisableDebounceMs) return;
                _lastReDisableMs[slot] = now;
                Integration.AiControl.Disable(slot); // only queues work for the next AISystem.Prepare
                Plugin.Logger.LogInfo($"Re-disabled AI slot {slot} after non-tester spawn (entity {entityId}, source {source})");
            }
            catch { /* never throw into game code */ }
        }

        /// <summary>Main thread: move queued spawn events into the per-slot lists.</summary>
        internal static void Drain()
        {
            while (_incoming.TryDequeue(out var item))
            {
                if (!_bySlot.TryGetValue(item.slot, out var list)) _bySlot[item.slot] = list = new List<int>();
                list.Add(item.entityId);
                Plugin.Logger.LogInfo($"Tracked spawned unit entity {item.entityId} (slot {item.slot}) via {_firstVia}.");
            }
        }

        internal static IReadOnlyList<int> Get(int slot) =>
            _bySlot.TryGetValue(slot, out var list) ? list : (IReadOnlyList<int>)Array.Empty<int>();

        internal static void Clear(int slot) => _bySlot.Remove(slot);
    }
}
