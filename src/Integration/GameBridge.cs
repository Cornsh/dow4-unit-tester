using System;
using System.Collections.Generic;
using System.IO;
using Assets.Code.Data.Entities;
using Assets.Code.Spawnlord;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using KingArt.GameLib;
using Vectrics;

namespace DOW4UnitTester.Integration
{
    internal sealed class UnitEntry
    {
        public string Identifier;
        public string DisplayName;
        public Faction Faction;
        public string BaseIdentifier;   // UnitData.BaseUnitIdentifier (loadout variants point to their base unit)
        public string LocalizedName;    // player-facing name (Localizer), null if none was found
        /// <summary>Row title: localized name, else internal DisplayName, else Identifier.</summary>
        public string Title => !string.IsNullOrEmpty(LocalizedName) ? LocalizedName : !string.IsNullOrEmpty(DisplayName) ? DisplayName : Identifier;
    }

    /// <summary>
    /// All calls into game code. Every member used here was verified in the interop assemblies
    /// (see RESEARCH.md). Every call is wrapped and logged.
    /// </summary>
    internal static class GameBridge
    {
        private static readonly Dictionary<string, string> _baseIds = new Dictionary<string, string>();
        internal static string BaseIdOf(string identifier) => identifier != null && _baseIds.TryGetValue(identifier, out var b) ? b : null;
        private static Game _game;

        internal static Game Game => _game;

        private static readonly HashSet<string> _captureSources = new HashSet<string>();
        private static float _nextLocatorTry;
        private static bool _locatorFailureLogged;

        internal static void Capture(Game game, string source)
        {
            if (game == null) return;
            if (_game == null || _game.Pointer != game.Pointer) _game = game;
            if (_captureSources.Add(source))
                Plugin.Logger.LogInfo($"Captured KingArt.GameLib.Game via {source}.");
        }

        /// <summary>Fallback: ServiceLocator.GetService&lt;Game&gt;() (whether Game is registered is unverified). Throttled to 1/s.</summary>
        internal static void TryResolveFromServiceLocator()
        {
            if (_game != null) return;
            var now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _nextLocatorTry) return;
            _nextLocatorTry = now + 1f;
            try
            {
                var game = KingArt.GameCore.ServiceLocator.GetService<Game>();
                if (game != null) Capture(game, "ServiceLocator.GetService<Game>");
            }
            catch (Exception ex)
            {
                if (!_locatorFailureLogged)
                {
                    _locatorFailureLogged = true;
                    Plugin.Logger.LogWarning($"ServiceLocator.GetService<Game>() failed: {ex.Message}");
                }
            }
        }

        internal static bool IsBattleRunning
        {
            get
            {
                try { return _game != null && _game.IsBattleRunning; }
                catch { return false; }
            }
        }

        /// <summary>Game.IsMultiplayerGame (instance getter); false when no Game is captured or the call fails.</summary>
        internal static bool IsMultiplayerGame
        {
            get
            {
                try { return _game != null && _game.IsMultiplayerGame; }
                catch { return false; }
            }
        }

        /// <summary>The single gate for every tester feature: a battle is running and it is not a multiplayer game.</summary>
        internal static bool IsTesterAllowed => IsBattleRunning && !IsMultiplayerGame;

        internal static int LocalSlot
        {
            get
            {
                try { return _game != null ? (int)_game.LocalPlayerBattleSlotId : -1; }
                catch { return -1; }
            }
        }

        internal static readonly Faction[] PlayableFactions =
        {
            Faction.SpaceMarine, Faction.Ork, Faction.Necron, Faction.AdeptusMechanicus, Faction.ImperialGuard
        };

        internal static Dictionary<Faction, List<UnitEntry>> LoadUnitCatalogue()
        {
            var result = new Dictionary<Faction, List<UnitEntry>>();
            var handler = new UnitDataSetPerFactionHandler();
            handler.Populate(false);
            foreach (var faction in PlayableFactions)
            {
                var list = new List<UnitEntry>();
                try
                {
                    // Index access: enumerating a boxed List<T>.Enumerator threw "Collection was modified" (2026-12-02 test).
                    var set = handler.GetUnitDataSet(faction);
                    var concrete = set?.TryCast<Il2CppSystem.Collections.Generic.List<KingArt.Data.UnitData>>();
                    if (concrete == null)
                    {
                        Plugin.Logger.LogWarning($"Unit list for {faction}: unexpected collection type {set?.TryCast<Il2CppSystem.Object>()?.GetIl2CppType()?.FullName}");
                    }
                    else
                    {
                        for (var i = 0; i < concrete.Count; i++)
                        {
                            var raw = concrete[i];
                            var data = raw?.TryCast<IUnitData>();
                            if (data == null) continue;
                            string baseId = null;
                            try { baseId = raw.BaseUnitIdentifier; } catch { }
                            list.Add(new UnitEntry { Identifier = data.Identifier, DisplayName = data.DisplayName, Faction = faction, BaseIdentifier = baseId });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Logger.LogWarning($"Unit list for {faction} failed: {ex.Message}");
                }
                result[faction] = list;
                foreach (var u in list) if (!string.IsNullOrEmpty(u.BaseIdentifier) && u.BaseIdentifier != u.Identifier) _baseIds[u.Identifier] = u.BaseIdentifier;
                Plugin.Logger.LogInfo($"Units for {faction}: {list.Count}");
            }
            return result;
        }

        internal static void DumpCatalogue(Dictionary<Faction, List<UnitEntry>> catalogue)
        {
            try
            {
                var dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "DOW4UnitTester");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "units.txt");
                using var writer = new StreamWriter(path);
                writer.WriteLine($"# local battle slot: {LocalSlot}");
                foreach (var pair in catalogue)
                    foreach (var unit in pair.Value)
                        writer.WriteLine($"{pair.Key}\t{unit.Identifier}\t{unit.DisplayName}\t{unit.BaseIdentifier}");
                Plugin.Logger.LogInfo($"Unit catalogue written to {path}");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Could not write unit catalogue: {ex.Message}");
            }
        }

        /// <summary>Game.SpawnUnit(identifier, battleSlotId, productionOptionModelId, position, direction, modelSpread, spawnSource, healthPercent).</summary>
        internal static bool SpawnUnit(string identifier, int slot, float x, float y, float direction, float healthPercent = 1f)
        {
            if (_game == null)
            {
                Plugin.Logger.LogWarning("SpawnUnit: no Game instance captured yet (start a match first).");
                return false;
            }
            try
            {
                _game.SpawnUnit(identifier, (BattleSlotId)slot, Plugin.ProductionOptionModelId.Value,
                    new Vector2D(x, y), direction, Plugin.ModelSpread.Value, EntitySpawnedSource.Debug, healthPercent);
                Plugin.Logger.LogInfo($"SpawnUnit '{identifier}' slot={slot} pos=({x:F1},{y:F1}) dir={direction:F2}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"SpawnUnit '{identifier}' failed: {ex}");
                return false;
            }
        }

        /// <summary>Game.AddResource(ResourceType, float): adds to the local player's slot (the one currently controlled).</summary>
        internal static bool AddResource(KingArt.BattleLib.Resources.ResourceType type, float amount, bool log = true)
        {
            if (_game == null)
            {
                if (log) Plugin.Logger.LogWarning("AddResource: no Game instance captured yet (start a match first).");
                return false;
            }
            try
            {
                _game.AddResource(type, amount);
                if (log) Plugin.Logger.LogInfo($"AddResource {type} +{amount} (local slot {LocalSlot})");
                return true;
            }
            catch (Exception ex)
            {
                if (log) Plugin.Logger.LogError($"AddResource {type} failed: {ex}");
                return false;
            }
        }

        /// <summary>Game.SpawnStructure(identifier, battleSlotId, StructurePhaseSpawnOption.FinishedStructure, position, direction).</summary>
        internal static bool SpawnStructure(string identifier, int slot, float x, float y, float direction)
        {
            if (_game == null)
            {
                Plugin.Logger.LogWarning("SpawnStructure: no Game instance captured yet (start a match first).");
                return false;
            }
            try
            {
                _game.SpawnStructure(identifier, (BattleSlotId)slot, KingArt.BattleLib.Systems.StructurePhaseSpawnOption.FinishedStructure,
                    new Vector2D(x, y), direction);
                Plugin.Logger.LogInfo($"SpawnStructure '{identifier}' slot={slot} pos=({x:F1},{y:F1}) dir={direction:F2}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"SpawnStructure '{identifier}' failed: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Game.Select(SelectMode.Clear/AddEntities, List&lt;int&gt;, slot) then Game.AttackMove(target, false).
        /// AttackMove has no unit/slot argument; whether it applies to the selection of a non-local slot is unverified.
        /// </summary>
        internal static bool AttackMove(IReadOnlyList<int> entityIds, int slot, float targetX, float targetY)
        {
            if (_game == null || entityIds.Count == 0) return false;
            try
            {
                var ids = new Il2CppSystem.Collections.Generic.List<int>();
                foreach (var id in entityIds) ids.Add(id);
                _game.Select(KingArt.BattleLib.Control.Commands.SelectMode.Clear, ids, (BattleSlotId)slot);
                _game.Select(KingArt.BattleLib.Control.Commands.SelectMode.AddEntities, ids, (BattleSlotId)slot);
                _game.AttackMove(new Vector2D(targetX, targetY), false);
                Plugin.Logger.LogInfo($"AttackMove slot={slot} units=[{string.Join(",", entityIds)}] -> ({targetX:F1},{targetY:F1})");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"AttackMove slot {slot} failed: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Game speed via ((LocalCommandHandler)Game.CommandHandler).TimeScaleManager: PossibleTimeScales / SetTimeIndex.
        /// Offline only (LocalCommandHandler).
        /// </summary>
        internal static KingArt.TimeScale.ITimeScaleManager TimeScale
        {
            get
            {
                try { return _game?.CommandHandler?.TryCast<KingArt.GameLib.Control.LocalCommandHandler>()?.TimeScaleManager; }
                catch { return null; }
            }
        }

        internal static float[] GetSpeeds()
        {
            var tsm = TimeScale;
            if (tsm == null) return Array.Empty<float>();
            var arr = tsm.PossibleTimeScales;
            var result = new float[arr.Length];
            for (var i = 0; i < arr.Length; i++) result[i] = arr[i];
            return result;
        }

        internal static int CurrentSpeedIndex
        {
            get { try { return TimeScale?.CurrentTimeIndex ?? -1; } catch { return -1; } }
        }

        /// <summary>
        /// The game only offers up to x5 (TimeScaleManager._possibleTimeScale). For a faster request, append it to that
        /// instance array (existing indices unchanged), so SetTimeIndex can select it.
        /// </summary>
        private static void EnsureSpeed(float multiplier)
        {
            try
            {
                var tsm = TimeScale?.TryCast<KingArt.TimeScale.TimeScaleManager>();
                if (tsm == null) return;
                var arr = tsm._possibleTimeScale;
                if (arr == null) return;
                for (var i = 0; i < arr.Length; i++)
                    if (Math.Abs(arr[i] - multiplier) < 0.01f) return;
                if (multiplier <= arr[arr.Length - 1]) return;   // only extend above the game's maximum
                var next = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float>(arr.Length + 1);
                for (var i = 0; i < arr.Length; i++) next[i] = arr[i];
                next[arr.Length] = multiplier;
                tsm._possibleTimeScale = next;
                Plugin.Logger.LogInfo($"Added game speed x{multiplier} to TimeScaleManager._possibleTimeScale (now {next.Length} entries).");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Could not add game speed x{multiplier}: {ex.Message}");
            }
        }

        internal static bool SetSpeed(float multiplier)
        {
            EnsureSpeed(multiplier);
            var speeds = GetSpeeds();
            if (speeds.Length == 0) return false;
            var best = 0;
            for (var i = 1; i < speeds.Length; i++)
                if (Math.Abs(speeds[i] - multiplier) < Math.Abs(speeds[best] - multiplier)) best = i;
            try
            {
                TimeScale.SetTimeIndex(best);
                Plugin.Logger.LogInfo($"Game speed -> x{speeds[best]} (index {best}; available {string.Join(", ", speeds)})");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"SetTimeIndex failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Battle.VeterancySystem.SetToLevel(entityId, level), executed on the simulation thread.</summary>
        internal static void SetVeterancy(int entityId, int level)
        {
            if (level <= 0) return;
            AiControl.RunOnSim(() =>
            {
                try { KingArt.BattleLib.Battle.VeterancySystem.SetToLevel(entityId, level); Plugin.Logger.LogInfo($"Veterancy {entityId} -> {level}"); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"SetToLevel {entityId} failed: {ex.Message}"); }
            });
        }

        /// <summary>Game.RemoveUnit(int entityId): used to clear batch survivors between iterations.</summary>
        internal static void RemoveUnit(int entityId)
        {
            if (_game == null) return;
            try { _game.RemoveUnit(entityId); }
            catch (Exception ex) { Plugin.Logger.LogWarning($"RemoveUnit {entityId} failed: {ex.Message}"); }
        }

        internal static void ClearSelection(IReadOnlyList<int> entityIds, int slot)
        {
            if (_game == null) return;
            try
            {
                var ids = new Il2CppSystem.Collections.Generic.List<int>();
                foreach (var id in entityIds) ids.Add(id);
                _game.Select(KingArt.BattleLib.Control.Commands.SelectMode.Clear, ids, (BattleSlotId)slot);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Clear selection slot {slot} failed: {ex.Message}");
            }
        }

        /// <summary>Game.RequestKillEntitiesForBattleSlot(EntityType.Unit, slot): kills every unit of that slot.</summary>
        internal static void KillAllUnits(int slot)
        {
            if (_game == null) return;
            try
            {
                _game.RequestKillEntitiesForBattleSlot(EntityType.Unit, (BattleSlotId)slot);
                Plugin.Logger.LogInfo($"RequestKillEntitiesForBattleSlot(Unit, {slot})");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"Kill slot {slot} failed: {ex}");
            }
        }
    }
}
