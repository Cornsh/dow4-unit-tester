using System;
using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Always-on live army value of the two tester slots (ArmyValue snapshot, computed on the sim thread):
    /// compact table Req / Pow / Units per slot plus an expandable per-slot breakdown (unit types ×count, base + upgrades),
    /// capped at MaxDetailLines per slot with "+N more". The slot with the higher total (req + pow) is highlighted.
    /// </summary>
    internal sealed class ArmyPanel
    {
        internal const float Width = 360f;
        private const int MaxDetailLines = 12;
        private const float LineH = 22f;

        private readonly TesterWindow _w;
        private bool _details;
        private float _measured = 140f;   // content height measured on the previous frame
        internal float LastHeight => Plugin.ArmyCollapsed.Value ? UiStyle.TitleH : _measured;

        internal ArmyPanel(TesterWindow w) { _w = w; }

        internal static bool ShouldShow => GameBridge.IsTesterAllowed;

        internal void Draw(float x, float y0, float width = Width)
        {
            var rect = new Rect(x, y0, width, LastHeight);
            OverlayHover.Mark(rect);
            var y = UiStyle.CollapsiblePanel(rect, "Army value", Plugin.ArmyCollapsed, out var folded);
            if (folded) return;
            var pad = UiStyle.Pad;
            var left = x + pad;
            var inner = width - 2 * pad;
            const float colUnits = 50f, colPow = 70f, colReq = 80f;
            var xUnits = left + inner - colUnits;
            var xPow = xUnits - colPow;
            var xReq = xPow - colReq;

            // Column headers with the badge colours.
            UiStyle.Label(new Rect(xReq, y, colReq, LineH), "Req", UiStyle.ReqColor, UiStyle.FontSmall, TextAnchor.MiddleRight, bold: true);
            UiStyle.Label(new Rect(xPow, y, colPow, LineH), "Pow", UiStyle.PowColor, UiStyle.FontSmall, TextAnchor.MiddleRight, bold: true);
            UiStyle.Label(new Rect(xUnits, y, colUnits, LineH), "Units", UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight, bold: true);
            y += LineH;

            var snap = ArmyValue.Current;
            var slots = new[] { _w.SlotA, _w.SlotB };
            float best = -1f; var bestSlot = -1; var tie = false;
            foreach (var s in slots)
                if (snap.Slots.TryGetValue(s, out var v))
                {
                    var t = v.Total.Requisition + v.Total.Power;
                    if (t > best) { best = t; bestSlot = s; tie = false; } else if (t == best) tie = true;
                }

            foreach (var s in slots)
            {
                if (s <= 0) continue;
                snap.Slots.TryGetValue(s, out var v);
                var highlight = !tie && s == bestSlot && best > 0f;
                var r = new Rect(left - 4f, y, inner + 8f, UiStyle.Row);
                if (highlight) UiStyle.Fill(r, new Color(UiStyle.Accent.r, UiStyle.Accent.g, UiStyle.Accent.b, 0.12f));
                var name = $"Slot {s}" + (s == _w.MySlot ? " (you)" : "");
                var color = highlight ? UiStyle.Accent : UiStyle.Text;
                UiStyle.Label(new Rect(left, y, xReq - left, UiStyle.Row), name, color, UiStyle.FontNormal, TextAnchor.MiddleLeft, bold: highlight);
                UiStyle.Label(new Rect(xReq, y, colReq, UiStyle.Row), v != null ? UiStyle.Amount(v.Total.Requisition) : "–", color, UiStyle.FontNormal, TextAnchor.MiddleRight);
                UiStyle.Label(new Rect(xPow, y, colPow, UiStyle.Row), v != null ? UiStyle.Amount(v.Total.Power) : "–", color, UiStyle.FontNormal, TextAnchor.MiddleRight);
                UiStyle.Label(new Rect(xUnits, y, colUnits, UiStyle.Row), v != null ? v.Units.ToString() : "–", color, UiStyle.FontNormal, TextAnchor.MiddleRight);
                y += UiStyle.Row;
                if (v != null && v.Total.Others.Count > 0)
                {
                    var extra = "";
                    foreach (var (type, amount) in v.Total.Others) extra += $"{type} {UiStyle.Amount(amount)}   ";
                    UiStyle.Label(new Rect(left + 12f, y, inner - 12f, LineH), extra.TrimEnd(), UiStyle.OtherColor, UiStyle.FontSmall);
                    y += LineH;
                }
            }

            y += 4f;
            if (UiStyle.Button(new Rect(left, y, 130f, 26f), _details ? "hide details" : "show details", UiStyle.ButtonKind.Ghost, UiStyle.FontSmall)) _details = !_details;
            if (!PriceTable.Built) UiStyle.Label(new Rect(left + 140f, y, inner - 140f, 26f), "prices loading…", UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
            y += 26f + 6f;

            if (_details)
            {
                foreach (var s in slots)
                {
                    if (s <= 0 || !snap.Slots.TryGetValue(s, out var v)) continue;
                    y = UiStyle.Header(left, y, inner, $"Slot {s}");
                    if (v.Groups.Count == 0) { UiStyle.Label(new Rect(left, y, inner, LineH), "no units", UiStyle.Dim, UiStyle.FontSmall); y += LineH; }
                    var shown = Math.Min(v.Groups.Count, MaxDetailLines);
                    for (var i = 0; i < shown; i++)
                    {
                        var g = v.Groups[i];
                        var title = _w.TitleFor(g.Identifier) + (g.Count > 1 ? $" ×{g.Count}" : "");
                        UiStyle.Label(new Rect(left, y, xReq - left, LineH), title, UiStyle.Text, UiStyle.FontSmall);
                        var req = g.Base.Requisition + g.Upgrades.Requisition;
                        var pow = g.Base.Power + g.Upgrades.Power;
                        UiStyle.Label(new Rect(xReq, y, colReq, LineH), g.Unpriced == g.Count ? "?" : UiStyle.Amount(req), UiStyle.Text, UiStyle.FontSmall, TextAnchor.MiddleRight);
                        UiStyle.Label(new Rect(xPow, y, colPow, LineH), g.Unpriced == g.Count ? "?" : UiStyle.Amount(pow), UiStyle.Text, UiStyle.FontSmall, TextAnchor.MiddleRight);
                        var upg = g.Upgrades.Requisition + g.Upgrades.Power > 0f ? $"+upg" : "";
                        UiStyle.Label(new Rect(xUnits, y, colUnits, LineH), upg, UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
                        y += LineH;
                    }
                    if (v.Groups.Count > shown)
                    {
                        UiStyle.Label(new Rect(left, y, inner, LineH), $"+{v.Groups.Count - shown} more", UiStyle.Dim, UiStyle.FontSmall);
                        y += LineH;
                    }
                    y += 6f;
                }
            }
            _measured = y + pad - 6f - y0;
        }
    }
}
