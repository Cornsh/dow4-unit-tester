using System;
using System.Collections.Generic;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;
using KingArt.Localization.Public;
using KingArt.Localization.Public.Text;

namespace DOW4UnitTester.Integration
{
    /// <summary>One upgrade option of a squad (merged over repeated slots with the same option, e.g. one slot per member).</summary>
    internal sealed class UpgradeOptionInfo
    {
        public string Identifier;
        public int OptionId;           // UpgradeOptionId in the owner's battle slot
        public string SlotTag;
        public int SlotCount;          // slots that offer this option
        public int InstalledCount;     // of those, slots with this option installed
        public bool Upgrading;         // some slot is currently upgrading to this option
        public bool Available;         // in UpgradeSystem.TryGetAvailableUpgradeOptions (conditions met)
        public string Status;          // UpgradeOptionModel.Status (Visible / Hidden / Locked)
        public string LockedReason;
        public Price Price;            // UpgradeSystem.GetUpgradeCost (modified), fallback UpgradeOptionModel.UpgradeCost
        public int TargetSlotId = -1;  // slot a click installs into (free slot preferred)
        public int TargetOccupiedBy = -1;   // option id installed/upgrading in that slot, -1 if free
        public bool FullyInstalled => SlotCount > 0 && InstalledCount >= SlotCount;
    }

    /// <summary>
    /// Upgrades for any squad (own or enemy). Verified in interop (KingArt.BattleLib.Public.dll, KingArt.GameLib.Public.dll,
    /// Dow4.Data.Entities.Standalone.dll, KingArt.scriptableobjects.Public.dll):
    /// Simulation thread (AiControl.RunOnSim), Battle.UpgradeSystem (KingArt.BattleLib.Upgrades.UpgradeSystem):
    ///   GetUpgradeSlots(int) -&gt; EntityUpgradeSlot[] (Id, SlotTag, SlotState, SlottedUpgrade, UpgradeOptions, _installedUpgradeIdentifier, WasPreInstalled),
    ///   GetUpgradeOption(BattleSlotId, UpgradeOptionId) -&gt; UpgradeOptionModel (Identifier, Status, LockedReason, UpgradeCost),
    ///   TryGetAvailableUpgradeOptions(BattleSlotId, int, Il2CppSystem List&lt;UpgradeOptionModel&gt;), GetUpgradeCost(BattleSlotId, UpgradeOptionId, ModifiedResourceCostSet),
    ///   StartInstantUpgrade(BattleSlotId, int, string), EnqueueInstantUpgrade(int, string), RemoveUpgradeFromSlot(BattleSlotId, int, int),
    ///   StartUpgrade(BattleSlotId, int, UpgradeOptionId, int, StartUpgradeType, ModifiedResourceCostSet), HasUpgradeInProgress(int).
    /// Main thread: Game.StartUpgrade / ReplaceUpgrade(int entityId, BattleSlotId, UpgradeOptionId, int upgradeSlotId) (lockstep command),
    ///   names: AbstractScriptableData&lt;UpgradeData&gt;.DataByName -&gt; UpgradeData.LocaKeyNameOverride / LocaKeyName -&gt; ILocalizationService.Localize,
    ///   else UpgradeData.DisplayName, else a cleaned identifier.
    /// Behaviour of StartInstantUpgrade (costs, conditions, exclusivity) and of Game.StartUpgrade for a non-local slot is NOT verified
    /// in game yet: every call logs its result and the slot states afterwards.
    /// </summary>
    internal static class UpgradeBridge
    {
        /// <summary>Overlay toggle "Free &amp; instant" (in memory; a config binding can be added in Bootstrap later).</summary>
        internal static bool FreeInstant = true;

        internal enum Mode { Instant, Normal, Enqueue, Sim }

        internal static bool TryParseMode(string s, out Mode mode) => Enum.TryParse(string.IsNullOrEmpty(s) ? "instant" : s, true, out mode);

        // ---------------------------------------------------------------- queries (sim thread)

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Price price, long at)> _costCache
            = new System.Collections.Concurrent.ConcurrentDictionary<string, (Price, long)>();
        private static int _queryFailures;

        /// <summary>Simulation thread: all options of the entity's upgrade slots, in slot order. Empty list if it has none.</summary>
        internal static List<UpgradeOptionInfo> QueryOnSim(int entityId, int battleSlot)
        {
            var result = new List<UpgradeOptionInfo>();
            try
            {
                var us = Battle.UpgradeSystem;
                if (us == null) return result;
                var slots = us.GetUpgradeSlots(entityId);
                if (slots == null || slots.Length == 0) return result;
                var bs = (BattleSlotId)battleSlot;

                var available = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    var list = new Il2CppSystem.Collections.Generic.List<UpgradeOptionModel>();
                    if (us.TryGetAvailableUpgradeOptions(bs, entityId, list))
                        for (var i = 0; i < list.Count; i++) { var m = list[i]; if (m != null) available.Add(m.Identifier); }
                }
                catch (Exception ex) { LogQueryFailure($"TryGetAvailableUpgradeOptions({battleSlot}, {entityId})", ex); }

                var byId = new Dictionary<string, UpgradeOptionInfo>(StringComparer.Ordinal);
                for (var k = 0; k < slots.Length; k++)
                {
                    var s = slots[k];
                    if (s == null) continue;
                    var state = s.SlotState;
                    var slotted = s.SlottedUpgrade;
                    var opts = s.UpgradeOptions;
                    var n = opts?.Count ?? 0;
                    for (var j = 0; j < n; j++)
                    {
                        var optId = opts[j];
                        UpgradeOptionModel model;
                        try { model = us.GetUpgradeOption(bs, optId); }
                        catch (Exception ex) { LogQueryFailure($"GetUpgradeOption({battleSlot}, {(int)optId})", ex); continue; }
                        if (model == null) continue;
                        var ident = model.Identifier;
                        if (string.IsNullOrEmpty(ident)) continue;
                        if (!byId.TryGetValue(ident, out var info))
                        {
                            info = new UpgradeOptionInfo
                            {
                                Identifier = ident, OptionId = (int)optId, SlotTag = s.SlotTag,
                                Available = available.Contains(ident),
                                Status = model.Status.ToString(), LockedReason = model.LockedReason.ToString(),
                                Price = CostOf(us, bs, optId, model, battleSlot, ident),
                            };
                            byId[ident] = info;
                            result.Add(info);
                        }
                        info.SlotCount++;
                        var mine = slotted == optId;
                        if (mine && state == UpgradeSlotState.Installed) info.InstalledCount++;
                        else if (mine && state == UpgradeSlotState.Upgrading) info.Upgrading = true;
                        else
                        {
                            var free = state == UpgradeSlotState.Free;
                            // Prefer a free slot; otherwise the first slot holding another option (installing there replaces it).
                            if (info.TargetSlotId < 0 || (info.TargetOccupiedBy >= 0 && free))
                            {
                                info.TargetSlotId = s.Id;
                                info.TargetOccupiedBy = free ? -1 : (int)slotted;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { LogQueryFailure($"upgrade query {entityId}", ex); }
            return result;
        }

        private static Price CostOf(UpgradeSystem us, BattleSlotId bs, UpgradeOptionId optId, UpgradeOptionModel model, int slot, string ident)
        {
            var key = slot + "|" + ident;
            var now = Environment.TickCount64;
            if (_costCache.TryGetValue(key, out var c) && now - c.at < 10000) return c.price;
            Price price = null;
            try
            {
                var set = new ModifiedResourceCostSet();
                us.GetUpgradeCost(bs, optId, set);
                float req = 0f, pow = 0f;
                set.TryGetResourceAmount(ResourceType.Requisition, out req);
                set.TryGetResourceAmount(ResourceType.Power, out pow);
                price = new Price(req, pow, null);
            }
            catch (Exception ex) { LogQueryFailure($"GetUpgradeCost({slot}, {ident})", ex); }
            if (price == null || (price.Requisition <= 0f && price.Power <= 0f))
            {
                try { var raw = Price.From(model.UpgradeCost); if (raw != null) price = raw; }
                catch (Exception ex) { LogQueryFailure($"UpgradeCost({ident})", ex); }
            }
            _costCache[key] = (price, now);
            return price;
        }

        private static void LogQueryFailure(string what, Exception ex)
        {
            if (_queryFailures++ < 20) Plugin.Logger.LogWarning($"Upgrades: {what} failed: {ex.Message}");
        }

        /// <summary>Simulation thread: one line per slot ("#id tag state slotted/installed [options]") for the log.</summary>
        internal static string DescribeSlotsOnSim(int entityId, int battleSlot)
        {
            var sb = new StringBuilder();
            try
            {
                var us = Battle.UpgradeSystem;
                var slots = us?.GetUpgradeSlots(entityId);
                if (slots == null || slots.Length == 0) return "(no upgrade slots)";
                var bs = (BattleSlotId)battleSlot;
                for (var k = 0; k < slots.Length; k++)
                {
                    var s = slots[k];
                    if (s == null) continue;
                    sb.Append($"\n    slot #{s.Id} tag '{s.SlotTag}' type {s.SlotType} state {s.SlotState} slotted {(int)s.SlottedUpgrade}" +
                              $" installed '{s._installedUpgradeIdentifier}'{(s.WasPreInstalled ? " (pre)" : "")} options [");
                    var opts = s.UpgradeOptions;
                    var n = opts?.Count ?? 0;
                    for (var j = 0; j < n; j++)
                    {
                        string ident;
                        try { ident = us.GetUpgradeOption(bs, opts[j])?.Identifier ?? "?"; } catch (Exception ex) { ident = "EXC " + ex.Message; }
                        sb.Append(j > 0 ? ", " : "").Append((int)opts[j]).Append('=').Append(ident);
                    }
                    sb.Append(']');
                }
                try { sb.Append($"\n    HasUpgradeInProgress={us.HasUpgradeInProgress(entityId)}"); } catch { }
            }
            catch (Exception ex) { sb.Append(" EXC ").Append(ex.Message); }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- install

        /// <summary>
        /// Main thread (overlay click): install <paramref name="identifier"/> on every unit of the snapshot that offers it, each in
        /// its owner's battle slot. Instant mode runs on the sim thread; normal mode issues Game.StartUpgrade/ReplaceUpgrade here.
        /// </summary>
        internal static void Install(IReadOnlyList<SelectionBridge.UnitInfo> units, string identifier, bool freeInstant)
        {
            if (GameBridge.IsMultiplayerGame) return;
            var targets = new List<(int entity, int slot)>();
            var normal = new List<(int entity, int slot, UpgradeOptionInfo info)>();
            foreach (var u in units)
            {
                var info = u.Upgrades?.Find(o => o.Identifier == identifier);
                if (info == null) continue;
                targets.Add((u.EntityId, u.Slot));
                normal.Add((u.EntityId, u.Slot, info));
            }
            Plugin.Logger.LogInfo($"Upgrade click '{identifier}' ({(freeInstant ? "free & instant" : "normal")}) on [{string.Join(",", targets.ConvertAll(t => $"{t.entity}@{t.slot}"))}]");
            if (targets.Count == 0) { SelectionBridge.Status = "No selected unit offers this upgrade"; return; }
            if (freeInstant)
            {
                AiControl.RunOnSim(() =>
                {
                    var ok = 0;
                    foreach (var (entity, slot) in targets)
                        if (InstallInstantOnSim(entity, slot, identifier, "overlay")) ok++;
                    SelectionBridge.Status = ok == 0 ? $"{Short(identifier)}: not installed (see log)" : $"{Short(identifier)} installed on {SelectionBridge.Plural(ok)}";
                    SelectionBridge.RefreshOnSim();
                });
            }
            else
            {
                var issued = 0;
                foreach (var (entity, slot, info) in normal)
                    if (IssueNormal(entity, slot, info, "overlay")) issued++;
                SelectionBridge.Status = issued == 0 ? $"{Short(identifier)}: not started (see log)" : $"{Short(identifier)}: upgrade ordered for {SelectionBridge.Plural(issued)}";
            }
        }

        /// <summary>
        /// Simulation thread: UpgradeSystem.StartInstantUpgrade(slot, entity, identifier). If the slot it should go into holds another
        /// option (same-slot options exclude each other), RemoveUpgradeFromSlot is called first. Logs before/after slot states.
        /// </summary>
        internal static bool InstallInstantOnSim(int entityId, int battleSlot, string identifier, string context)
        {
            try
            {
                var us = Battle.UpgradeSystem;
                var info = QueryOnSim(entityId, battleSlot).Find(o => o.Identifier == identifier);
                if (info == null)
                {
                    Plugin.Logger.LogWarning($"Upgrade [{context}] {entityId}@{battleSlot}: no option '{identifier}' in its upgrade slots");
                    return false;
                }
                if (info.FullyInstalled)
                {
                    Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}@{battleSlot}: '{identifier}' already installed ({info.InstalledCount}/{info.SlotCount})");
                    return true;
                }
                Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}@{battleSlot} '{identifier}' option {info.OptionId}: available={info.Available} status={info.Status} " +
                                      $"locked={info.LockedReason} target slot #{info.TargetSlotId} occupied by {info.TargetOccupiedBy}; before:{DescribeSlotsOnSim(entityId, battleSlot)}");
                if (info.TargetOccupiedBy >= 0 && info.TargetSlotId >= 0)
                {
                    try
                    {
                        us.RemoveUpgradeFromSlot((BattleSlotId)battleSlot, entityId, info.TargetSlotId);
                        Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}: RemoveUpgradeFromSlot(slot #{info.TargetSlotId}, option {info.TargetOccupiedBy}) done");
                    }
                    catch (Exception ex) { Plugin.Logger.LogWarning($"Upgrade [{context}] {entityId}: RemoveUpgradeFromSlot #{info.TargetSlotId} failed: {ex.Message}"); }
                }
                var ok = us.StartInstantUpgrade((BattleSlotId)battleSlot, entityId, identifier);
                Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}@{battleSlot}: StartInstantUpgrade('{identifier}') returned {ok}; after:{DescribeSlotsOnSim(entityId, battleSlot)}");
                return ok;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Upgrade [{context}] {entityId}@{battleSlot} '{identifier}' (instant) failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Main thread: the game's normal command, paid by <paramref name="battleSlot"/> with build time. Game.StartUpgrade into a free
        /// slot, Game.ReplaceUpgrade if the target slot holds another option. The outcome is logged ~2 s later from the sim thread.
        /// </summary>
        internal static bool IssueNormal(int entityId, int battleSlot, UpgradeOptionInfo info, string context)
        {
            var game = GameBridge.Game;
            if (game == null) { Plugin.Logger.LogWarning($"Upgrade [{context}] {entityId}: no Game instance"); return false; }
            if (info.FullyInstalled) { Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}: '{info.Identifier}' already installed"); return false; }
            if (info.TargetSlotId < 0) { Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}: '{info.Identifier}' has no free/replaceable slot (upgrading={info.Upgrading})"); return false; }
            try
            {
                var replace = info.TargetOccupiedBy >= 0;
                if (replace) game.ReplaceUpgrade(entityId, (BattleSlotId)battleSlot, (UpgradeOptionId)info.OptionId, info.TargetSlotId);
                else game.StartUpgrade(entityId, (BattleSlotId)battleSlot, (UpgradeOptionId)info.OptionId, info.TargetSlotId);
                Plugin.Logger.LogInfo($"Upgrade [{context}] {entityId}@{battleSlot}: Game.{(replace ? "ReplaceUpgrade" : "StartUpgrade")}(option {info.OptionId} '{info.Identifier}', " +
                                      $"slot #{info.TargetSlotId}) issued (local slot {GameBridge.LocalSlot}, available={info.Available}, status={info.Status})");
                CheckLater(entityId, battleSlot, $"{context} normal '{info.Identifier}'", 2f);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Upgrade [{context}] {entityId}@{battleSlot} '{info.Identifier}' (normal) failed: {ex.Message}");
                return false;
            }
        }

        // ---------------------------------------------------------------- delayed work (main thread)

        private static readonly List<(float due, Action work)> _delayed = new List<(float, Action)>();

        /// <summary>Main thread only.</summary>
        internal static void After(float seconds, Action work) => _delayed.Add((UnityEngine.Time.realtimeSinceStartup + seconds, work));

        /// <summary>Main thread, every frame (from SelectionBridge.Tick).</summary>
        internal static void Tick(float now)
        {
            for (var i = 0; i < _delayed.Count; i++)
            {
                if (_delayed[i].due > now) continue;
                var work = _delayed[i].work;
                _delayed.RemoveAt(i--);
                try { work(); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Upgrades: delayed work failed: {ex.Message}"); }
            }
        }

        /// <summary>Main thread: log the entity's slot states from the sim thread after a delay.</summary>
        private static void CheckLater(int entityId, int battleSlot, string what, float seconds)
        {
            After(seconds, () => AiControl.RunOnSim(() =>
            {
                Plugin.Logger.LogInfo($"Upgrade check {entityId}@{battleSlot} ({what}) after {seconds:F0} s:{DescribeSlotsOnSim(entityId, battleSlot)}");
                SelectionBridge.RefreshOnSim();
            }));
        }

        // ---------------------------------------------------------------- swap-owner respawn: reinstall

        /// <summary>Simulation thread: identifiers of installed, not pre-installed upgrades (pre-installed ones come back with the unit).</summary>
        internal static List<string> InstalledOnSim(int entityId)
        {
            var result = new List<string>();
            try
            {
                var slots = Battle.UpgradeSystem?.GetUpgradeSlots(entityId);
                if (slots == null) return result;
                for (var k = 0; k < slots.Length; k++)
                {
                    var s = slots[k];
                    if (s == null || s.SlotState != UpgradeSlotState.Installed || s.WasPreInstalled) continue;
                    var id = s._installedUpgradeIdentifier;
                    if (!string.IsNullOrEmpty(id)) result.Add(id);
                }
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Installed upgrades of {entityId} failed: {ex.Message}"); }
            return result;
        }

        /// <summary>
        /// Main thread (PendingSpawns confirmation): reinstall upgrades on a respawned entity with StartInstantUpgrade. Retries up to
        /// 6 times (0.5 s apart) while the new entity has no upgrade slots yet.
        /// </summary>
        internal static void ReinstallAfterRespawn(int newEntityId, int battleSlot, List<string> identifiers, int oldEntityId, int attempt = 0)
        {
            if (identifiers == null || identifiers.Count == 0) return;
            After(attempt == 0 ? 0.3f : 0.5f, () => AiControl.RunOnSim(() =>
            {
                try
                {
                    var slots = Battle.UpgradeSystem?.GetUpgradeSlots(newEntityId);
                    if (slots == null || slots.Length == 0)
                    {
                        if (attempt < 6) { SelectionBridge.PostToMain(() => ReinstallAfterRespawn(newEntityId, battleSlot, identifiers, oldEntityId, attempt + 1)); return; }
                        Plugin.Logger.LogWarning($"Respawn {oldEntityId} -> {newEntityId}: no upgrade slots after {attempt + 1} tries; upgrades [{string.Join(",", identifiers)}] not reinstalled");
                        return;
                    }
                    // Multiple installs of one identifier (one per member slot) are repeated as often as they were installed.
                    var ok = 0;
                    foreach (var id in identifiers)
                        if (InstallInstantOnSim(newEntityId, battleSlot, id, $"respawn of {oldEntityId}")) ok++;
                    Plugin.Logger.LogInfo($"Respawn {oldEntityId} -> {newEntityId}: reinstalled {ok}/{identifiers.Count} upgrade(s) [{string.Join(",", identifiers)}]");
                    SelectionBridge.Status = $"Respawned with {ok}/{identifiers.Count} upgrades";
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Respawn {oldEntityId} -> {newEntityId}: reinstall failed: {ex.Message}"); }
            }));
        }

        // ---------------------------------------------------------------- command file

        /// <summary>Main thread: resolve targets on the sim thread (entity ids, or every active unit with this identifier, optionally in one slot).</summary>
        private static List<(int entity, int slot)> ResolveOnSim(IReadOnlyList<int> entityIds, string unitIdentifier, int slotFilter, string verb)
        {
            var result = new List<(int, int)>();
            var participants = Battle.BattleParticipantSystem;
            if (entityIds != null && entityIds.Count > 0)
            {
                foreach (var e in entityIds)
                {
                    if (!participants.TryGetBattleSlotId(e, out var s)) { Plugin.Logger.LogWarning($"{verb}: entity {e} has no battle slot"); continue; }
                    if (slotFilter > 0 && (int)s != slotFilter) { Plugin.Logger.LogWarning($"{verb}: entity {e} is in slot {(int)s}, not {slotFilter}; skipped"); continue; }
                    result.Add((e, (int)s));
                }
                return result;
            }
            var units = Battle.UnitSystem;
            var unitIds = units.GetUnitIds();
            var n = unitIds?.Count ?? 0;
            for (var i = 0; i < n; i++)
            {
                var unitId = unitIds[i];
                if (!units.IsUnitActive(unitId)) continue;
                units.GetUnitInfo(unitId, out var entityId, out var ident, out var slot);
                if (slotFilter > 0 && (int)slot != slotFilter) continue;
                if (string.Equals(ident, unitIdentifier, StringComparison.OrdinalIgnoreCase)) result.Add((entityId, (int)slot));
            }
            return result;
        }

        /// <summary>Command "listupgrades": logs every option with slot / option ids / state / cost.</summary>
        internal static void CommandList(IReadOnlyList<int> entityIds, string unitIdentifier, int slotFilter)
        {
            AiControl.RunOnSim(() =>
            {
                try
                {
                    var targets = ResolveOnSim(entityIds, unitIdentifier, slotFilter, "listupgrades");
                    Plugin.Logger.LogInfo($"listupgrades: {targets.Count} target(s)");
                    foreach (var (entity, slot) in targets)
                    {
                        var sb = new StringBuilder($"listupgrades entity {entity} (slot {slot}, local {GameBridge.LocalSlot}):");
                        foreach (var o in QueryOnSim(entity, slot))
                            sb.Append($"\n    '{o.Identifier}' option {o.OptionId} tag '{o.SlotTag}' installed {o.InstalledCount}/{o.SlotCount} upgrading={o.Upgrading} " +
                                      $"available={o.Available} status={o.Status} lockedReason={o.LockedReason} cost {o.Price?.ToString() ?? "?"} " +
                                      $"target slot #{o.TargetSlotId} occupiedBy {o.TargetOccupiedBy}");
                        sb.Append("\n  slots:").Append(DescribeSlotsOnSim(entity, slot));
                        Plugin.Logger.LogInfo(sb.ToString());
                    }
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"listupgrades failed: {ex.Message}"); }
            });
        }

        /// <summary>Command "upgrade": install on every target. Modes: instant (StartInstantUpgrade), normal (Game.StartUpgrade/ReplaceUpgrade),
        /// enqueue (UpgradeSystem.EnqueueInstantUpgrade), sim (UpgradeSystem.StartUpgrade with an empty paid-resources set). Last two are probes.</summary>
        internal static void CommandUpgrade(IReadOnlyList<int> entityIds, string unitIdentifier, int slotFilter, string upgrade, Mode mode)
        {
            if (GameBridge.IsMultiplayerGame) return;
            AiControl.RunOnSim(() =>
            {
                try
                {
                    var targets = ResolveOnSim(entityIds, unitIdentifier, slotFilter, "upgrade");
                    Plugin.Logger.LogInfo($"upgrade '{upgrade}' mode {mode}: {targets.Count} target(s)");
                    foreach (var (entity, slot) in targets)
                    {
                        try
                        {
                            switch (mode)
                            {
                                case Mode.Instant:
                                    InstallInstantOnSim(entity, slot, upgrade, "command");
                                    break;
                                case Mode.Enqueue:
                                    Battle.UpgradeSystem.EnqueueInstantUpgrade(entity, upgrade);
                                    Plugin.Logger.LogInfo($"upgrade [command] {entity}@{slot}: EnqueueInstantUpgrade('{upgrade}') called");
                                    SelectionBridge.PostToMain(() => CheckLater(entity, slot, $"enqueue '{upgrade}'", 1f));
                                    break;
                                case Mode.Sim:
                                {
                                    var info = QueryOnSim(entity, slot).Find(o => o.Identifier == upgrade);
                                    if (info == null || info.TargetSlotId < 0) { Plugin.Logger.LogWarning($"upgrade [command] {entity}: no free/replaceable slot with '{upgrade}'"); break; }
                                    var type = info.TargetOccupiedBy >= 0 ? StartUpgradeType.Replace : StartUpgradeType.Install;
                                    var ok = Battle.UpgradeSystem.StartUpgrade((BattleSlotId)slot, entity, (UpgradeOptionId)info.OptionId, info.TargetSlotId, type, new ModifiedResourceCostSet());
                                    Plugin.Logger.LogInfo($"upgrade [command] {entity}@{slot}: UpgradeSystem.StartUpgrade(option {info.OptionId}, slot #{info.TargetSlotId}, {type}, no paid resources) returned {ok}");
                                    SelectionBridge.PostToMain(() => CheckLater(entity, slot, $"sim StartUpgrade '{upgrade}'", 2f));
                                    break;
                                }
                                default:
                                {
                                    var info = QueryOnSim(entity, slot).Find(o => o.Identifier == upgrade);
                                    if (info == null) { Plugin.Logger.LogWarning($"upgrade [command] {entity}@{slot}: no option '{upgrade}'"); break; }
                                    SelectionBridge.PostToMain(() => IssueNormal(entity, slot, info, "command"));
                                    break;
                                }
                            }
                        }
                        catch (Exception ex) { Plugin.Logger.LogWarning($"upgrade [command] {entity}@{slot} '{upgrade}' ({mode}) failed: {ex.Message}"); }
                    }
                    SelectionBridge.RefreshOnSim();
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"upgrade command failed: {ex.Message}"); }
            });
        }

        // ---------------------------------------------------------------- names (main thread)

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _names
            = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private static ILocalizationService _loca;
        private static bool _locaLookedUp;
        private static int _nameLogs;

        /// <summary>Main thread: player-facing upgrade name (see class summary for the route), cached.</summary>
        internal static string DisplayName(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return "";
            if (_names.TryGetValue(identifier, out var cached)) return cached;
            string name = null, route = "cleaned identifier";
            try
            {
                var dict = KingArt.Data.AbstractScriptableData<KingArt.Data.UpgradeData>.DataByName;
                if (dict != null && dict.TryGetValue(identifier, out var data) && data != null)
                {
                    foreach (var key in new[] { Safe(() => data.LocaKeyNameOverride), Safe(() => data.LocaKeyName) })
                    {
                        name = Localize(key);
                        if (name != null) { route = $"loca '{key}'"; break; }
                    }
                    if (name == null)
                    {
                        var dn = Safe(() => data.DisplayName);
                        if (!string.IsNullOrWhiteSpace(dn)) { name = dn.Trim(); route = "UpgradeData.DisplayName"; }
                    }
                }
                else route = "no UpgradeData, cleaned identifier";
            }
            catch (Exception ex) { route = "EXC " + ex.Message; }
            name ??= Clean(identifier);
            if (_nameLogs++ < 30) Plugin.Logger.LogInfo($"Upgrade name '{identifier}' => '{name}' via {route}");
            _names[identifier] = name;
            return name;
        }

        private static string Localize(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            if (!_locaLookedUp)
            {
                _locaLookedUp = true;
                try { _loca = KingArt.GameCore.ServiceLocator.GetService<ILocalizationService>(); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Upgrades: ILocalizationService unavailable: {ex.Message}"); }
            }
            if (_loca == null) return null;
            try
            {
                if (!_loca.HasKey(key, true)) return null;
                var text = _loca.Localize(key, null, (Il2CppReferenceArray<TextReplacement>)null);
                return string.IsNullOrWhiteSpace(text) || text == key ? null : text.Trim();
            }
            catch { return null; }
        }

        private static string Safe(Func<string> f) { try { return f(); } catch { return null; } }

        /// <summary>"upg_ork_boy_nob" -&gt; "Boy Nob" (prefix and faction dropped, words capitalised).</summary>
        internal static string Clean(string identifier)
        {
            var parts = new List<string>(identifier.Split('_'));
            if (parts.Count > 1 && parts[0] == "upg") parts.RemoveAt(0);
            if (parts.Count > 1 && (parts[0] == "ork" || parts[0] == "spm" || parts[0] == "nec" || parts[0] == "adm" || parts[0] == "imp")) parts.RemoveAt(0);
            for (var i = 0; i < parts.Count; i++)
                if (parts[i].Length > 0) parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
            return string.Join(" ", parts);
        }

        private static string Short(string identifier) => DisplayNameCachedOrClean(identifier);

        /// <summary>Thread-safe name for status lines (no game calls off the main thread).</summary>
        private static string DisplayNameCachedOrClean(string identifier)
        {
            return _names.TryGetValue(identifier, out var n) ? n : Clean(identifier);
        }
    }
}
