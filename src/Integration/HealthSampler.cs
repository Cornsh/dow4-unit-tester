using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Reads current and max health of tracked unit entities on the simulation thread (called from the
    /// AISystem.Prepare postfix): Battle.CombatSystem.TryGetDamageModelId(entityId, out id), then
    /// GetHealthRatio(id) and GetMaxHealth(id). Health = ratio x max. Results are published to a concurrent snapshot
    /// for the main thread. A unit whose damage model is gone reads as 0 health.
    /// </summary>
    internal static class HealthSampler
    {
        internal readonly struct Sample
        {
            public readonly float Health, MaxHealth;
            public Sample(float health, float max) { Health = health; MaxHealth = max; }
        }

        private static readonly ConcurrentDictionary<int, byte> _watch = new ConcurrentDictionary<int, byte>();
        private static readonly ConcurrentDictionary<int, Sample> _latest = new ConcurrentDictionary<int, Sample>();
        private static bool _errorLogged;
        private static float _nextLog;
        private static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        internal static void Watch(int entityId) => _watch[entityId] = 0;
        internal static void Unwatch(int entityId) { _watch.TryRemove(entityId, out _); }
        internal static bool TryGet(int entityId, out Sample s) => _latest.TryGetValue(entityId, out s);

        /// <summary>Simulation thread only.</summary>
        internal static void SampleOnSimThread()
        {
            if (_watch.IsEmpty) return;
            try
            {
                var combat = Battle.CombatSystem;
                if (combat == null) return;
                var now = (float)_clock.Elapsed.TotalSeconds;
                var log = now >= _nextLog;
                if (log) _nextLog = now + 5f;
                foreach (var id in _watch.Keys)
                {
                    var found = combat.TryGetDamageModelId(id, out var dm);
                    if (log) Plugin.Logger.LogInfo(found
                        ? $"HP sample {id}: ratio {combat.GetHealthRatio(dm, UnitAttachmentTargeting.Both):F3} max {combat.GetMaxHealth(dm, UnitAttachmentTargeting.Both):F0} dead {combat.IsDead(dm, UnitAttachmentTargeting.Both)}"
                        : $"HP sample {id}: no damage model");
                    if (found)
                        _latest[id] = new Sample(combat.GetHealthRatio(dm, UnitAttachmentTargeting.Both) * combat.GetMaxHealth(dm, UnitAttachmentTargeting.Both),
                                                 combat.GetMaxHealth(dm, UnitAttachmentTargeting.Both));
                    else if (_latest.TryGetValue(id, out var last))
                        _latest[id] = new Sample(0f, last.MaxHealth);
                }
            }
            catch (Exception ex)
            {
                if (!_errorLogged) { _errorLogged = true; Plugin.Logger.LogError($"Health sampling failed: {ex}"); }
            }
        }

        /// <summary>Sum of latest health and max health over the given entities (main thread).</summary>
        internal static (float health, float max, int known) Sum(IEnumerable<int> ids)
        {
            float h = 0, m = 0; var n = 0;
            foreach (var id in ids)
                if (_latest.TryGetValue(id, out var s)) { h += s.Health; m += s.MaxHealth; n++; }
            return (h, m, n);
        }
    }
}
