using System;
using System.Collections.Generic;
using System.Text;
using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Small panel for the current in-game selection, independent of the Ctrl+F9 window: "Selected: N units", a summary of
    /// titles, Veterancy [-] L [+], then an owner button labelled by what it does ("Give to enemy" / "Take over" / "Swap sides") and a delete (bin) button,
    /// then an "Upgrades" section (options of the first selected unit with upgrade slots, "Free &amp; instant" toggle). Shown while a battle runs and the
    /// selection contains at least one unit (and for a few seconds after an action, to show its status line).
    /// Reads only SelectionBridge.Current (filled on the sim thread); every action is queued.
    /// Its rect is marked in OverlayHover, which feeds the PickingSystem.OverUI postfix (Hooks), so clicks on the panel do not reach the game.
    /// </summary>
    internal sealed class SelectionOverlay
    {
        internal const float Width = 380f;
        private const float StatusHold = 3f;   // seconds the panel stays after an action emptied the selection

        private readonly TesterWindow _w;
        internal float LastHeight { get; private set; }

        internal SelectionOverlay(TesterWindow w) { _w = w; }

        internal bool ShouldShow
        {
            get
            {
                if (!GameBridge.IsTesterAllowed || !Plugin.ShowSelectionOverlay.Value) return false;
                if (SelectionBridge.Current.Units.Count > 0) return true;
                return SelectionBridge.Status.Length > 0 && SelectionBridge.StatusAge < StatusHold;
            }
        }

        /// <summary>Draws at (x, y) in logical (scaled) coordinates. Call with GUI.matrix scaled and UiStyle.BeginFrame active.</summary>
        internal void Draw(float x, float y0)
        {
            var snap = SelectionBridge.Current;
            var units = snap.Units;
            var pad = UiStyle.Pad;
            var inner = Width - 2 * pad;
            var left = x + pad;
            var row = UiStyle.Row;
            var status = SelectionBridge.StatusAge < StatusHold ? SelectionBridge.Status : "";
            var upgradeSource = UpgradeSource(units);
            var height = UiStyle.TitleH + pad + (units.Count > 0 ? 24f + 6f + 2 * (row + 6f) : 0f) + UpgradesHeight(upgradeSource)
                         + (status.Length > 0 ? 22f : 0f) + pad - 6f;
            if (Plugin.SelectionCollapsed.Value) height = UiStyle.TitleH;
            var rect = new Rect(x, y0, Width, height);
            LastHeight = height;

            OverlayHover.Mark(rect);

            var y = UiStyle.CollapsiblePanel(rect, units.Count > 0 ? $"Selected: {SelectionBridge.Plural(units.Count)}" : "Selection",
                Plugin.SelectionCollapsed, out var folded);
            if (folded) return;
            if (units.Count > 0)
            {
                UiStyle.Label(new Rect(left, y, inner, 24f), Summary(units, inner), UiStyle.Dim, UiStyle.FontSmall);
                y += 24f + 6f;

                // Veterancy [-] L [+]
                UiStyle.Label(new Rect(left, y, 80f, row), "Veterancy");
                var bx = left + 82f;
                var ids = Ids(units);
                var anyVet = false;
                foreach (var u in units) anyVet |= u.HasVeterancy;
                var oldEnabled = GUI.enabled;
                GUI.enabled = oldEnabled && anyVet;
                if (UiStyle.Button(new Rect(bx, y + 1f, 32f, row - 2f), "-")) _w.Enqueue(() => SelectionBridge.ChangeVeterancy(ids, -1));
                UiStyle.Label(new Rect(bx + 32f, y, 56f, row), LevelText(units), UiStyle.Text, UiStyle.FontNormal, TextAnchor.MiddleCenter, bold: true);
                if (UiStyle.Button(new Rect(bx + 88f, y + 1f, 32f, row - 2f), "+")) _w.Enqueue(() => SelectionBridge.ChangeVeterancy(ids, +1));
                GUI.enabled = oldEnabled;
                y += row + 6f;

                // Second row: owner button (label says what happens) and delete.
                var delR = new Rect(left + inner - 44f, y, 44f, row);
                var swapR = new Rect(left, y, delR.x - UiStyle.Gap - left, row);
                var slotA = _w.SlotA;
                var slotB = _w.SlotB;
                GUI.enabled = oldEnabled && slotA > 0 && slotB > 0;
                if (UiStyle.Button(swapR, SwapLabel(units))) _w.Enqueue(() => SelectionBridge.SwapOwner(ids, slotA, slotB));
                GUI.enabled = oldEnabled;
                if (DeleteButton(delR)) _w.Enqueue(() => SelectionBridge.Delete(ids));
                y += row + 6f;

                if (upgradeSource != null) y = DrawUpgrades(left, y, inner, units, upgradeSource);
            }
            if (status.Length > 0)
                UiStyle.Label(new Rect(left, y, inner, 22f), status, UiStyle.Ok, UiStyle.FontSmall);
        }

        // ---- Upgrades ----
        //
        // Multi-select: the list shows the options of the FIRST selected unit that has upgrade slots; a click installs that option
        // (by identifier) on every selected unit that offers it, each in its own owner's battle slot (UpgradeBridge.Install).
        // States: installed = amber (selected style), available = normal button, locked/conditions not met = dim (Ghost while
        // "Free & instant" is on, so it can still be forced; disabled otherwise). "1/4" = installed in 1 of 4 member slots.
        // Stable IMGUI IDs: the section is drawn after every other control of the panel; pass 1 draws all buttons, pass 2 the
        // labels and cost badges (whose fill count varies with the price), so no button ID depends on price data.

        private const float UpgBtnH = 38f;
        private const float UpgGap = 4f;
        private const int UpgCols = 2;

        private static SelectionBridge.UnitInfo UpgradeSource(List<SelectionBridge.UnitInfo> units)
        {
            foreach (var u in units) if (u.Upgrades != null && u.Upgrades.Count > 0) return u;
            return null;
        }

        private static float UpgradesHeight(SelectionBridge.UnitInfo source)
        {
            if (source == null) return 0f;
            var rows = (source.Upgrades.Count + UpgCols - 1) / UpgCols;
            return UiStyle.Row + rows * (UpgBtnH + UpgGap) + 6f;
        }

        private float DrawUpgrades(float left, float y, float inner, List<SelectionBridge.UnitInfo> units, SelectionBridge.UnitInfo source)
        {
            var row = UiStyle.Row;
            var title = units.Count > 1 ? $"Upgrades: {_w.TitleFor(source.Identifier)}" : "Upgrades";
            const float toggleW = 136f;
            UiStyle.Label(new Rect(left, y, inner - toggleW - UiStyle.Gap, row), Ellipsize(title, inner - toggleW - UiStyle.Gap), UiStyle.Accent, UiStyle.FontSmall, bold: true);
            var free = UiStyle.Checkbox(new Rect(left + inner - toggleW, y, toggleW, row), UpgradeBridge.FreeInstant, "Free & instant");
            if (free != UpgradeBridge.FreeInstant)
            {
                UpgradeBridge.FreeInstant = free;
                Plugin.Logger.LogInfo($"Upgrades: Free & instant {(free ? "ON (UpgradeSystem.StartInstantUpgrade)" : "OFF (Game.StartUpgrade, paid by the owner)")}");
            }
            y += row;

            var options = source.Upgrades;
            var w = (inner - (UpgCols - 1) * UiStyle.Gap) / UpgCols;
            var oldEnabled = GUI.enabled;
            // Pass 1: buttons (fixed control count per option).
            for (var i = 0; i < options.Count; i++)
            {
                var o = options[i];
                var r = OptionRect(left, y, w, i);
                var installed = o.InstalledCount > 0 && !o.Upgrading && o.FullyInstalled;
                var locked = !o.Available && o.InstalledCount == 0 && !o.Upgrading;
                bool clicked;
                if (installed) clicked = UiStyle.ToggleButton(r, "", true);
                else if (locked)
                {
                    GUI.enabled = oldEnabled && free;
                    clicked = UiStyle.Button(r, "", UiStyle.ButtonKind.Ghost);
                    GUI.enabled = oldEnabled;
                }
                else clicked = UiStyle.Button(r, "");
                if (!clicked) continue;
                if (installed) { SelectionBridge.Status = $"{UpgradeBridge.DisplayName(o.Identifier)} is already installed"; continue; }
                var ident = o.Identifier;
                var snapshot = new List<SelectionBridge.UnitInfo>(units);
                var useInstant = free;
                _w.Enqueue(() => UpgradeBridge.Install(snapshot, ident, useInstant));
            }
            // Pass 2: names, state suffix and cost badges.
            for (var i = 0; i < options.Count; i++)
            {
                var o = options[i];
                var r = OptionRect(left, y, w, i);
                var installed = o.InstalledCount > 0 && !o.Upgrading && o.FullyInstalled;
                var locked = !o.Available && o.InstalledCount == 0 && !o.Upgrading;
                var color = installed ? UiStyle.Ink : locked ? (free ? UiStyle.Dim : new Color(UiStyle.Dim.r, UiStyle.Dim.g, UiStyle.Dim.b, 0.55f)) : UiStyle.Text;
                var suffix = o.Upgrading ? " ..." : o.SlotCount > 1 ? $" {o.InstalledCount}/{o.SlotCount}" : "";
                var name = Ellipsize(UpgradeBridge.DisplayName(o.Identifier), r.width - 12f - suffix.Length * 7f) + suffix;
                UiStyle.Label(new Rect(r.x + 6f, r.y + 1f, r.width - 10f, 19f), name, color, UiStyle.FontSmall, bold: installed);
                UiStyle.CostBadges(new Rect(r.x + 6f, r.y + 19f, r.width - 10f, 17f), o.Price);
            }
            var rows = (options.Count + UpgCols - 1) / UpgCols;
            return y + rows * (UpgBtnH + UpgGap) + 6f;
        }

        private static Rect OptionRect(float left, float y, float w, int i)
            => new Rect(left + (i % UpgCols) * (w + UiStyle.Gap), y + (i / UpgCols) * (UpgBtnH + UpgGap), w, UpgBtnH);

        private static string Ellipsize(string text, float width)
        {
            var max = Math.Max(4, (int)(width / 6.4f));
            return text.Length <= max ? text : text.Substring(0, max - 1).TrimEnd() + "…";
        }

        /// <summary>Danger button with a bin icon made of solid fills (lid, handle, body with three slots).</summary>
        private static bool DeleteButton(Rect r)
        {
            var clicked = UiStyle.Button(r, "", UiStyle.ButtonKind.Danger);
            var c = UiStyle.Hover(r) ? Color.white : UiStyle.DangerText;
            var cx = r.x + r.width / 2f;
            var top = r.y + 6f;
            UiStyle.Fill(new Rect(cx - 3f, top, 6f, 2f), c);            // handle
            UiStyle.Fill(new Rect(cx - 8f, top + 2f, 16f, 2f), c);      // lid
            var body = new Rect(cx - 6f, top + 5f, 12f, r.height - 14f);
            UiStyle.Fill(new Rect(body.x, body.y, 1.5f, body.height), c);              // left wall
            UiStyle.Fill(new Rect(body.xMax - 1.5f, body.y, 1.5f, body.height), c);    // right wall
            UiStyle.Fill(new Rect(body.x, body.yMax - 1.5f, body.width, 1.5f), c);     // bottom
            for (var i = 0; i < 2; i++)                                                // inner slots
                UiStyle.Fill(new Rect(body.x + 3.75f + i * 3f, body.y + 2f, 1.5f, body.height - 5f), c);
            return clicked;
        }

        /// <summary>"Give to enemy (slot N)" if all selected units are mine, "Take over (slot M)" if all are the other slot's, else "Swap sides".</summary>
        private string SwapLabel(List<SelectionBridge.UnitInfo> units)
        {
            var mine = _w.MySlot;
            var other = _w.EnemySlot;
            bool allMine = true, allOther = true;
            foreach (var u in units)
            {
                if (u.Slot != mine) allMine = false;
                if (u.Slot != other) allOther = false;
            }
            if (allMine && other > 0) return $"Give to enemy (slot {other})";
            if (allOther && mine > 0) return $"Take over (slot {mine})";
            return "Swap sides";
        }

        private static List<int> Ids(List<SelectionBridge.UnitInfo> units)
        {
            var ids = new List<int>(units.Count);
            foreach (var u in units) ids.Add(u.EntityId);
            return ids;
        }

        private static string LevelText(List<SelectionBridge.UnitInfo> units)
        {
            int min = int.MaxValue, max = int.MinValue;
            foreach (var u in units)
            {
                if (!u.HasVeterancy) continue;
                min = Math.Min(min, u.Level);
                max = Math.Max(max, u.Level);
            }
            if (min == int.MaxValue) return "n/a";
            return min == max ? min.ToString() : $"{min}–{max}";
        }

        /// <summary>"Intercessor Squad ×2, Terminators", truncated with "…".</summary>
        private string Summary(List<SelectionBridge.UnitInfo> units, float width)
        {
            var order = new List<string>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var u in units)
            {
                var title = _w.TitleFor(u.Identifier);
                if (!counts.ContainsKey(title)) { counts[title] = 0; order.Add(title); }
                counts[title]++;
            }
            var sb = new StringBuilder();
            foreach (var t in order)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(t);
                if (counts[t] > 1) sb.Append(" ×").Append(counts[t]);
            }
            var text = sb.ToString();
            var max = Math.Max(8, (int)(width / 6.4f));
            return text.Length <= max ? text : text.Substring(0, max - 1).TrimEnd(' ', ',') + "…";
        }
    }
}
