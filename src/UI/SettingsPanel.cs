using System;
using System.Globalization;
using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// "Settings" panel: global toolbox in labelled groups (View, Control, Resources, Next spawn, Cleanup).
    /// Every change that touches game code is queued through TesterWindow.Enqueue and runs in the Update hook.
    /// </summary>
    internal sealed class SettingsPanel
    {
        internal const float Width = 360f;
        private static readonly float[] RequestedSpeeds = { 0.5f, 1.0f, 2.0f, 5.0f, 10.0f };   // game allows up to 5 (PossibleTimeScales); 10 is appended by GameBridge.EnsureSpeed

        private readonly TesterWindow _w;
        private float _height = 640f;   // measured on the previous frame, so the background fits the content
        internal float Height => Plugin.SettingsCollapsed.Value ? UiStyle.TitleH : _height;

        internal SettingsPanel(TesterWindow w) { _w = w; }

        internal void Draw(float x, float y0, float width = Width)
        {
            var pad = UiStyle.Pad;
            var inner = width - 2 * pad;
            var left = x + pad;
            var row = UiStyle.Row;
            var panelRect = new Rect(x, y0, width, Height);
            OverlayHover.Mark(panelRect);   // clicks over the panel do not reach the game (PickingSystem.OverUI postfix)
            var y = UiStyle.CollapsiblePanel(panelRect, "Settings", Plugin.SettingsCollapsed, out var folded, $"{_w.ToggleKeyName} closes");
            if (folded) return;   // _height keeps the last measured content height for unfolding

            var battle = GameBridge.IsBattleRunning;
            UiStyle.Label(new Rect(left, y, inner, 22f),
                battle ? $"Battle running  ·  you control slot {SlotText(_w.MySlot)}" : "No battle running", UiStyle.Dim, UiStyle.FontSmall);
            y += 22f + UiStyle.Gap;

            // ---- View ----
            y = UiStyle.Header(left, y, inner, "View");
            var fogNow = VisionControl.FogEnabled;
            var fogWanted = UiStyle.Checkbox(new Rect(left, y + 2f, inner, row - 4f), fogNow, "Fog of war");
            if (fogWanted != fogNow) _w.Enqueue(() => VisionControl.SetFog(fogWanted));
            y += row + 4f;
            var selNow = Plugin.ShowSelectionOverlay.Value;
            var selWanted = UiStyle.Checkbox(new Rect(left, y + 2f, inner, row - 4f), selNow, "Selected-units panel");
            if (selWanted != selNow) Plugin.ShowSelectionOverlay.Value = selWanted;
            y += row + 4f;
            var hsNow = Plugin.SpawnSectionsHorizontal.Value;
            var hsWanted = UiStyle.Checkbox(new Rect(left, y + 2f, inner, row - 4f), hsNow, "Spawn lists as horizontal tabs");
            if (hsWanted != hsNow) Plugin.SpawnSectionsHorizontal.Value = hsWanted;
            y += row + 4f;

            var speeds = GameBridge.GetSpeeds();
            var si = GameBridge.CurrentSpeedIndex;
            var haveSpeed = speeds.Length > 0 && si >= 0 && si < speeds.Length;
            UiStyle.Label(new Rect(left, y, inner * 0.5f, row), "Game speed");
            UiStyle.Label(new Rect(left + inner * 0.5f, y, inner * 0.5f, row),
                haveSpeed ? $"in effect: x{speeds[si].ToString("0.##", CultureInfo.InvariantCulture)}" : "in effect: n/a",
                UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
            y += row;
            var bw = (inner - UiStyle.Gap * (RequestedSpeeds.Length - 1)) / RequestedSpeeds.Length;
            for (var i = 0; i < RequestedSpeeds.Length; i++)
            {
                var req = RequestedSpeeds[i];
                var selected = haveSpeed && Math.Abs(speeds[si] - req) < 0.01f;
                var label = req.ToString("0.##", CultureInfo.InvariantCulture) + "x";
                if (UiStyle.ToggleButton(new Rect(left + i * (bw + UiStyle.Gap), y, bw, row), label, selected))
                    _w.Enqueue(() => GameBridge.SetSpeed(req));
            }
            y += row + UiStyle.GroupGap;

            // ---- Control ----
            y = UiStyle.Header(left, y, inner, "Control");
            var local = _w.MySlot;
            var other = _w.EnemySlot;
            var oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && battle && local > 0;
            UiStyle.Label(new Rect(left, y, inner, 22f), $"You control slot {SlotText(local)}", UiStyle.Dim, UiStyle.FontSmall);
            y += 22f;
            if (UiStyle.Button(new Rect(left, y, inner, row), $"Control slot {SlotText(other)} instead"))
                _w.Enqueue(() => VisionControl.SwitchControl(other));
            GUI.enabled = oldEnabled;
            y += row + UiStyle.Gap;
            var half = (inner - UiStyle.Gap) / 2f;
            DrawAiToggle(new Rect(left, y + 2f, half, row - 4f), _w.SlotA);
            DrawAiToggle(new Rect(left + half + UiStyle.Gap, y + 2f, half, row - 4f), _w.SlotB);
            y += row + 4f;
            y += UiStyle.GroupGap;

            // ---- Resources (Game.AddResource acts on the local player's slot) ----
            y = UiStyle.Header(left, y, inner, "Resources");
            UiStyle.Label(new Rect(left, y, inner, 22f), $"adds to the side you control (slot {SlotText(local)})", UiStyle.Dim, UiStyle.FontSmall);
            y += 22f + 4f;
            var rw = (inner - UiStyle.Gap * 2) / 3f;
            GUI.enabled = oldEnabled && battle && local > 0;
            if (UiStyle.Button(new Rect(left, y, rw, row), "+9999 Req")) QueueResources(local, true, false);
            if (UiStyle.Button(new Rect(left + rw + UiStyle.Gap, y, rw, row), "+9999 Power")) QueueResources(local, false, true);
            if (UiStyle.Button(new Rect(left + 2 * (rw + UiStyle.Gap), y, rw, row), "+9999 Both")) QueueResources(local, true, true);
            GUI.enabled = oldEnabled;
            y += row + 4f;
            var waaagh = UiStyle.Checkbox(new Rect(left, y + 2f, inner - 90f, row - 4f), _w.FullWaaagh, "Full Waaagh (keep topped up)");
            if (waaagh != _w.FullWaaagh) _w.FullWaaagh = waaagh;
            UiStyle.Label(new Rect(left + inner - 90f, y, 90f, row), "Orks only", UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
            y += row + UiStyle.GroupGap;

            // ---- Next spawn ----
            y = UiStyle.Header(left, y, inner, "Next spawn");
            var dv = UiStyle.Stepper(left, y, inner, "Veterancy", _w.SpawnVeterancy.ToString(CultureInfo.InvariantCulture));
            if (dv != 0) _w.SpawnVeterancy = Math.Clamp(_w.SpawnVeterancy + dv, 0, 5);
            y += row + 4f;
            var healthPct = (int)Math.Round(_w.SpawnHealth * 100f);
            var dh = UiStyle.Stepper(left, y, inner, "Starting health", $"{healthPct}%");
            if (dh != 0) _w.SpawnHealth = Math.Clamp(healthPct + dh * 10, 10, 100) / 100f;
            y += row + UiStyle.GroupGap;

            // ---- Cleanup ----
            y = UiStyle.Header(left, y, inner, "Cleanup");
            GUI.enabled = oldEnabled && battle && _w.SlotA > 0;
            if (UiStyle.Button(new Rect(left, y, inner, row), $"Remove all units  —  slot {SlotText(_w.SlotA)}", UiStyle.ButtonKind.Danger))
                _w.RequestKillAll(_w.SlotA);
            y += row + UiStyle.Gap;
            GUI.enabled = oldEnabled && battle && _w.SlotB > 0;
            if (UiStyle.Button(new Rect(left, y, inner, row), $"Remove all units  —  slot {SlotText(_w.SlotB)}", UiStyle.ButtonKind.Danger))
                _w.RequestKillAll(_w.SlotB);
            GUI.enabled = oldEnabled;
            y += row + pad;

            _height = y - y0;
        }

        private void QueueResources(int slot, bool requisition, bool power)
        {
            _w.Enqueue(() =>
            {
                var okReq = !requisition || GameBridge.AddResource(KingArt.BattleLib.Resources.ResourceType.Requisition, 9999f);
                var okPow = !power || GameBridge.AddResource(KingArt.BattleLib.Resources.ResourceType.Power, 9999f);
                var what = requisition && power ? "Requisition and Power" : requisition ? "Requisition" : "Power";
                _w.Status = okReq && okPow ? $"+9999 {what} for slot {slot}" : $"Adding {what} failed (see log).";
            });
        }

        /// <summary>Checkbox showing whether the skirmish AI of a slot is on; toggling queues Enable/Disable (sim thread).</summary>
        private void DrawAiToggle(Rect r, int slot)
        {
            if (slot <= 0) { UiStyle.Label(new Rect(r.x + 28f, r.y, r.width - 28f, r.height), "AI slot ?", UiStyle.Dim); return; }
            var aiOn = !AiControl.IsDisabled(slot);
            var wanted = UiStyle.Checkbox(r, aiOn, $"AI slot {slot}");
            if (wanted == aiOn) return;
            if (wanted) _w.Enqueue(() => AiControl.Enable(slot, KingArt.BattleLib.Config.OperatorConfigs.AIDifficulty.Easy));
            else _w.Enqueue(() => AiControl.Disable(slot));
        }

        private static string SlotText(int slot) => slot > 0 ? slot.ToString(CultureInfo.InvariantCulture) : "?";
    }
}
