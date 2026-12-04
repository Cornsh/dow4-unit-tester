using System;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Factions;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Game calls for the selection overlay.
    /// Main thread: KingArt.UI.VisualOverlayLayer.SelectionManager (static ISelectionManager) .CurrentlySelectedEntities
    /// (ReadonlyList&lt;int&gt;: Count, indexer), Deselect(int), Game.RemoveUnit (via GameBridge).
    /// Simulation thread (AiControl.RunOnSim): Battle.UnitSystem.TryGetUnitInfo(int, out UnitId, out string),
    /// Battle.VeterancySystem.HasVeterancy(int, out VeterancyId) / TryGetLevel(VeterancyId, out int, out int) / SetToLevel(int, int),
    /// Battle.BattleParticipantSystem.TryGetBattleSlotId(int, out BattleSlotId),
    /// new ChangeBattleSlotAction(int, BattleSlotId, bool, bool, bool).Execute().
    /// Sim results are published as an immutable snapshot (atomic reference swap) that OnGUI reads.
    /// </summary>
    internal static class SelectionBridge
    {
        internal sealed class UnitInfo
        {
            public int EntityId;
            public string Identifier;
            public bool HasVeterancy;
            public int Level;
            public int MaxLevel;
            public int Slot;
        }

        internal sealed class Snapshot
        {
            public static readonly Snapshot Empty = new Snapshot(Array.Empty<int>(), new List<UnitInfo>());
            public readonly int[] SelectionIds;    // the selection this info was computed for
            public readonly List<UnitInfo> Units;  // only entities that are units
            public Snapshot(int[] ids, List<UnitInfo> units) { SelectionIds = ids; Units = units; }
        }

        private static volatile Snapshot _current = Snapshot.Empty;
        private static int[] _lastIds = Array.Empty<int>();
        private static float _nextRefreshAt;
        private static bool _queryQueued;
        private static bool _selectionFailureLogged;
        private static readonly object _statusLock = new object();
        private static string _status = "";

        internal static Snapshot Current => _current;

        internal static string Status
        {
            get { lock (_statusLock) return _status; }
            set { lock (_statusLock) { _status = value ?? ""; _statusAtMs = Environment.TickCount64; } }
        }

        private static long _statusAtMs;
        /// <summary>Seconds since the status was last set.</summary>
        internal static float StatusAge { get { lock (_statusLock) return (Environment.TickCount64 - _statusAtMs) / 1000f; } }

        // ---- Faction per slot (BattleParticipantSystem.GetFaction(BattleSlotId), sim thread), refreshed every 2 s ----
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, KingArt.BattleLib.Config.Faction> _factions
            = new System.Collections.Concurrent.ConcurrentDictionary<int, KingArt.BattleLib.Config.Faction>();
        private static float _nextFactionAt;
        private static bool _factionFailureLogged;

        /// <summary>Player-facing faction name of a slot, or null if not known (yet).</summary>
        internal static string FactionName(int slot)
        {
            if (slot <= 0 || !_factions.TryGetValue(slot, out var f)) return null;
            switch (f)
            {
                case KingArt.BattleLib.Config.Faction.SpaceMarine: return "Space Marines";
                case KingArt.BattleLib.Config.Faction.Ork: return "Orks";
                case KingArt.BattleLib.Config.Faction.Necron: return "Necrons";
                case KingArt.BattleLib.Config.Faction.AdeptusMechanicus: return "Adeptus Mechanicus";
                case KingArt.BattleLib.Config.Faction.ImperialGuard: return "Imperial Guard";
                default: return null;
            }
        }

        private static void TickFactions(float now)
        {
            if (now < _nextFactionAt || !GameBridge.IsTesterAllowed) return;
            _nextFactionAt = now + 2f;
            var slot = GameBridge.LocalSlot;
            if (slot <= 0) return;
            AiControl.RunOnSim(() =>
            {
                try
                {
                    var p = Battle.BattleParticipantSystem;
                    if (p != null) _factions[slot] = p.GetFaction((BattleSlotId)slot);
                }
                catch (Exception ex)
                {
                    if (!_factionFailureLogged) { _factionFailureLogged = true; Plugin.Logger.LogWarning($"GetFaction({slot}) failed: {ex.Message}"); }
                }
            });
        }

        /// <summary>Main thread, every frame: poll the selection and queue a sim refresh on change or every 0.5 s.</summary>
        internal static void Tick(float now)
        {
            TickFactions(now);
            var ids = ReadSelection();
            var changed = !Same(ids, _lastIds);
            if (changed)
            {
                _lastIds = ids;
                if (ids.Length == 0) _current = Snapshot.Empty;
            }
            if (ids.Length == 0) return;
            if ((changed || now >= _nextRefreshAt) && !_queryQueued)
            {
                _nextRefreshAt = now + 0.5f;
                QueueRefresh(ids);
            }
        }

        private static int[] ReadSelection()
        {
            try
            {
                if (!GameBridge.IsTesterAllowed) return Array.Empty<int>();
                var mgr = KingArt.UI.VisualOverlayLayer.SelectionManager;
                if (mgr == null) return Array.Empty<int>();
                var list = mgr.CurrentlySelectedEntities;
                if (list == null) return Array.Empty<int>();
                var n = list.Count;
                if (n <= 0) return Array.Empty<int>();
                var ids = new int[n];
                for (var i = 0; i < n; i++) ids[i] = list[i];
                return ids;
            }
            catch (Exception ex)
            {
                if (!_selectionFailureLogged) { _selectionFailureLogged = true; Plugin.Logger.LogWarning($"Selection read failed: {ex.Message}"); }
                return Array.Empty<int>();
            }
        }

        private static void QueueRefresh(int[] ids)
        {
            _queryQueued = true;
            AiControl.RunOnSim(() =>
            {
                try { _current = new Snapshot(ids, QueryOnSim(ids)); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Selection info failed: {ex.Message}"); }
                finally { _queryQueued = false; }
            });
        }

        /// <summary>Simulation thread.</summary>
        private static List<UnitInfo> QueryOnSim(int[] ids)
        {
            var result = new List<UnitInfo>();
            var units = Battle.UnitSystem;
            var vet = Battle.VeterancySystem;
            var participants = Battle.BattleParticipantSystem;
            if (units == null) return result;
            foreach (var id in ids)
            {
                try
                {
                    if (!units.TryGetUnitInfo(id, out _, out var identifier)) continue;   // not a unit (structure, ...)
                    var info = new UnitInfo { EntityId = id, Identifier = identifier };
                    if (vet != null && vet.HasVeterancy(id, out var vetId) && vet.TryGetLevel(vetId, out var level, out var max))
                    {
                        info.HasVeterancy = true; info.Level = level; info.MaxLevel = max;
                    }
                    if (participants != null && participants.TryGetBattleSlotId(id, out var slot)) info.Slot = (int)slot;
                    result.Add(info);
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Selection info for {id} failed: {ex.Message}"); }
            }
            return result;
        }

        /// <summary>Veterancy ±1 for every selected unit, clamped to [0, maxLevel]; then refresh.</summary>
        internal static void ChangeVeterancy(IReadOnlyList<int> entityIds, int delta)
        {
            var ids = new List<int>(entityIds);
            AiControl.RunOnSim(() =>
            {
                var changed = 0;
                try
                {
                    var vet = Battle.VeterancySystem;
                    foreach (var id in ids)
                    {
                        try
                        {
                            if (!vet.HasVeterancy(id, out var vetId) || !vet.TryGetLevel(vetId, out var level, out var max)) continue;
                            var target = Math.Clamp(level + delta, 0, max);
                            if (target == level) continue;
                            vet.SetToLevel(id, target);
                            changed++;
                        }
                        catch (Exception ex) { Plugin.Logger.LogWarning($"SetToLevel {id} failed: {ex.Message}"); }
                    }
                    Status = changed == 0 ? "Veterancy unchanged (limit reached)" : $"Veterancy {(delta > 0 ? "+1" : "-1")} for {Plural(changed)}";
                    var all = _lastIds;
                    _current = new Snapshot(all, QueryOnSim(all));
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Veterancy change failed: {ex.Message}"); }
            });
        }

        /// <summary>Move every selected unit to the other test slot (relative to its current owner).</summary>
        internal static void SwapOwner(IReadOnlyList<int> entityIds, int slotA, int slotB)
        {
            var ids = new List<int>(entityIds);
            AiControl.RunOnSim(() =>
            {
                var moved = 0;
                var target = 0;
                try
                {
                    var participants = Battle.BattleParticipantSystem;
                    foreach (var id in ids)
                    {
                        try
                        {
                            if (!participants.TryGetBattleSlotId(id, out var current)) continue;
                            var to = (int)current == slotA ? slotB : (int)current == slotB ? slotA : 0;
                            if (to <= 0) continue;
                            new KingArt.BattleLib.Control.Actions.ChangeBattleSlotAction(id, (BattleSlotId)to, false, true, false).Execute();
                            moved++;
                            target = to;
                            Plugin.Logger.LogInfo($"ChangeBattleSlot entity {id}: slot {(int)current} -> {to}");
                        }
                        catch (Exception ex) { Plugin.Logger.LogWarning($"ChangeBattleSlot {id} failed: {ex.Message}"); }
                    }
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Swap owner failed: {ex.Message}"); }
                Status = moved == 0 ? "No unit moved" : $"Moved {Plural(moved)} to slot {target}";
            });
            Deselect(ids);   // the player can no longer command them
        }

        /// <summary>Main thread: ISelectionManager.Deselect(entityId) for each id.</summary>
        internal static void Deselect(IReadOnlyList<int> entityIds)
        {
            try
            {
                var mgr = KingArt.UI.VisualOverlayLayer.SelectionManager;
                if (mgr == null) return;
                foreach (var id in entityIds) mgr.Deselect(id);
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Deselect failed: {ex.Message}"); }
        }

        /// <summary>Main thread: Game.RemoveUnit for each id.</summary>
        internal static void Delete(IReadOnlyList<int> entityIds)
        {
            foreach (var id in entityIds) GameBridge.RemoveUnit(id);
            Status = $"Deleted {Plural(entityIds.Count)}";
        }

        internal static string Plural(int n) => n == 1 ? "1 unit" : $"{n} units";

        private static bool Same(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
