using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Assets.Code.Data.Entities;
using KingArt.BattleLib.Config;
using KingArt.Data;
using KingArt.ListWrapper;

namespace DOW4UnitTester.Integration
{
    internal sealed class StructureEntry
    {
        public string Identifier;
        public string DisplayName;
        public Faction Faction;
        public bool Hidden;   // DisplayFolder Debug / TheLastStand / Test / Deprecated: shown only with "show debug units"
        public string LocalizedName;
        public string Title => !string.IsNullOrEmpty(LocalizedName) ? LocalizedName : !string.IsNullOrEmpty(DisplayName) ? DisplayName : Identifier;
        public bool Buildable;      // reached by the Skirmish production walk, or an upgrade stage / variant of such a structure
        public string Group;        // list heading (Headquarters, Production, Defences, Economy & support, Not buildable)
        public int GroupRank;       // heading order
    }

    internal sealed class SkirmishUnit
    {
        public UnitEntry Unit;
        public string ProducedBy;   // structure (or builder unit) identifier that offers it
        public bool Reserve;        // offered through a ReserveBuildOptionData
    }

    /// <summary>Skirmish units of one producer (structure, or unit that produces units), for the grouped list.</summary>
    internal sealed class SkirmishGroup
    {
        public string ProducerId;
        public string Title;        // localized producer name, else internal name, else identifier
        public bool IsStructure;
        public int Rank;            // 0 HQ, 1 production structures, 2 other structures, 3 unit producers
        public List<SkirmishUnit> Units = new List<SkirmishUnit>();
    }

    /// <summary>
    /// Structure list and the Skirmish-buildable unit list per faction, read from the game's ScriptableObject registries
    /// (KingArt.Data.AbstractScriptableData&lt;T&gt;: static AllEntries(), TryGetData(string, out T), DataByName).
    ///
    /// Skirmish units = walk of the production graph:
    ///  seeds  = ConstructionOptionData whose SimulationData.Faction == faction and !Hidden, taking SimulationData.StructureIdentifier,
    ///           plus (heuristic) the faction's non-hidden structures whose identifier contains "hq", since the starting HQ is not a
    ///           construction option;
    ///  per structure (StructureData.UnitySystemData, a SystemDataList of IAbstractSystemData):
    ///     UnitBuildOptionData (unless AlwaysHide) and ReserveBuildOptionData add a unit; StructureBuildOptionData recurses into
    ///     ConstructionOption.SimulationData.StructureIdentifier;
    ///  per found unit (UnitData.UnitySystemData): StructureBuildOptionData (builders) and UnitBuildOptionData recurse as well.
    /// Units whose DisplayFolder is Debug/TheLastStand/Crusade/Deprecated are dropped.
    /// TODO: UpgradeOptionData -> UpgradeData effects (ReplaceUnitActionConfigData.Unit / ConvertUnitActionConfigData.UnitData)
    /// are not followed yet, so units that only appear through an upgrade replacement are missing.
    /// </summary>
    internal static class Catalogue
    {
        internal static Dictionary<Faction, List<StructureEntry>> Structures { get; private set; } = new Dictionary<Faction, List<StructureEntry>>();
        internal static Dictionary<Faction, List<SkirmishUnit>> SkirmishUnits { get; private set; } = new Dictionary<Faction, List<SkirmishUnit>>();
        /// <summary>Skirmish units grouped by producer: HQ first, then structures by identifier, then unit producers.</summary>
        internal static Dictionary<Faction, List<SkirmishGroup>> SkirmishGroups { get; private set; } = new Dictionary<Faction, List<SkirmishGroup>>();
        /// <summary>True when the last Build ran during a battle (localization keys may need battle-time registration).</summary>
        internal static bool BuiltInBattle { get; private set; }

        /// <summary>Main thread, once per unit catalogue load. Never throws.</summary>
        internal static void Build(Dictionary<Faction, List<UnitEntry>> unitCatalogue)
        {
            var report = new StringBuilder();
            var structures = new Dictionary<Faction, List<StructureEntry>>();
            var skirmish = new Dictionary<Faction, List<SkirmishUnit>>();
            var groups = new Dictionary<Faction, List<SkirmishGroup>>();
            foreach (var f in GameBridge.PlayableFactions) { structures[f] = new List<StructureEntry>(); skirmish[f] = new List<SkirmishUnit>(); groups[f] = new List<SkirmishGroup>(); }
            BuiltInBattle = GameBridge.IsBattleRunning;
            Localizer.Reset();

            try
            {
                report.AppendLine($"# DOW4UnitTester catalogue, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                report.AppendLine($"StructureData.DataByName.Count = {SafeCount(() => AbstractScriptableData<StructureData>.DataByName.Count)}");
                report.AppendLine($"ConstructionOptionData.DataByName.Count = {SafeCount(() => AbstractScriptableData<ConstructionOptionData>.DataByName.Count)}");
                report.AppendLine($"UnitData.DataByName.Count = {SafeCount(() => AbstractScriptableData<UnitData>.DataByName.Count)}");
                Plugin.Logger.LogInfo(report.ToString().TrimEnd().Replace(Environment.NewLine, " | "));

                var allStructures = Entries<StructureData>();
                var allOptions = Entries<ConstructionOptionData>();
                report.AppendLine($"Enumerated: {allStructures.Count} structures, {allOptions.Count} construction options");

                // ---- Structures per faction ----
                foreach (var s in allStructures)
                {
                    try
                    {
                        var faction = s.Faction;
                        if (!structures.TryGetValue(faction, out var list)) continue;
                        var folder = s.DisplayFolder;
                        SystemDataList sys = null;
                        try { sys = s.UnitySystemData; } catch { }
                        list.Add(new StructureEntry
                        {
                            LocalizedName = Localizer.NameFor(s.Identifier, sys, false),
                            Identifier = s.Identifier,
                            DisplayName = string.IsNullOrEmpty(s.DisplayName) ? s.Identifier : s.DisplayName,
                            Faction = faction,
                            Hidden = folder == StructureData.StructureFolderCategory.Debug || folder == StructureData.StructureFolderCategory.TheLastStand
                                  || folder == StructureData.StructureFolderCategory.Test || folder == StructureData.StructureFolderCategory.Deprecated,
                        });
                    }
                    catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: structure entry failed: {ex.Message}"); }
                }
                foreach (var list in structures.Values) list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
                var structureById = new Dictionary<string, StructureEntry>(StringComparer.Ordinal);
                foreach (var list in structures.Values) foreach (var st in list) if (st.Identifier != null) structureById[st.Identifier] = st;

                // ---- Localized names of every catalogue unit ----
                foreach (var list in unitCatalogue.Values)
                    foreach (var u in list)
                    {
                        try
                        {
                            if (u.Identifier == null || !AbstractScriptableData<UnitData>.TryGetData(u.Identifier, out var data) || data == null) continue;
                            u.LocalizedName = Localizer.NameFor(u.Identifier, data.UnitySystemData, true);
                        }
                        catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: name of '{u.Identifier}' failed: {ex.Message}"); }
                    }
                var routes = new List<string>();
                foreach (var kv in Localizer.RouteHits) routes.Add($"{kv.Key}: {kv.Value}");
                report.AppendLine($"Localized names: {Localizer.Resolved} found, {Localizer.Missing} missing (built in battle: {BuiltInBattle}); routes: {(routes.Count > 0 ? string.Join(", ", routes) : "none")}");

                // ---- Skirmish units per faction ----
                var unitById = new Dictionary<string, UnitEntry>(StringComparer.Ordinal);
                foreach (var list in unitCatalogue.Values) foreach (var u in list) if (u.Identifier != null) unitById[u.Identifier] = u;

                foreach (var faction in GameBridge.PlayableFactions)
                {
                    var walker = new Walker(faction, unitById);
                    foreach (var o in allOptions)
                    {
                        try
                        {
                            var sim = o.SimulationData;
                            if (sim == null || sim.Faction != faction || sim.Hidden) continue;
                            walker.VisitStructure(sim.StructureIdentifier, "construction option " + o.Identifier);
                        }
                        catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: construction option failed: {ex.Message}"); }
                    }
                    foreach (var s in structures[faction])
                        if (!s.Hidden && s.Identifier != null && s.Identifier.IndexOf("hq", StringComparison.OrdinalIgnoreCase) >= 0)
                            walker.VisitStructure(s.Identifier, "HQ heuristic");
                    // No sorting: Result is in production-graph data order, i.e. each structure's build options in UnitySystemData
                    // order (UnitBuildOptionData has no explicit order/slot/index member in the interop).
                    skirmish[faction] = walker.Distinct;
                    groups[faction] = Group(walker.Result, structureById, unitById, walker.StructureOrder);
                    ClassifyStructures(structures[faction], walker.StructureOrder, groups[faction]);
                    report.AppendLine();
                    report.AppendLine($"== {faction}: {walker.Distinct.Count} distinct skirmish units, {walker.Result.Count} producer links ({walker.StructuresVisited} structures visited, {walker.Dropped} dropped by folder) ==");
                    report.AppendLine("  # localized | internal | identifier");
                    foreach (var g in groups[faction])
                    {
                        report.AppendLine($"  [{g.Title} | {g.ProducerId}]  (rank {g.Rank}; units in build-option data order)");
                        foreach (var su in g.Units)
                            report.AppendLine($"    unit  {su.Unit.LocalizedName ?? "-"} | {su.Unit.DisplayName} | {su.Unit.Identifier}{(su.Reserve ? "  (reserve)" : "")}");
                    }
                    report.AppendLine($"-- {faction}: {structures[faction].Count} structures --");
                    foreach (var s in structures[faction]) report.AppendLine($"  structure  {s.LocalizedName ?? "-"} | {s.DisplayName} | {s.Identifier}{(s.Hidden ? "  (hidden folder)" : "")}  [{s.Group}]");
                    Plugin.Logger.LogInfo($"Catalogue {faction}: {walker.Distinct.Count} skirmish units ({walker.Result.Count} producer links), {structures[faction].Count} structures");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"Catalogue build failed: {ex}");
                report.AppendLine($"ERROR: {ex}");
            }

            Structures = structures;
            SkirmishUnits = skirmish;
            SkirmishGroups = groups;
            Write(report.ToString());
        }

        private sealed class Walker
        {
            private readonly Faction _faction;
            private readonly Dictionary<string, UnitEntry> _unitById;
            private readonly HashSet<string> _structures = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, UnitEntry> _entries = new Dictionary<string, UnitEntry>(StringComparer.Ordinal);   // discovered, kept units
            private readonly HashSet<string> _droppedIds = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _links = new HashSet<string>(StringComparer.Ordinal);   // "producer\nunit" pairs already recorded
            /// <summary>Every producer -> unit link (a unit may appear under several producers, never twice under one).</summary>
            internal readonly List<SkirmishUnit> Result = new List<SkirmishUnit>();
            /// <summary>Each skirmish unit once (first producer found).</summary>
            internal readonly List<SkirmishUnit> Distinct = new List<SkirmishUnit>();
            internal int StructuresVisited => _structures.Count;
            /// <summary>Visit index of each structure in the construction-graph walk.</summary>
            internal readonly Dictionary<string, int> StructureOrder = new Dictionary<string, int>(StringComparer.Ordinal);
            internal int Dropped;

            internal Walker(Faction faction, Dictionary<string, UnitEntry> unitById) { _faction = faction; _unitById = unitById; }

            internal void VisitStructure(string id, string via)
            {
                if (string.IsNullOrEmpty(id) || !_structures.Add(id)) return;
                StructureOrder[id] = StructureOrder.Count;
                if (!AbstractScriptableData<StructureData>.TryGetData(id, out var s) || s == null)
                {
                    Plugin.Logger.LogWarning($"Catalogue: structure '{id}' ({via}) not found");
                    return;
                }
                VisitOptions(s.UnitySystemData, id);
            }

            /// <summary>
            /// Records the link producer -> unit (once per pair, in the producer's build-option data order) and, the first time a
            /// unit is discovered, checks its folder and walks its own options. Discovery and links are kept separately, so a unit
            /// offered by several producers (e.g. Infiltrators by the HQ and the Chapel Barracks) appears in every group.
            /// </summary>
            private void VisitUnit(string id, UnitData data, string producer, bool reserve)
            {
                if (string.IsNullOrEmpty(id) || _droppedIds.Contains(id)) return;
                var isNew = !_entries.TryGetValue(id, out var entry);
                if (isNew)
                {
                    if (data == null) AbstractScriptableData<UnitData>.TryGetData(id, out data);
                    if (data != null)
                    {
                        var folder = data.DisplayFolder;
                        if (folder == CategoryFolder.Debug || folder == CategoryFolder.TheLastStand || folder == CategoryFolder.Crusade || folder == CategoryFolder.Deprecated)
                        {
                            _droppedIds.Add(id);
                            Dropped++;
                            return;
                        }
                    }
                    if (!_unitById.TryGetValue(id, out entry))
                    {
                        string name = null;
                        try { name = data?.DisplayName; } catch { }
                        entry = new UnitEntry { Identifier = id, DisplayName = string.IsNullOrEmpty(name) ? id : name, Faction = _faction };
                        try { entry.LocalizedName = Localizer.NameFor(id, data?.UnitySystemData, true); } catch { }
                    }
                    _entries[id] = entry;   // before recursing: prevents cycles
                    Distinct.Add(new SkirmishUnit { Unit = entry, ProducedBy = producer, Reserve = reserve });
                }
                if (_links.Add(producer + "\n" + id))
                    Result.Add(new SkirmishUnit { Unit = entry, ProducedBy = producer, Reserve = reserve });
                if (isNew && data != null) VisitOptions(data.UnitySystemData, id);   // builders and units that produce units
            }

            private void VisitOptions(SystemDataList options, string owner)
            {
                if (options == null) return;
                int count;
                try { count = options.Count; }
                catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: options of '{owner}' unreadable: {ex.Message}"); return; }
                for (var i = 0; i < count; i++)
                {
                    try
                    {
                        var entry = options[i];
                        if (entry == null) continue;
                        var unitOpt = entry.TryCast<UnitBuildOptionData>();
                        if (unitOpt != null)
                        {
                            if (unitOpt.AlwaysHide) continue;
                            var unit = unitOpt.Unit;
                            VisitUnit(unitOpt.UnitIdentifier ?? unit?.Identifier, unit, owner, false);
                            continue;
                        }
                        var reserve = entry.TryCast<ReserveBuildOptionData>();
                        if (reserve != null)
                        {
                            var unit = reserve.ReserveUnit;
                            VisitUnit(reserve.UnitIdentifier ?? unit?.Identifier, unit, owner, true);
                            continue;
                        }
                        var build = entry.TryCast<StructureBuildOptionData>();
                        if (build != null)
                        {
                            var sim = build.ConstructionOption?.SimulationData;
                            if (sim != null && !sim.Hidden) VisitStructure(sim.StructureIdentifier, "built by " + owner);
                        }
                    }
                    catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: option {i} of '{owner}' failed: {ex.Message}"); }
                }
            }
        }

        /// <summary>
        /// Headings for the structure list. Buildable = visited by the production walk (construction options of the faction,
        /// builder units' StructureBuildOptionData, HQ), plus HEURISTICS on identifiers bdg_&lt;faction&gt;_&lt;kind&gt;[_variant]_s&lt;N&gt;:
        /// another stage (_s2, _s3 ...) of a buildable structure, or another variant of the same kind (turret weapons).
        /// Kind: hq -> Headquarters; unit producers -> Production; turret/shield/gun -> Defences; else Economy &amp; support;
        /// listening posts / power nodes -> Capture points; the rest -> Other.
        /// </summary>
        private static void ClassifyStructures(List<StructureEntry> list, Dictionary<string, int> walked, List<SkirmishGroup> producers)
        {
            var producerIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in producers) if (g.IsStructure && g.ProducerId != null) producerIds.Add(g.ProducerId);
            var buildableStems = new HashSet<string>(StringComparer.Ordinal);
            var buildableKinds = new HashSet<string>(StringComparer.Ordinal);
            var producerStems = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in walked.Keys)
            {
                buildableStems.Add(Stem(id));
                var k = Kind(id);
                if (k != null && (k.StartsWith("turret", StringComparison.Ordinal) || k.StartsWith("shield", StringComparison.Ordinal))) buildableKinds.Add(k);
            }
            foreach (var id in producerIds) producerStems.Add(Stem(id));
            foreach (var s in list)
            {
                var id = s.Identifier ?? "";
                var kind = Kind(id) ?? "";
                s.Buildable = !s.Hidden && (walked.ContainsKey(id) || buildableStems.Contains(Stem(id)) || buildableKinds.Contains(kind));
                if (!s.Hidden && (kind == "listeningpost" || kind == "powernode")) { s.Group = "Capture points"; s.GroupRank = 4; }
                else if (!s.Buildable) { s.Group = "Other (map, campaign, stratagem)"; s.GroupRank = 9; }
                else if (kind == "hq") { s.Group = "Headquarters"; s.GroupRank = 0; }
                else if (producerIds.Contains(id) || producerStems.Contains(Stem(id)) || kind.StartsWith("production", StringComparison.Ordinal)) { s.Group = "Production"; s.GroupRank = 1; }
                else if (kind.StartsWith("turret", StringComparison.Ordinal) || kind.StartsWith("shield", StringComparison.Ordinal) || kind.StartsWith("mekgun", StringComparison.Ordinal)) { s.Group = "Defences"; s.GroupRank = 2; }
                else { s.Group = "Economy & support"; s.GroupRank = 3; }
            }
            // Heading order, then identifier (keeps base before its upgrade stages: production1_s1, production1_s2, production2_s1 ...).
            list.Sort((a, b) => a.GroupRank != b.GroupRank ? a.GroupRank.CompareTo(b.GroupRank) : string.CompareOrdinal(a.Identifier, b.Identifier));
        }

        /// <summary>Identifier without the trailing stage: bdg_spm_production1_s2 -> bdg_spm_production1_s.</summary>
        private static string Stem(string id)
        {
            var i = id.Length;
            while (i > 0 && char.IsDigit(id[i - 1])) i--;
            return i > 1 && i < id.Length && id[i - 1] == 's' && id[i - 2] == '_' ? id.Substring(0, i) : id;
        }

        /// <summary>Third part of bdg_&lt;faction&gt;_&lt;kind&gt;_...: bdg_spm_turretlarge_heavyflamer_s1 -> turretlarge.</summary>
        private static string Kind(string id)
        {
            var parts = id.Split('_');
            return parts.Length >= 3 && parts[0] == "bdg" ? parts[2] : null;
        }

        private static List<SkirmishGroup> Group(List<SkirmishUnit> units, Dictionary<string, StructureEntry> structureById, Dictionary<string, UnitEntry> unitById, Dictionary<string, int> walkOrder)
        {
            var byProducer = new Dictionary<string, SkirmishGroup>(StringComparer.Ordinal);
            var ordered = new List<SkirmishGroup>();
            foreach (var su in units)   // data order: units keep their producer's build-menu (UnitySystemData) order
            {
                var pid = su.ProducedBy ?? "?";
                if (!byProducer.TryGetValue(pid, out var g))
                {
                    g = new SkirmishGroup { ProducerId = pid };
                    if (structureById.TryGetValue(pid, out var st)) { g.IsStructure = true; g.Title = st.Title; }
                    else if (unitById.TryGetValue(pid, out var pu)) g.Title = pu.Title;
                    else
                    {
                        // Producer not in the lists above (e.g. a hidden structure): resolve directly.
                        string name = null;
                        try
                        {
                            if (AbstractScriptableData<StructureData>.TryGetData(pid, out var sd) && sd != null)
                            {
                                g.IsStructure = true;
                                name = Localizer.NameFor(pid, sd.UnitySystemData, false) ?? sd.DisplayName;
                            }
                        }
                        catch { }
                        g.Title = string.IsNullOrEmpty(name) ? pid : name;
                    }
                    byProducer[pid] = g;
                    ordered.Add(g);
                }
                g.Units.Add(su);
            }
            // HQ first, then production structures by identifier (production1 < production2 < ...), then other structures in
            // construction-graph walk order, then unit producers (walk order of their first unit).
            foreach (var g in ordered)
            {
                var id = g.ProducerId;
                g.Rank = !g.IsStructure ? 3
                    : id.IndexOf("hq", StringComparison.OrdinalIgnoreCase) >= 0 ? 0
                    : id.IndexOf("production", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 2;
            }
            var firstSeen = new Dictionary<SkirmishGroup, int>();
            for (var i = 0; i < ordered.Count; i++) firstSeen[ordered[i]] = i;
            int Walk(SkirmishGroup g) => walkOrder.TryGetValue(g.ProducerId, out var w) ? w : int.MaxValue;
            ordered.Sort((a, b) =>
            {
                var r = a.Rank.CompareTo(b.Rank);
                if (r != 0) return r;
                if (a.Rank == 1) return string.Compare(a.ProducerId, b.ProducerId, StringComparison.OrdinalIgnoreCase);
                if (a.Rank == 3) return firstSeen[a].CompareTo(firstSeen[b]);
                var w = Walk(a).CompareTo(Walk(b));
                return w != 0 ? w : string.Compare(a.ProducerId, b.ProducerId, StringComparison.OrdinalIgnoreCase);
            });
            return ordered;
        }

        /// <summary>All entries of a registry: AllEntries() first, DataByName values as fallback.</summary>
        private static List<T> Entries<T>() where T : AbstractScriptableData<T>
        {
            var result = new List<T>();
            try
            {
                foreach (var v in AbstractScriptableData<T>.AllEntries()) if (v != null) result.Add(v);
                return result;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Catalogue: {typeof(T).Name}.AllEntries() failed ({ex.Message}); trying DataByName");
                result.Clear();
            }
            try
            {
                foreach (var kv in AbstractScriptableData<T>.DataByName) if (kv.Value != null) result.Add(kv.Value);
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Catalogue: {typeof(T).Name}.DataByName failed: {ex.Message}"); }
            return result;
        }

        private static string SafeCount(Func<int> f)
        {
            try { return f().ToString(); }
            catch (Exception ex) { return "error: " + ex.Message; }
        }

        private static void Write(string text)
        {
            try
            {
                var dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "DOW4UnitTester");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "catalogue.txt");
                File.WriteAllText(path, text);
                Plugin.Logger.LogInfo($"Catalogue written to {path}");
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Could not write catalogue.txt: {ex.Message}"); }
        }
    }
}
