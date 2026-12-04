using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;

namespace DOW4UnitTester.Simulation
{
    internal sealed class RemovalEvent
    {
        public int EntityId;
        public int TopEntityId;
        public EntityType Type;
        public int Slot;
        public string RemovalType;
        public float Time;
    }

    /// <summary>
    /// Entity removals via a postfix on KingArt.BattleLib.Factions.BattleParticipantSystem.OnEntityRemoved(EntityRemovedMessage)
    /// (this system decides victory, so it runs in every skirmish). Unit-type removals mark tracked units dead;
    /// Model-type removals whose TopEntityId is a tracked unit count as lost models.
    /// </summary>
    internal static class BattleMonitor
    {
        private static readonly ConcurrentQueue<RemovalEvent> _incoming = new ConcurrentQueue<RemovalEvent>();
        private static volatile float _now;

        internal static event Action<RemovalEvent> Removed;

        internal static void Install(Harmony harmony)
        {
            try
            {
                var target = AccessTools.Method(typeof(BattleParticipantSystem), "OnEntityRemoved");
                if (target == null) { Plugin.Logger.LogError("BattleParticipantSystem.OnEntityRemoved not found."); return; }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(BattleMonitor), nameof(Postfix)));
                Plugin.Logger.LogInfo("Hooked BattleParticipantSystem.OnEntityRemoved.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"BattleMonitor hook failed: {ex}");
            }
        }

        private static void Postfix(EntityRemovedMessage message)
        {
            try
            {
                if (message == null) return;
                _incoming.Enqueue(new RemovalEvent
                {
                    EntityId = message.EntityId,
                    TopEntityId = message.TopEntityId,
                    Type = message.EntityType,
                    Slot = (int)message.BattleSlotId,
                    RemovalType = message.RemovalType.ToString(),
                    Time = _now
                });
            }
            catch { /* never throw into game code */ }
        }

        /// <summary>Main thread. Time is UnityEngine.Time.time (scaled game time) when the event is drained.</summary>
        internal static void Drain(float time)
        {
            _now = time;
            while (_incoming.TryDequeue(out var e))
            {
                e.Time = time;
                Removed?.Invoke(e);
            }
        }
    }
}
