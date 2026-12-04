using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Resources;

namespace DOW4UnitTester.Integration
{
    /// <summary>Immutable cost: requisition, power and any other non-zero resource types.</summary>
    internal sealed class Price
    {
        public static readonly Price Zero = new Price(0f, 0f, null);
        public readonly float Requisition;
        public readonly float Power;
        public readonly IReadOnlyList<(ResourceType type, float amount)> Others;   // non-zero, excluding Requisition/Power/Population
        public readonly float Population;

        public Price(float req, float pow, IReadOnlyList<(ResourceType, float)> others, float population = 0f)
        {
            Requisition = req; Power = pow; Population = population;
            Others = others ?? Array.Empty<(ResourceType, float)>();
        }

        internal static Price From(Il2CppStructArray<ResourceCost> costs)
        {
            if (costs == null) return null;
            float req = 0f, pow = 0f, pop = 0f;
            List<(ResourceType, float)> others = null;
            for (var i = 0; i < costs.Length; i++)
            {
                var c = costs[i];
                switch (c.TypeOfResource)
                {
                    case ResourceType.Requisition: req += c.Amount; break;
                    case ResourceType.Power: pow += c.Amount; break;
                    case ResourceType.Population: pop += c.Amount; break;
                    default:
                        if (c.Amount != 0f) (others ??= new List<(ResourceType, float)>()).Add((c.TypeOfResource, c.Amount));
                        break;
                }
            }
            return new Price(req, pow, others, pop);
        }

        internal Price Plus(Price other)
        {
            if (other == null) return this;
            List<(ResourceType, float)> merged = null;
            foreach (var src in new[] { Others, other.Others })
                foreach (var (t, a) in src)
                {
                    merged ??= new List<(ResourceType, float)>();
                    var idx = merged.FindIndex(x => x.Item1 == t);
                    if (idx >= 0) merged[idx] = (t, merged[idx].Item2 + a); else merged.Add((t, a));
                }
            return new Price(Requisition + other.Requisition, Power + other.Power, merged, Population + other.Population);
        }

        public override string ToString()
        {
            var s = $"{Requisition:F0} req / {Power:F0} pow";
            foreach (var (t, a) in Others) s += $" / {a:F0} {t}";
            return s;
        }
    }

    /// <summary>
    /// Data prices, built on the simulation thread (AiControl.RunOnSim) once per catalogue build and published as immutable
    /// dictionaries (atomic reference swap):
    ///  units:      KingArt.BattleLib.Data.AbstractSystemData&lt;UnitBuildOptionSimulationData&gt;.AllEntries(string ownerIdentifier)
    ///              (ReadonlyList) for every known structure and unit identifier -> UnitIdentifier, BuildCost; the cheapest
    ///              requisition wins when producers disagree (logged);
    ///  structures: AbstractSimulationData&lt;ConstructionOptionSimulationData&gt;.AllEntries() (ReadonlyList) -> StructureIdentifier, BuildCost;
    ///  upgrades:   AbstractSimulationData&lt;UpgradeSimulationData&gt;.TryGetEntry(string, out UpgradeSimulationData) -> UpgradeCost
    ///              (on demand, sim thread only, cached).
    /// The global AllEntries() enumerable of UnitBuildOptionSimulationData is not used (enumerating through interop is untested).
    /// </summary>
    internal static class PriceTable
    {
        private static volatile Dictionary<string, Price> _units = new Dictionary<string, Price>(StringComparer.Ordinal);
        private static volatile Dictionary<string, Price> _structures = new Dictionary<string, Price>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Price> _upgradesSimOnly = new Dictionary<string, Price>(StringComparer.Ordinal);

        internal static bool Built { get; private set; }

        /// <summary>Unit price: in-match modified price (CostLookup, if cached and exact), else data price, else the base unit's data price.</summary>
        internal static Price ForUnit(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return null;
            if (CostLookup.TryGet(identifier, out var c) && !c.BaseOnly) return new Price(c.Requisition, c.Power, null, c.Population);
            var units = _units;
            if (units.TryGetValue(identifier, out var p)) return p;
            var baseId = GameBridge.BaseIdOf(identifier);
            return baseId != null && units.TryGetValue(baseId, out var bp) ? bp : null;
        }

        internal static Price ForStructure(string identifier)
            => identifier != null && _structures.TryGetValue(identifier, out var p) ? p : null;

        /// <summary>Main thread: queue the build on the simulation thread.</summary>
        internal static void RequestBuild(IReadOnlyCollection<string> ownerIdentifiers)
        {
            var owners = new List<string>(ownerIdentifiers);
            AiControl.RunOnSim(() =>
            {
                var units = new Dictionary<string, Price>(StringComparer.Ordinal);
                var structures = new Dictionary<string, Price>(StringComparer.Ordinal);
                int options = 0, conflicts = 0, failures = 0;
                foreach (var owner in owners)
                {
                    try
                    {
                        var list = AbstractSystemData<UnitBuildOptionSimulationData>.AllEntries(owner);
                        var n = list?.Count ?? 0;
                        for (var i = 0; i < n; i++)
                        {
                            var opt = list[i];
                            if (opt == null) continue;
                            var id = opt.UnitIdentifier;
                            var price = Price.From(opt.BuildCost);
                            if (string.IsNullOrEmpty(id) || price == null) continue;
                            options++;
                            if (units.TryGetValue(id, out var existing))
                            {
                                if (existing.Requisition != price.Requisition || existing.Power != price.Power)
                                {
                                    conflicts++;
                                    Plugin.Logger.LogInfo($"Price {id}: producers disagree ({existing} vs {price} from {owner}); keeping the cheaper requisition.");
                                    if (price.Requisition < existing.Requisition) units[id] = price;
                                }
                            }
                            else units[id] = price;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (failures++ < 3) Plugin.Logger.LogWarning($"PriceTable: build options of '{owner}' failed: {ex.Message}");
                    }
                }
                try
                {
                    var all = AbstractSimulationData<ConstructionOptionSimulationData>.AllEntries();
                    var n = all?.Count ?? 0;
                    for (var i = 0; i < n; i++)
                    {
                        var opt = all[i];
                        if (opt == null) continue;
                        var id = opt.StructureIdentifier;
                        var price = Price.From(opt.BuildCost);
                        if (string.IsNullOrEmpty(id) || price == null) continue;
                        if (!structures.TryGetValue(id, out var existing) || price.Requisition < existing.Requisition) structures[id] = price;
                    }
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"PriceTable: construction options failed: {ex.Message}"); }

                _units = units;
                _structures = structures;
                Built = true;
                Plugin.Logger.LogInfo($"PriceTable: {units.Count} unit prices from {options} build options ({conflicts} producer conflicts, {failures} owner failures), {structures.Count} structure prices.");
            });
        }

        /// <summary>Simulation thread only: data price of an upgrade (cached), null if unknown.</summary>
        internal static Price UpgradeOnSim(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return null;
            if (_upgradesSimOnly.TryGetValue(identifier, out var cached)) return cached;
            Price price = null;
            try
            {
                if (AbstractSimulationData<UpgradeSimulationData>.TryGetEntry(identifier, out var data) && data != null)
                    price = Price.From(data.UpgradeCost);
            }
            catch (Exception ex) { Plugin.Logger.LogWarning($"PriceTable: upgrade '{identifier}' failed: {ex.Message}"); }
            _upgradesSimOnly[identifier] = price;
            return price;
        }
    }
}
