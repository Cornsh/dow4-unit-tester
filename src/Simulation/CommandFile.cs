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

            if (!_host.BatchRunning && _queue.Count > 0) Execute(_queue.Dequeue());
            _state = _host.BatchRunning ? "running" : (_queue.Count > 0 ? "queued" : "idle");
            WriteStatus();
        }

        private void Execute(string line)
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
                default:
                    _lastError = $"unknown command '{verb}'";
                    Plugin.Logger.LogWarning(_lastError);
                    break;
            }
        }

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
