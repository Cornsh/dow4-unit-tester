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
    /// ChangeBattleSlotAction(int, BattleSlotId, bool, bool, bool) queued via Battle.Actions.Add(IAction) (game path),
    /// Battle.UpgradeSystem.GetUpgradeSlots / TryGetEntityUpgrades (upgrade options per unit: UpgradeBridge), Battle.SpatialSystem.TryGetPositionAndDirection(int, out, out),
    /// Battle.CombatSystem.TryGetDamageModelId / GetHealthRatio.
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
            public List<UpgradeOptionInfo> Upgrades;   // UpgradeBridge.QueryOnSim; empty if the unit has no upgrade slots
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
            while (_mainThread.TryDequeue(out var work))
            {
                try { work(); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"SelectionBridge main-thread work failed: {ex.Message}"); }
            }
            PendingSpawns.Tick();
            UpgradeBridge.Tick(now);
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

        private static int _lastEnemySelection = -1;

        private static int[] ReadSelection()
        {
            try
            {
                if (!GameBridge.IsTesterAllowed) return Array.Empty<int>();
                var mgr = KingArt.UI.VisualOverlayLayer.SelectionManager;
                if (mgr == null) return Array.Empty<int>();
                var list = mgr.CurrentlySelectedEntities;
                var n = list == null ? 0 : list.Count;
                // Clicking an enemy squad does not add it to CurrentlySelectedEntities: the game keeps it as
                // ISelectionManager.MainEnemySelection (single entity id). Shown when none of the player's own units is selected.
                var enemy = -1;
                try { enemy = mgr.MainEnemySelection; } catch { }
                if (enemy != _lastEnemySelection)
                {
                    _lastEnemySelection = enemy;
                    Plugin.Logger.LogInfo($"MainEnemySelection = {enemy} (own selection: {n})");
                }
                if (n <= 0) return enemy > 0 ? new[] { enemy } : Array.Empty<int>();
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
                    info.Upgrades = info.Slot > 0 ? UpgradeBridge.QueryOnSim(id, info.Slot) : new List<UpgradeOptionInfo>();
                    result.Add(info);
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Selection info for {id} failed: {ex.Message}"); }
            }
            return result;
        }

        /// <summary>Simulation thread: recompute the snapshot for the current selection now (after an action).</summary>
        internal static void RefreshOnSim()
        {
            try { var all = _lastIds; _current = new Snapshot(all, QueryOnSim(all)); }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Selection refresh failed: {ex.Message}"); }
        }

        /// <summary>Any thread: run work on the main thread at the next <see cref="Tick"/>.</summary>
        internal static void PostToMain(Action work) => _mainThread.Enqueue(work);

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

        // ---- Swap owner ----
        //
        // Evidence (GameAssembly.dll static analysis):
        // - Every game caller of ChangeBattleSlotAction (SwitchEntityBattleSlotScriptingAction.Execute, Conquerable.AssignToBattleSlot,
        //   ManableStructureState.UpdateBattleSlotId/LeaveStructure, ReplaceStructureActionConfigSimulationData.Execute) queues it with
        //   Battle.Actions.Add(IAction); Battle.ComputeTick runs ActionLauncher.PerformAll<ChangeBattleSlotAction> in its action phase.
        //   Nobody calls Execute() directly from inside another system.
        // - UpgradeSystem.HandleBattleSlotChanged (UpgradeSystem.Plan, same tick) unregisters the entity's per-option conditions
        //   models (ConditionSystem.RemoveConditionsModel) and registers new ones for the new slot. The view's
        //   EntityUpgradesActor.HandleBattleSlotChangedMessage -> RefreshUpdateOptions -> EntityUpgradeSlotActor.SyncWithSimulation
        //   then NextTicks the cached UpgradeOptionActors of the OLD slot, whose ConditionsActor points at a removed model ->
        //   "ConditionsModelId ... is not active" -> battle disposed. That path does not depend on when the action runs, so units
        //   with upgrade slots are respawned on the other slot instead (Auto). Queue/Direct remain selectable for tests.

        internal enum SwapMode { Auto, Queue, Direct, Respawn }

        internal static bool TryParseSwapMode(string s, out SwapMode mode) => Enum.TryParse(s ?? "auto", true, out mode);

        /// <summary>Main-thread work produced on the sim thread (respawns, deselects); drained in <see cref="Tick"/>.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentQueue<Action> _mainThread = new System.Collections.Concurrent.ConcurrentQueue<Action>();

        /// <summary>Move every selected unit to the other test slot (relative to its current owner).</summary>
        internal static void SwapOwner(IReadOnlyList<int> entityIds, int slotA, int slotB, SwapMode mode = SwapMode.Auto)
        {
            if (GameBridge.IsMultiplayerGame) return;
            var ids = new List<int>(entityIds);
            AiControl.RunOnSim(() => SwapOnSim(ids, slotA, slotB, mode));
            Deselect(ids);   // the player can no longer command them
        }

        /// <summary>Command file: swap every active unit with this identifier that belongs to slot A or B.</summary>
        internal static void SwapOwnerByIdentifier(string identifier, int slotA, int slotB, SwapMode mode)
        {
            if (GameBridge.IsMultiplayerGame) return;
            AiControl.RunOnSim(() =>
            {
                var ids = new List<int>();
                try
                {
                    var units = Battle.UnitSystem;
                    var unitIds = units.GetUnitIds();
                    var n = unitIds?.Count ?? 0;
                    for (var i = 0; i < n; i++)
                    {
                        var unitId = unitIds[i];
                        if (!units.IsUnitActive(unitId)) continue;
                        units.GetUnitInfo(unitId, out var entityId, out var ident, out var slot);
                        if ((int)slot != slotA && (int)slot != slotB) continue;
                        if (string.Equals(ident, identifier, StringComparison.OrdinalIgnoreCase)) ids.Add(entityId);
                    }
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"swapowner: unit lookup for '{identifier}' failed: {ex.Message}"); }
                Plugin.Logger.LogInfo($"swapowner id={identifier}: {ids.Count} unit(s) in slots {slotA}/{slotB}: [{string.Join(",", ids)}]");
                if (ids.Count == 0) { Status = $"No {identifier} in slots {slotA}/{slotB}"; return; }
                SwapOnSim(ids, slotA, slotB, mode);
                _mainThread.Enqueue(() => Deselect(ids));
            });
        }

        /// <summary>Simulation thread.</summary>
        private static void SwapOnSim(List<int> ids, int slotA, int slotB, SwapMode mode)
        {
            var moved = 0;
            var respawned = 0;
            var target = 0;
            try
            {
                var participants = Battle.BattleParticipantSystem;
                foreach (var id in ids)
                {
                    try
                    {
                        if (!participants.TryGetBattleSlotId(id, out var current)) { Plugin.Logger.LogInfo($"Swap owner: entity {id} has no battle slot, skipped"); continue; }
                        var to = (int)current == slotA ? slotB : (int)current == slotB ? slotA : 0;
                        if (to <= 0) { Plugin.Logger.LogInfo($"Swap owner: entity {id} is in slot {(int)current}, not {slotA}/{slotB}, skipped"); continue; }
                        CountUpgrades(id, out var upgradeSlots, out var conditionModels, out var installed);
                        var reinstall = UpgradeBridge.InstalledOnSim(id);
                        var m = mode == SwapMode.Auto ? (upgradeSlots > 0 ? SwapMode.Respawn : SwapMode.Queue) : mode;
                        Plugin.Logger.LogInfo($"Swap owner entity {id}: slot {(int)current} -> {to}, mode {mode} -> {m} " +
                                              $"(upgrade slots {upgradeSlots}, upgrade conditions models {conditionModels}, installed [{installed}])");
                        switch (m)
                        {
                            case SwapMode.Respawn:
                                if (PlanRespawn(id, (int)current, to, installed, reinstall)) { respawned++; target = to; }
                                break;
                            case SwapMode.Direct:
                                // Old behaviour, crashes the view for units with upgrade conditions. Kept to reproduce the crash.
                                new KingArt.BattleLib.Control.Actions.ChangeBattleSlotAction(id, (BattleSlotId)to, false, true, false).Execute();
                                Plugin.Logger.LogInfo($"ChangeBattleSlot entity {id}: slot {(int)current} -> {to} (direct Execute)");
                                moved++; target = to;
                                break;
                            default:
                                // The game's own path: queue on Battle.Actions, executed in Battle.ComputeTick's action phase.
                                var action = new KingArt.BattleLib.Control.Actions.ChangeBattleSlotAction(id, (BattleSlotId)to, false, true, false);
                                var asAction = action.TryCast<KingArt.BattleLib.Control.IAction>() ?? new KingArt.BattleLib.Control.IAction(action.Pointer);
                                Battle.Actions.Add(asAction);
                                Plugin.Logger.LogInfo($"ChangeBattleSlot entity {id}: slot {(int)current} -> {to} (queued on Battle.Actions)");
                                moved++; target = to;
                                break;
                        }
                    }
                    catch (Exception ex) { Plugin.Logger.LogWarning($"Swap owner {id} failed: {ex.Message}"); }
                }
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Swap owner failed: {ex.Message}"); }
            var total = moved + respawned;
            Status = total == 0 ? "No unit moved"
                : $"Moved {Plural(total)} to slot {target}" + (respawned > 0 ? $" ({respawned} respawned)" : "");
        }

        /// <summary>Simulation thread: UpgradeSystem.GetUpgradeSlots / TryGetEntityUpgrades(...).UpgradeOptionIdToConditionId.</summary>
        private static void CountUpgrades(int id, out int slots, out int conditionModels, out string installed)
        {
            slots = 0; conditionModels = 0; installed = "";
            var upgrades = Battle.UpgradeSystem;
            if (upgrades == null) return;
            try
            {
                var arr = upgrades.GetUpgradeSlots(id);
                if (arr != null)
                {
                    slots = arr.Length;
                    var names = new List<string>();
                    for (var k = 0; k < arr.Length; k++)
                    {
                        var us = arr[k];
                        if (us != null && us.SlotState == KingArt.BattleLib.Public.Upgrades.UpgradeSlotState.Installed)
                            names.Add(us._installedUpgradeIdentifier + (us.WasPreInstalled ? "(pre)" : ""));
                    }
                    installed = string.Join(",", names);
                }
                if (upgrades.TryGetEntityUpgrades(id, out var eu) && eu?.UpgradeOptionIdToConditionId != null)
                    conditionModels = eu.UpgradeOptionIdToConditionId.Count;
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Upgrade info for {id} failed: {ex.Message}"); }
        }

        /// <summary>
        /// Simulation thread: read identifier, position/direction, health ratio and veterancy, then queue the main-thread
        /// spawn on the new slot + removal of the old entity. Installed (not pre-installed) upgrades are reinstalled on the new entity
        /// with UpgradeSystem.StartInstantUpgrade once PendingSpawns confirms its id (UpgradeBridge.ReinstallAfterRespawn, logged).
        /// </summary>
        private static bool PlanRespawn(int id, int from, int to, string installed, List<string> reinstall)
        {
            if (!Battle.UnitSystem.TryGetUnitInfo(id, out _, out var identifier) || string.IsNullOrEmpty(identifier))
            {
                Plugin.Logger.LogWarning($"Respawn {id}: not a unit, left unchanged");
                return false;
            }
            if (!Battle.SpatialSystem.TryGetPositionAndDirection(id, out var pos, out var dir))
            {
                Plugin.Logger.LogWarning($"Respawn {id} ({identifier}): no position from SpatialSystem, left unchanged");
                return false;
            }
            var health = 1f;
            var combat = Battle.CombatSystem;
            if (combat != null && combat.TryGetDamageModelId(id, out var dm))
                health = combat.GetHealthRatio(dm, KingArt.BattleLib.Combat.UnitAttachmentTargeting.Both);
            var level = 0;
            var vet = Battle.VeterancySystem;
            if (vet != null && vet.HasVeterancy(id, out var vetId) && vet.TryGetLevel(vetId, out var l, out _)) level = l;
            var direction = dir.X == 0f && dir.Y == 0f ? 0f : (float)Math.Atan2(dir.Y, dir.X);
            float x = pos.X, y = pos.Y;
            var hp = Math.Clamp(health, 0.05f, 1f);
            Plugin.Logger.LogInfo($"Respawn plan {id} '{identifier}': slot {from} -> {to}, pos ({x:F1},{y:F1}) dir {direction:F2}, " +
                                  $"health {health:F3}, vet {level}; installed [{installed}], to reinstall [{string.Join(",", reinstall)}]");
            _mainThread.Enqueue(() =>
            {
                // Spawn first: if it fails the original unit stays.
                if (!GameBridge.SpawnUnit(identifier, to, x, y, direction, hp))
                {
                    Plugin.Logger.LogWarning($"Respawn {id}: spawn on slot {to} failed, original unit kept");
                    return;
                }
                PendingSpawns.Add(to, level, $"{identifier} (respawn of {id})",
                    reinstall.Count > 0 ? newId => UpgradeBridge.ReinstallAfterRespawn(newId, to, reinstall, id) : (Action<int>)null);
                GameBridge.RemoveUnit(id);
                Plugin.Logger.LogInfo($"Respawn {id}: spawned '{identifier}' on slot {to}, removed old entity");
            });
            return true;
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
