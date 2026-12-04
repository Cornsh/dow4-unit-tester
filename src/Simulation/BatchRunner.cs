using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DOW4UnitTester.Simulation
{
    internal sealed class BattleResult
    {
        public int Iteration;
        public bool Swapped;
        public string UnitA, UnitB;
        public int SquadsA, SquadsB;
        public float Distance;
        public int VetA, VetB;
        public float HealthA = 1f, HealthB = 1f;
        public string Outcome;          // A, B, Draw, Timeout, Error
        public float Duration;          // seconds of UnityEngine.Time.time from attack order to end
        public int DurationTicks;       // simulation ticks for the same interval (speed-independent)
        public int UnitsLostA, UnitsLostB, ModelsLostA, ModelsLostB;
        // Health (MEASURED via CombatSystem). Net health lost includes any healing, so it is a lower bound on damage.
        public float HpStartA, HpEndA, HpStartB, HpEndB;
        public float NetDamageToA => Math.Max(0f, HpStartA - HpEndA);
        public float NetDamageToB => Math.Max(0f, HpStartB - HpEndB);
        // Cost (MEASURED from the production system) and value traded (CALCULATED):
        // value destroyed = enemy squads' total cost x fraction of enemy start health lost. Power weighted 1:1 unless configured.
        public float CostA = float.NaN, CostB = float.NaN;
        // CostA/CostB are TOTAL team costs (sum over all squads).
        public float ValueDestroyedByA => float.IsNaN(CostB) || HpStartB <= 0 ? float.NaN : CostB * NetDamageToB / HpStartB;
        public float ValueDestroyedByB => float.IsNaN(CostA) || HpStartA <= 0 ? float.NaN : CostA * NetDamageToA / HpStartA;
        public float DpsA => Duration > 0 ? NetDamageToB / Duration : 0f;   // damage A dealt per second
        public float DpsB => Duration > 0 ? NetDamageToA / Duration : 0f;
    }

    /// <summary>
    /// Repeats one matchup N times: spawn -> start combat -> wait for one side to lose all tracked units (or timeout)
    /// -> record -> remove survivors. Alternates starting sides each iteration to reduce positional bias.
    /// All values are MEASURED from game events; nothing is estimated.
    /// </summary>
    internal sealed class BatchRunner
    {
        internal interface IHost
        {
            int SlotA { get; }
            int SlotB { get; }
            string UnitA { get; }
            string UnitB { get; }
            int SquadsA { get; }
            int SquadsB { get; }
            float Distance { get; }
            int VeterancyA { get; }
            int VeterancyB { get; }
            float HealthA { get; }
            float HealthB { get; }
            IReadOnlyList<string> SquadIdsA { get; }
            IReadOnlyList<string> SquadIdsB { get; }
            bool Spawn(bool swapSides);
            void StartCombat();
        }

        private enum Phase { Idle, Preparing, Spawning, Settling, Fighting, Cleanup }

        private readonly IHost _host;
        private Phase _phase = Phase.Idle;
        private int _iterations, _iteration;
        private float _phaseStart, _timeout = 120f;
        private int _fightStartTick;
        private BattleResult _current;
        private readonly HashSet<int> _aliveA = new HashSet<int>(), _aliveB = new HashSet<int>();
        private readonly List<int> _allA = new List<int>(), _allB = new List<int>();
        private readonly List<BattleResult> _results = new List<BattleResult>();
        private string _csvPath, _jsonPath;

        internal BatchRunner(IHost host)
        {
            _host = host;
            BattleMonitor.Removed += OnRemoved;
        }

        internal bool Running => _phase != Phase.Idle;
        internal string Status { get; private set; } = "";
        internal string LastSummaryPath { get; private set; } = "";

        internal void Start(int iterations, float timeoutSeconds)
        {
            _iterations = Math.Max(1, iterations);
            _timeout = Math.Max(10f, timeoutSeconds);
            _iteration = 0;
            _results.Clear();
            var dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "DOW4UnitTester", "results");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            _csvPath = Path.Combine(dir, $"batch-{stamp}.csv");
            _jsonPath = Path.Combine(dir, $"batch-{stamp}.jsonl");
            File.WriteAllText(_csvPath, "iteration,swapped,unitA,unitB,squadsA,squadsB,vetA,vetB,healthA,healthB,distance,outcome,duration_s,duration_ticks,unitsLostA,unitsLostB,modelsLostA,modelsLostB,hpStartA,hpEndA,hpStartB,hpEndB,dpsA,dpsB,teamCostA,teamCostB,valueDestroyedByA,valueDestroyedByB\n");
            Plugin.Logger.LogInfo($"Batch start: {_host.UnitA} x{_host.SquadsA} vs {_host.UnitB} x{_host.SquadsB}, {_iterations} iterations -> {_csvPath}");
            foreach (var id in _host.SquadIdsA.Distinct()) Integration.CostLookup.Request(id, _host.SlotA, _host.SlotB);
            foreach (var id in _host.SquadIdsB.Distinct()) Integration.CostLookup.Request(id, _host.SlotB, _host.SlotA);
            // Isolation: switch off the skirmish AI of slot B and remove every existing unit of both slots, so that
            // only tester-spawned units take part. Structures (incl. turrets) are not removed: test away from bases.
            Integration.AiControl.Disable(_host.SlotB);
            Integration.GameBridge.KillAllUnits(_host.SlotA);
            Integration.GameBridge.KillAllUnits(_host.SlotB);
            _phase = Phase.Preparing;
            _phaseStart = UnityEngine.Time.time;
            Status = "Preparing: AI B off, clearing units";
        }

        internal void Stop()
        {
            if (_phase == Phase.Idle) return;
            RemoveSurvivors();
            _phase = Phase.Idle;
            WriteSummary();
        }

        private void BeginIteration(float now)
        {
            _iteration++;
            var swap = _iteration % 2 == 0;
            _current = new BattleResult
            {
                Iteration = _iteration, Swapped = swap, UnitA = _host.UnitA, UnitB = _host.UnitB,
                SquadsA = _host.SquadsA, SquadsB = _host.SquadsB, Distance = _host.Distance,
                VetA = _host.VeterancyA, VetB = _host.VeterancyB, HealthA = _host.HealthA, HealthB = _host.HealthB
            };
            _current.CostA = TeamCost(_host.SquadIdsA);
            _current.CostB = TeamCost(_host.SquadIdsB);
            _aliveA.Clear(); _aliveB.Clear();
            foreach (var id in _allA) Integration.HealthSampler.Unwatch(id);
            foreach (var id in _allB) Integration.HealthSampler.Unwatch(id);
            _allA.Clear(); _allB.Clear();
            SpawnTracker.Clear(_host.SlotA);
            SpawnTracker.Clear(_host.SlotB);
            if (!_host.Spawn(swap))
            {
                Finish("Error", now);
                return;
            }
            _phase = Phase.Spawning;
            _phaseStart = now;
            Status = $"Iteration {_iteration}/{_iterations}: spawning";
        }

        internal void Tick(float now)
        {
            switch (_phase)
            {
                case Phase.Preparing:
                    if (now - _phaseStart > 4f) BeginIteration(now);
                    break;
                case Phase.Spawning:
                    var a = SpawnTracker.Get(_host.SlotA);
                    var b = SpawnTracker.Get(_host.SlotB);
                    if (a.Count >= _host.SquadsA && b.Count >= _host.SquadsB)
                    {
                        foreach (var id in a) { _aliveA.Add(id); _allA.Add(id); Integration.HealthSampler.Watch(id); Integration.GameBridge.SetVeterancy(id, _host.VeterancyA); }
                        foreach (var id in b) { _aliveB.Add(id); _allB.Add(id); Integration.HealthSampler.Watch(id); Integration.AiControl.Lock(id, _host.SlotB); Integration.GameBridge.SetVeterancy(id, _host.VeterancyB); }
                        _phase = Phase.Settling;
                        _phaseStart = now;
                    }
                    else if (now - _phaseStart > 5f)
                    {
                        Plugin.Logger.LogWarning($"Iteration {_iteration}: spawn not confirmed (A {a.Count}/{_host.SquadsA}, B {b.Count}/{_host.SquadsB}).");
                        Finish("Error", now);
                    }
                    break;
                case Phase.Settling:
                    if (now - _phaseStart > 1f)
                    {
                        _current.HpStartA = Integration.HealthSampler.Sum(_allA).health;
                        _current.HpStartB = Integration.HealthSampler.Sum(_allB).health;
                        _host.StartCombat();
                        _fightStartTick = Integration.AiControl.CurrentTick;
                        _phase = Phase.Fighting;
                        _phaseStart = now;
                        Status = $"Iteration {_iteration}/{_iterations}: fighting";
                    }
                    break;
                case Phase.Fighting:
                    if (_aliveA.Count == 0 || _aliveB.Count == 0)
                        Finish(_aliveA.Count == 0 && _aliveB.Count == 0 ? "Draw" : _aliveA.Count == 0 ? "B" : "A", now);
                    else if (now - _phaseStart > _timeout)
                        Finish("Timeout", now);
                    break;
                case Phase.Cleanup:
                    if (now - _phaseStart > 3f)
                    {
                        if (_iteration >= _iterations) { _phase = Phase.Idle; WriteSummary(); }
                        else BeginIteration(now);
                    }
                    break;
            }
        }

        private void OnRemoved(RemovalEvent e)
        {
            if (_current == null || (_phase != Phase.Fighting && _phase != Phase.Settling)) return;
            if (e.Type == KingArt.BattleLib.Entities.EntityType.Unit && (_aliveA.Contains(e.EntityId) || _aliveB.Contains(e.EntityId)))
                Plugin.Logger.LogInfo($"Tracked unit {e.EntityId} (slot {e.Slot}) removed: {e.RemovalType} at t={e.Time - _phaseStart:F1}s into phase {_phase}");
            if (e.Type == KingArt.BattleLib.Entities.EntityType.Unit)
            {
                if (_aliveA.Remove(e.EntityId)) _current.UnitsLostA++;
                else if (_aliveB.Remove(e.EntityId)) _current.UnitsLostB++;
            }
            else if (e.Type == KingArt.BattleLib.Entities.EntityType.Model)
            {
                if (_aliveA.Contains(e.TopEntityId)) _current.ModelsLostA++;
                else if (_aliveB.Contains(e.TopEntityId)) _current.ModelsLostB++;
            }
        }

        private void Finish(string outcome, float now)
        {
            _current.Outcome = outcome;
            // Dead units' damage models disappear; HealthSampler then reports 0 for them.
            _current.HpEndA = Integration.HealthSampler.Sum(_allA).health;
            _current.HpEndB = Integration.HealthSampler.Sum(_allB).health;
            _current.Duration = _phase == Phase.Fighting ? now - _phaseStart : 0f;
            _current.DurationTicks = _phase == Phase.Fighting ? Integration.AiControl.CurrentTick - _fightStartTick : 0;
            _results.Add(_current);
            Append(_current);
            Plugin.Logger.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "Iteration {0}: {1} in {2:F1}s (lost A {3}u/{4}m, B {5}u/{6}m; HP A {7:F0}->{8:F0}, B {9:F0}->{10:F0}; DPS A {11:F1}, B {12:F1})",
                _current.Iteration, outcome, _current.Duration, _current.UnitsLostA, _current.ModelsLostA, _current.UnitsLostB, _current.ModelsLostB,
                _current.HpStartA, _current.HpEndA, _current.HpStartB, _current.HpEndB, _current.DpsA, _current.DpsB));
            RemoveSurvivors();
            _phase = Phase.Cleanup;
            _phaseStart = now;
            Status = $"Iteration {_current.Iteration}/{_iterations}: {outcome} ({_current.Duration:F1}s)";
        }

        private static float TeamCost(IReadOnlyList<string> ids)
        {
            float total = 0;
            foreach (var id in ids)
            {
                if (!Integration.CostLookup.TryGet(id, out var c)) return float.NaN;
                total += c.Total(Plugin.PowerWeight.Value);
            }
            return ids.Count > 0 ? total : float.NaN;
        }

        private void RemoveSurvivors()
        {
            foreach (var id in _aliveA.Concat(_aliveB).ToList()) Integration.GameBridge.RemoveUnit(id);
            _aliveA.Clear(); _aliveB.Clear();
        }

        private static string F(float v) => float.IsNaN(v) ? "" : v.ToString("F2", CultureInfo.InvariantCulture);
        private static string J(float v) => float.IsNaN(v) ? "null" : v.ToString("F2", CultureInfo.InvariantCulture);

        private void Append(BattleResult r)
        {
            try
            {
                File.AppendAllText(_csvPath, string.Join(",", r.Iteration, r.Swapped, r.UnitA, r.UnitB, r.SquadsA, r.SquadsB, r.VetA, r.VetB, F(r.HealthA), F(r.HealthB),
                    F(r.Distance), r.Outcome, F(r.Duration), r.DurationTicks, r.UnitsLostA, r.UnitsLostB, r.ModelsLostA, r.ModelsLostB,
                    F(r.HpStartA), F(r.HpEndA), F(r.HpStartB), F(r.HpEndB), F(r.DpsA), F(r.DpsB),
                    F(r.CostA), F(r.CostB), F(r.ValueDestroyedByA), F(r.ValueDestroyedByB)) + "\n");
                File.AppendAllText(_jsonPath,
                    $"{{\"iteration\":{r.Iteration},\"swapped\":{r.Swapped.ToString().ToLowerInvariant()},\"unitA\":\"{r.UnitA}\",\"unitB\":\"{r.UnitB}\"," +
                    $"\"squadsA\":{r.SquadsA},\"squadsB\":{r.SquadsB},\"vetA\":{r.VetA},\"vetB\":{r.VetB},\"healthA\":{F(r.HealthA)},\"healthB\":{F(r.HealthB)},\"distance\":{F(r.Distance)},\"outcome\":\"{r.Outcome}\",\"duration_s\":{F(r.Duration)},\"duration_ticks\":{r.DurationTicks}," +
                    $"\"unitsLostA\":{r.UnitsLostA},\"unitsLostB\":{r.UnitsLostB},\"modelsLostA\":{r.ModelsLostA},\"modelsLostB\":{r.ModelsLostB}," +
                    $"\"hpStartA\":{F(r.HpStartA)},\"hpEndA\":{F(r.HpEndA)},\"hpStartB\":{F(r.HpStartB)},\"hpEndB\":{F(r.HpEndB)},\"dpsA\":{F(r.DpsA)},\"dpsB\":{F(r.DpsB)}," +
                    $"\"costA\":{J(r.CostA)},\"costB\":{J(r.CostB)},\"valueDestroyedByA\":{J(r.ValueDestroyedByA)},\"valueDestroyedByB\":{J(r.ValueDestroyedByB)}}}\n");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Could not write result: {ex.Message}");
            }
        }

        private void WriteSummary()
        {
            var valid = _results.Where(r => r.Outcome != "Error").ToList();
            if (valid.Count == 0) { Status = "Batch finished: no valid iterations."; return; }
            int n = valid.Count, winsA = valid.Count(r => r.Outcome == "A"), winsB = valid.Count(r => r.Outcome == "B");
            int draws = valid.Count(r => r.Outcome == "Draw"), timeouts = valid.Count(r => r.Outcome == "Timeout");
            var decided = valid.Where(r => r.Outcome == "A" || r.Outcome == "B").Select(r => (double)r.Duration).ToList();
            var decidedTicks = valid.Where(r => r.Outcome == "A" || r.Outcome == "B").Select(r => (double)r.DurationTicks).ToList();
            double mean = decided.Count > 0 ? decided.Average() : 0;
            double sd = decided.Count > 1 ? Math.Sqrt(decided.Sum(d => (d - mean) * (d - mean)) / (decided.Count - 1)) : 0;
            var sb = new StringBuilder();
            sb.AppendLine($"{_host.UnitA} x{_host.SquadsA} (vet {_host.VeterancyA}, hp {F(_host.HealthA)}) vs {_host.UnitB} x{_host.SquadsB} (vet {_host.VeterancyB}, hp {F(_host.HealthB)}), distance {F(_host.Distance)}");
            sb.AppendLine($"iterations {n} (errors {_results.Count - n}); A wins {winsA} ({100.0 * winsA / n:F0}%), B wins {winsB} ({100.0 * winsB / n:F0}%), draws {draws}, timeouts {timeouts}");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "battle duration (decided): mean {0:F1}s, sd {1:F1}s; mean {2:F0} simulation ticks", mean, sd, decidedTicks.Count > 0 ? decidedTicks.Average() : 0));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "measured DPS (net health lost by enemy / duration): A mean {0:F1}, B mean {1:F1}",
                valid.Average(r => r.DpsA), valid.Average(r => r.DpsB)));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "remaining health of winner: mean {0:F0}%",
                valid.Where(r => r.Outcome == "A" || r.Outcome == "B").Select(r => r.Outcome == "A" ? (r.HpStartA > 0 ? 100 * r.HpEndA / r.HpStartA : 0) : (r.HpStartB > 0 ? 100 * r.HpEndB / r.HpStartB : 0)).DefaultIfEmpty(0).Average()));
            var withCost = valid.Where(r => !float.IsNaN(r.ValueDestroyedByA) && !float.IsNaN(r.ValueDestroyedByB)).ToList();
            if (withCost.Count > 0)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "team cost (req + power x {0}): A {1:F0}, B {2:F0}; value destroyed (calculated) mean A {3:F0}, B {4:F0}; trade ratio A:B {5:F2}",
                    Plugin.PowerWeight.Value, withCost[0].CostA, withCost[0].CostB, withCost.Average(r => r.ValueDestroyedByA), withCost.Average(r => r.ValueDestroyedByB),
                    withCost.Average(r => r.ValueDestroyedByB) > 0 ? withCost.Average(r => r.ValueDestroyedByA) / withCost.Average(r => r.ValueDestroyedByB) : double.NaN));
            else sb.AppendLine("cost: unknown (no production route for one of the units on slots A/B)");
            foreach (var id in _host.SquadIdsA.Concat(_host.SquadIdsB).Distinct())
                if (Integration.CostLookup.TryGet(id, out var pc) && pc.BaseOnly) sb.AppendLine($"note: cost of {id} = base unit {pc.PricedAs} only; upgrade cost not included");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "models lost: A mean {0:F1}, B mean {1:F1}", valid.Average(r => r.ModelsLostA), valid.Average(r => r.ModelsLostB)));
            LastSummaryPath = Path.ChangeExtension(_csvPath, ".summary.txt");
            File.WriteAllText(LastSummaryPath, sb.ToString());
            Plugin.Logger.LogInfo("Batch summary:\n" + sb);
            Status = $"Done: A {winsA} / B {winsB} / draw {draws} / timeout {timeouts}, mean {mean:F1}s";
        }
    }
}
