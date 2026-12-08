using System.Collections.Generic;
using System.Diagnostics;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Main thread. Spawns requested outside the Spawn panel (command file "spawn", swap-owner respawns) wait here until
    /// SpawnTracker confirms the entity id (index in SpawnTracker.Get(slot), same scheme as TesterWindow's single spawns),
    /// then get their veterancy. Every confirmation/timeout is logged so command-file runs can be followed in LogOutput.log.
    /// Limitation: if the Spawn panel spawns on the same slot in the same moment, the index guess can pick the other unit.
    /// </summary>
    internal static class PendingSpawns
    {
        private sealed class Entry
        {
            public int Slot, Index, Veterancy;
            public string Name;
            public double Deadline;
            public System.Action<int> OnConfirmed;
        }

        private static readonly List<Entry> _entries = new List<Entry>();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();

        /// <param name="onConfirmed">Optional, main thread: called with the confirmed entity id (after veterancy was queued).</param>
        internal static void Add(int slot, int veterancy, string name, System.Action<int> onConfirmed = null)
        {
            var index = Simulation.SpawnTracker.Get(slot).Count;
            foreach (var e in _entries) if (e.Slot == slot) index++;
            _entries.Add(new Entry { Slot = slot, Index = index, Veterancy = veterancy, Name = name, OnConfirmed = onConfirmed, Deadline = _clock.Elapsed.TotalSeconds + 5.0 });
        }

        internal static void Tick()
        {
            if (_entries.Count == 0) return;
            var now = _clock.Elapsed.TotalSeconds;
            for (var i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                var tracked = Simulation.SpawnTracker.Get(e.Slot);
                if (tracked.Count > e.Index)
                {
                    var entityId = tracked[e.Index];
                    Plugin.Logger.LogInfo($"Spawn confirmed: {e.Name} -> entity {entityId} (slot {e.Slot})" + (e.Veterancy > 0 ? $", veterancy {e.Veterancy}" : ""));
                    if (e.Veterancy > 0) GameBridge.SetVeterancy(entityId, e.Veterancy);
                    if (e.OnConfirmed != null)
                    {
                        try { e.OnConfirmed(entityId); }
                        catch (System.Exception ex) { Plugin.Logger.LogWarning($"Spawn confirmed callback for {e.Name} failed: {ex.Message}"); }
                    }
                }
                else if (now > e.Deadline)
                    Plugin.Logger.LogWarning($"Spawn of {e.Name} (slot {e.Slot}) not confirmed within 5 s" + (e.Veterancy > 0 ? "; veterancy not applied." : ".") + (e.OnConfirmed != null ? " Follow-up (upgrade reinstall) skipped." : ""));
                else continue;
                _entries.RemoveAt(i--);
            }
        }
    }
}
