using System;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Public.Upgrades;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Live army value per slot, recomputed every 1.5 s on the simulation thread and published as an immutable snapshot:
    ///  Battle.UnitSystem.GetUnitIds() (StructEnumerable&lt;UnitId&gt;: Count + indexer), IsUnitActive(UnitId),
    ///  GetUnitInfo(UnitId, out int entityId, out string identifier, out BattleSlotId slot);
    ///  value = PriceTable unit price (by identifier, slot-independent) + installed upgrades:
    ///  Battle.UpgradeSystem.GetUpgradeSlots(entityId) -> EntityUpgradeSlot with SlotState == Installed and !WasPreInstalled,
    ///  _installedUpgradeIdentifier -> UpgradeSimulationData.UpgradeCost.
    /// Upgrades in progress are not counted.
    /// </summary>
    internal static class ArmyValue
    {
        internal sealed class Group
        {
            public string Identifier;
            public int Count;
            public Price Base = Price.Zero;       // summed over the group
            public Price Upgrades = Price.Zero;   // summed over the group
            public int Unpriced;                  // units without a known base price
        }

        internal sealed class SlotValue
        {
            public int Slot;
            public int Units;
            public Price Total = Price.Zero;
            public List<Group> Groups = new List<Group>();   // largest value first
        }

        internal sealed class Snapshot
        {
            public static readonly Snapshot Empty = new Snapshot(new Dictionary<int, SlotValue>());
            public readonly IReadOnlyDictionary<int, SlotValue> Slots;
            public Snapshot(IReadOnlyDictionary<int, SlotValue> slots) { Slots = slots; }
        }

        private static volatile Snapshot _current = Snapshot.Empty;
        private static float _nextAt;
        private static volatile bool _queued;
        private static bool _failureLogged;

        internal static Snapshot Current => _current;

        /// <summary>Main thread, every frame.</summary>
        internal static void Tick(float now, int slotA, int slotB)
        {
            if (!GameBridge.IsTesterAllowed) { _current = Snapshot.Empty; return; }
            if (now < _nextAt || _queued || slotA <= 0) return;
            _nextAt = now + 1.5f;
            _queued = true;
            AiControl.RunOnSim(() =>
            {
                try { _current = ComputeOnSim(slotA, slotB); }
                catch (Exception ex)
                {
                    if (!_failureLogged) { _failureLogged = true; Plugin.Logger.LogWarning($"ArmyValue failed: {ex.Message}"); }
                }
                finally { _queued = false; }
            });
        }

        private static Snapshot ComputeOnSim(int slotA, int slotB)
        {
            var slots = new Dictionary<int, SlotValue> { [slotA] = new SlotValue { Slot = slotA } };
            if (slotB > 0 && slotB != slotA) slots[slotB] = new SlotValue { Slot = slotB };
            var groups = new Dictionary<(int, string), Group>();
            var unitSystem = Battle.UnitSystem;
            var upgrades = Battle.UpgradeSystem;
            if (unitSystem == null) return new Snapshot(slots);

            var ids = unitSystem.GetUnitIds();
            var n = ids?.Count ?? 0;
            for (var i = 0; i < n; i++)
            {
                try
                {
                    var unitId = ids[i];
                    if (!unitSystem.IsUnitActive(unitId)) continue;
                    unitSystem.GetUnitInfo(unitId, out var entityId, out var identifier, out var battleSlot);
                    var slot = (int)battleSlot;
                    if (!slots.TryGetValue(slot, out var sv)) continue;

                    var basePrice = PriceTable.ForUnit(identifier);
                    var upgradePrice = Price.Zero;
                    if (upgrades != null)
                    {
                        var upgradeSlots = upgrades.GetUpgradeSlots(entityId);
                        if (upgradeSlots != null)
                            for (var k = 0; k < upgradeSlots.Length; k++)
                            {
                                var us = upgradeSlots[k];
                                if (us == null || us.SlotState != UpgradeSlotState.Installed || us.WasPreInstalled) continue;
                                upgradePrice = upgradePrice.Plus(PriceTable.UpgradeOnSim(us._installedUpgradeIdentifier));
                            }
                    }

                    if (!groups.TryGetValue((slot, identifier), out var g))
                    {
                        g = new Group { Identifier = identifier };
                        groups[(slot, identifier)] = g;
                        sv.Groups.Add(g);
                    }
                    g.Count++;
                    if (basePrice == null) g.Unpriced++; else g.Base = g.Base.Plus(basePrice);
                    g.Upgrades = g.Upgrades.Plus(upgradePrice);
                    sv.Units++;
                    sv.Total = sv.Total.Plus(basePrice).Plus(upgradePrice);
                }
                catch (Exception ex)
                {
                    if (!_failureLogged) { _failureLogged = true; Plugin.Logger.LogWarning($"ArmyValue unit {i} failed: {ex.Message}"); }
                }
            }
            foreach (var sv in slots.Values)
                sv.Groups.Sort((a, b) => (b.Base.Requisition + b.Upgrades.Requisition + b.Base.Power + b.Upgrades.Power)
                    .CompareTo(a.Base.Requisition + a.Upgrades.Requisition + a.Base.Power + a.Upgrades.Power));
            return new Snapshot(slots);
        }
    }
}
