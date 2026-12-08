using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DOW4UnitTester.Simulation
{
    /// <summary>
    /// File-driven automation. Every second (main thread) the plugin reads BepInEx/DOW4UnitTester/commands/*.cmd,
    /// queues their lines and renames each file to *.done. Commands run one at a time:
    ///   batch A=&lt;unit id&gt; B=&lt;unit id&gt; [squadsA=1] [squadsB=1] [distance=70] [runs=10] [timeout=120]
    ///   kill            (kill all units of slots A and B)
    ///   spawn id=&lt;unit id&gt; slot=&lt;n&gt; [x=&lt;world x&gt; z=&lt;world z&gt;] [dir=&lt;radians&gt;] [vet=0..5] [health=0.05..1]
    ///                   (default position: screen-centre ground point, facing the camera direction)
    ///   swapowner id=&lt;unit id&gt;|entity=&lt;id&gt;[,&lt;id&gt;...] [mode=auto|queue|direct|respawn] [a=&lt;slot&gt; b=&lt;slot&gt;]
    ///                   (between the tester's slots A/B unless a=/b= are given; mode=direct reproduces the old crash path)
    ///   listupgrades entity=&lt;id&gt;[,&lt;id&gt;...]|id=&lt;unit id&gt; [slot=&lt;battle slot&gt;]   (logs every upgrade option: ids, slot, state, cost)
    ///   upgrade entity=&lt;id&gt;[,...]|id=&lt;unit id&gt; [slot=&lt;battle slot&gt;] upgrade=&lt;upgrade id&gt; [mode=instant|normal|enqueue|sim]
    ///                   (instant = UpgradeSystem.StartInstantUpgrade, normal = Game.StartUpgrade/ReplaceUpgrade paid by the owner;
    ///                    enqueue/sim are probes; slot= limits the targets to units of that battle slot)
    ///   wait s=&lt;seconds&gt; (pause the queue, e.g. between spawn and swapowner)
    /// Lines starting with # are comments. status.json reports state, queue length and the last summary file.
    /// Spawns happen at the current screen centre, as with the window.
    /// </summary>
    internal sealed class CommandFile
    {
        internal interface IHost
        {
            bool BatchRunning { get; }
            string LastSummaryPath { get; }
            bool ApplyAndStartBatch(Dictionary<string, string> args, out string error);
            void KillAll();
        }

        private readonly IHost _host;
        private readonly Queue<string> _queue = new Queue<string>();
        private readonly string _dir, _statusPath;
        private float _nextPoll;
        private float _waitUntil;
        private string _state = "idle", _lastCommand = "", _lastError = "";

        internal CommandFile(IHost host)
        {
            _host = host;
            var root = Path.Combine(BepInEx.Paths.BepInExRootPath, "DOW4UnitTester");
            _dir = Path.Combine(root, "commands");
            _statusPath = Path.Combine(root, "status.json");
            Directory.CreateDirectory(_dir);
        }

        internal void Tick(float now)
        {
            if (now < _nextPoll) return;
            _nextPoll = now + 1f;
            try
            {
                foreach (var file in Directory.GetFiles(_dir, "*.cmd").OrderBy(f => f, StringComparer.Ordinal))
                {
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var t = line.Trim();
                        if (t.Length > 0 && !t.StartsWith("#")) _queue.Enqueue(t);
                    }
                    File.Move(file, file + ".done", true);
                    Plugin.Logger.LogInfo($"Command file read: {Path.GetFileName(file)} (queue {_queue.Count})");
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                Plugin.Logger.LogWarning($"Command file error: {ex.Message}");
            }

            if (!_host.BatchRunning && now >= _waitUntil && _queue.Count > 0) Execute(_queue.Dequeue(), now);
            _state = _host.BatchRunning ? "running" : now < _waitUntil ? "waiting" : (_queue.Count > 0 ? "queued" : "idle");
            WriteStatus();
        }

        private void Execute(string line, float now)
        {
            _lastCommand = line;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var verb = parts[0].ToLowerInvariant();
            var args = parts.Skip(1).Select(p => p.Split(new[] { '=' }, 2)).Where(kv => kv.Length == 2)
                .ToDictionary(kv => kv[0].ToLowerInvariant(), kv => kv[1], StringComparer.OrdinalIgnoreCase);
            Plugin.Logger.LogInfo($"Command: {line}");
            switch (verb)
            {
                case "batch":
                    if (!_host.ApplyAndStartBatch(args, out var error)) { _lastError = error; Plugin.Logger.LogWarning($"batch rejected: {error}"); }
                    else _lastError = "";
                    break;
                case "kill":
                    _host.KillAll();
                    break;
                case "spawn":
                    Report("spawn", Spawn(args, out var spawnError), spawnError);
                    break;
                case "swapowner":
                    Report("swapowner", SwapOwner(args, out var swapError), swapError);
                    break;
                case "listupgrades":
                    Report("listupgrades", Upgrades(args, false, out var listError), listError);
                    break;
                case "upgrade":
                    Report("upgrade", Upgrades(args, true, out var upgradeError), upgradeError);
                    break;
                case "wait":
                    var seconds = Flt(args, "s", 1f, 0f, 600f);
                    _waitUntil = now + seconds;
                    Plugin.Logger.LogInfo($"wait {seconds:F1} s");
                    _lastError = "";
                    break;
                default:
                    _lastError = $"unknown command '{verb}'";
                    Plugin.Logger.LogWarning(_lastError);
                    break;
            }
        }

        private void Report(string verb, bool ok, string error)
        {
            _lastError = ok ? "" : error;
            if (!ok) Plugin.Logger.LogWarning($"{verb} rejected: {error}");
        }

        /// <summary>Main thread: GameBridge.SpawnUnit; the entity id and veterancy follow via Integration.PendingSpawns (logged).</summary>
        private static bool Spawn(Dictionary<string, string> args, out string error)
        {
            error = "";
            if (!args.TryGetValue("id", out var id) || id.Length == 0) { error = "id=<unit identifier> is required"; return false; }
            var slot = Int(args, "slot", 0, 0, 16);
            if (slot <= 0) { error = "slot=<battle slot 1..16> is required"; return false; }
            Vectrics.Vector2D pos;
            float direction;
            if (args.ContainsKey("x") || args.ContainsKey("z"))
            {
                if (!TryFlt(args, "x", out var x) || !TryFlt(args, "z", out var z)) { error = "x= and z= must both be numbers"; return false; }
                pos = Integration.ScreenGround.FromWorld(x, z);
                direction = Flt(args, "dir", 0f, -10f, 10f);
            }
            else if (!Integration.ScreenGround.TryGetCentre(out pos, out direction)) { error = "no camera / ground point for the default position"; return false; }
            else if (args.ContainsKey("dir")) direction = Flt(args, "dir", direction, -10f, 10f);
            var vet = Int(args, "vet", 0, 0, 5);
            var health = Flt(args, "health", 1f, 0.05f, 1f);
            if (!Integration.GameBridge.SpawnUnit(id, slot, pos.X, pos.Y, direction, health)) { error = $"SpawnUnit '{id}' failed (see log)"; return false; }
            Integration.PendingSpawns.Add(slot, vet, $"{id} (command file)");
            Plugin.Logger.LogInfo($"spawn: requested '{id}' slot {slot} at Vector2D ({pos.X:F1},{pos.Y:F1}) dir {direction:F2} health {health:F2} vet {vet}");
            return true;
        }

        /// <summary>Main thread: Integration.SelectionBridge.SwapOwner / SwapOwnerByIdentifier (work runs on the sim thread, logged).</summary>
        private static bool SwapOwner(Dictionary<string, string> args, out string error)
        {
            error = "";
            var window = UI.TesterWindow.Instance;
            var a = Int(args, "a", window.SlotA, 0, 16);
            var b = Int(args, "b", window.SlotB, 0, 16);
            if (a <= 0 || b <= 0 || a == b) { error = $"need two different test slots (A={a}, B={b})"; return false; }
            args.TryGetValue("mode", out var modeText);
            if (!Integration.SelectionBridge.TryParseSwapMode(modeText, out var mode)) { error = $"unknown mode '{modeText}' (auto|queue|direct|respawn)"; return false; }
            if (args.TryGetValue("entity", out var entityText))
            {
                var ids = new List<int>();
                foreach (var part in entityText.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var e)) { error = $"bad entity id '{part}'"; return false; }
                    ids.Add(e);
                }
                if (ids.Count == 0) { error = "entity= is empty"; return false; }
                Plugin.Logger.LogInfo($"swapowner: entities [{string.Join(",", ids)}] between slots {a}/{b}, mode {mode}");
                Integration.SelectionBridge.SwapOwner(ids, a, b, mode);
                return true;
            }
            if (args.TryGetValue("id", out var identifier) && identifier.Length > 0)
            {
                Plugin.Logger.LogInfo($"swapowner: identifier '{identifier}' between slots {a}/{b}, mode {mode}");
                Integration.SelectionBridge.SwapOwnerByIdentifier(identifier, a, b, mode);
                return true;
            }
            error = "id=<unit identifier> or entity=<entity id>[,...] is required";
            return false;
        }

        /// <summary>Main thread: Integration.UpgradeBridge.CommandList / CommandUpgrade (targets resolved and work done on the sim thread, logged).</summary>
        private static bool Upgrades(Dictionary<string, string> args, bool install, out string error)
        {
            error = "";
            var verb = install ? "upgrade" : "listupgrades";
            var slot = Int(args, "slot", 0, 0, 16);
            List<int> ids = null;
            string identifier = null;
            if (args.TryGetValue("entity", out var entityText))
            {
                ids = new List<int>();
                foreach (var part in entityText.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var e)) { error = $"bad entity id '{part}'"; return false; }
                    ids.Add(e);
                }
                if (ids.Count == 0) { error = "entity= is empty"; return false; }
            }
            else if (!args.TryGetValue("id", out identifier) || identifier.Length == 0) { error = "id=<unit identifier> or entity=<entity id>[,...] is required"; return false; }
            var target = ids != null ? $"entities [{string.Join(",", ids)}]" : $"identifier '{identifier}'";
            if (!install)
            {
                Plugin.Logger.LogInfo($"listupgrades: {target}{(slot > 0 ? $" in slot {slot}" : "")}");
                Integration.UpgradeBridge.CommandList(ids, identifier, slot);
                return true;
            }
            if (!args.TryGetValue("upgrade", out var upgrade) || upgrade.Length == 0) { error = "upgrade=<upgrade identifier> is required"; return false; }
            args.TryGetValue("mode", out var modeText);
            if (!Integration.UpgradeBridge.TryParseMode(modeText, out var mode)) { error = $"unknown mode '{modeText}' (instant|normal|enqueue|sim)"; return false; }
            Plugin.Logger.LogInfo($"{verb}: '{upgrade}' on {target}{(slot > 0 ? $" in slot {slot}" : "")}, mode {mode}");
            Integration.UpgradeBridge.CommandUpgrade(ids, identifier, slot, upgrade, mode);
            return true;
        }

        private static bool TryFlt(Dictionary<string, string> args, string key, out float value)
        {
            value = 0f;
            return args.TryGetValue(key, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static float Flt(Dictionary<string, string> args, string key, float def, float min, float max)
            => TryFlt(args, key, out var v) ? Math.Clamp(v, min, max) : def;

        private static int Int(Dictionary<string, string> args, string key, int def, int min, int max)
            => args.TryGetValue(key, out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : def;

        private static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

        private void WriteStatus()
        {
            try
            {
                File.WriteAllText(_statusPath, string.Format(CultureInfo.InvariantCulture,
                    "{{\"state\":\"{0}\",\"queue\":{1},\"lastCommand\":\"{2}\",\"lastError\":\"{3}\",\"lastSummary\":\"{4}\",\"updated\":\"{5:O}\"}}",
                    _state, _queue.Count, Esc(_lastCommand), Esc(_lastError), Esc(_host.LastSummaryPath), DateTime.Now));
            }
            catch { /* status is best effort */ }
        }
    }
}
