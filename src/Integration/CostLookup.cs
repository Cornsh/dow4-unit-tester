using System;
using System.Collections.Concurrent;
using KingArt.BattleLib;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Resources;

namespace DOW4UnitTester.Integration
{
    internal sealed class UnitCost
    {
        public float Requisition, Power, Population;
        public int Slot;            // slot whose production options produced the price
        public string PricedAs;     // identifier actually priced (base unit for loadout variants)
        public bool BaseOnly;       // true: variant priced at its base unit; upgrade costs NOT included
        public float Total(float powerWeight) => Requisition + Power * powerWeight;
        public override string ToString() => $"{Requisition:F0} req / {Power:F0} pow / {Population:F0} pop (slot {Slot}{(BaseOnly ? $", base unit {PricedAs} only, upgrades not included" : "")})";
    }

    /// <summary>
    /// Unit price via Battle.ProductionSystem.TryGetCheapestResourceCost(slot, identifier, ModifiedResourceCostSet)
    /// (cheapest production route for that slot, current modifiers applied). Runs on the simulation thread.
    /// A slot can only price units its faction can produce, so both candidate slots are tried.
    /// </summary>
    internal static class CostLookup
    {
        private static readonly ConcurrentDictionary<string, UnitCost> _cache = new ConcurrentDictionary<string, UnitCost>();
        private static readonly ConcurrentDictionary<string, bool> _missing = new ConcurrentDictionary<string, bool>();

        internal static bool TryGet(string identifier, out UnitCost cost) => _cache.TryGetValue(identifier, out cost);
        internal static bool IsMissing(string identifier) => _missing.ContainsKey(identifier);

        internal static void Request(string identifier, int preferredSlot, int otherSlot)
        {
            if (string.IsNullOrEmpty(identifier) || _cache.ContainsKey(identifier)) return;
            var baseId = GameBridge.BaseIdOf(identifier);
            AiControl.RunOnSim(() =>
            {
                foreach (var (priced, baseOnly) in new[] { (identifier, false), (baseId, true) })
                foreach (var slot in new[] { preferredSlot, otherSlot })
                {
                    if (string.IsNullOrEmpty(priced)) continue;
                    try
                    {
                        var set = new ModifiedResourceCostSet();
                        if (!Battle.ProductionSystem.TryGetCheapestResourceCost((BattleSlotId)slot, priced, set)) continue;
                        var c = new UnitCost { Slot = slot, PricedAs = priced, BaseOnly = baseOnly };
                        if (set.TryGetResourceAmount(ResourceType.Requisition, out var r)) c.Requisition = r;
                        if (set.TryGetResourceAmount(ResourceType.Power, out var p)) c.Power = p;
                        if (set.TryGetResourceAmount(ResourceType.Population, out var pop)) c.Population = pop;
                        _cache[identifier] = c;
                        Plugin.Logger.LogInfo($"Cost {identifier}: {c}");
                        return;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Logger.LogWarning($"Cost lookup {identifier} slot {slot} failed: {ex.Message}");
                    }
                }
                _missing[identifier] = true;
                Plugin.Logger.LogWarning($"Cost {identifier}: no production route on slots {preferredSlot}/{otherSlot}.");
            });
        }
    }
}
