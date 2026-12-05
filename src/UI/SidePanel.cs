using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// One-row panel while a battle runs (with the tester window open, or always if UI.SidePanelAlwaysVisible): "Playing: Faction (slot N)" and a "Control slot M" button that queues
    /// VisionControl.SwitchControl(other), other = the other test slot relative to the local slot (as in the Settings panel).
    /// The faction comes from BattleParticipantSystem.GetFaction(BattleSlotId), read on the sim thread (SelectionBridge).
    /// </summary>
    internal sealed class SidePanel
    {
        internal const float Width = SelectionOverlay.Width;
        private const float FullHeight = UiStyle.Row + 12f;
        /// <summary>Folded (SideCollapsed): a slim HeaderH bar with "> Playing: faction"; click it to unfold.</summary>
        internal static float Height => Plugin.SideCollapsed.Value ? UiStyle.HeaderH : FullHeight;

        private readonly TesterWindow _w;

        internal SidePanel(TesterWindow w) { _w = w; }

        internal static bool ShouldShow => GameBridge.IsTesterAllowed;

        internal void Draw(float x, float y)
        {
            var folded = Plugin.SideCollapsed.Value;
            var height = Height;
            var rect = new Rect(x, y, Width, height);
            OverlayHover.Mark(rect);
            UiStyle.Fill(rect, folded ? UiStyle.TitleBg : UiStyle.PanelBg);
            UiStyle.Outline(rect, UiStyle.PanelBorder);
            UiStyle.Fill(new Rect(x, y, 3f, height), UiStyle.Accent);

            var local = _w.MySlot;
            var other = _w.EnemySlot;
            var faction = SelectionBridge.FactionName(local);
            var text = local > 0
                ? (faction != null ? $"Playing: {faction} (slot {local})" : $"Playing: slot {local}")
                : "Playing: slot ?";
            if (folded)
            {
                // Whole bar unfolds; nothing else is clickable while folded.
                Icons.Chevron(new Rect(x + UiStyle.Pad - 2f, y + (height - 14f) / 2f, 14f, 14f), false, UiStyle.Dim);
                UiStyle.Label(new Rect(x + UiStyle.Pad + 16f, y, Width - 2 * UiStyle.Pad - 16f, height), text, UiStyle.Text, UiStyle.FontSmall, TextAnchor.MiddleLeft, bold: true);
                UiStyle.FoldClick(rect, Plugin.SideCollapsed);
                return;
            }
            const float btnW = 130f;
            var inner = new Rect(x + UiStyle.Pad, y + 6f, Width - 2 * UiStyle.Pad, UiStyle.Row);
            var labelR = new Rect(inner.x, inner.y, inner.width - btnW - UiStyle.Gap, inner.height);
            Icons.Chevron(new Rect(labelR.x - 2f, labelR.y + (labelR.height - 16f) / 2f, 16f, 16f), true, UiStyle.Dim);
            UiStyle.Label(new Rect(labelR.x + 18f, labelR.y, labelR.width - 18f, labelR.height), text, UiStyle.Text, text.Length > 24 ? UiStyle.FontSmall : UiStyle.FontNormal, TextAnchor.MiddleLeft, bold: true);   // long faction names fit at the small size
            // Clicking the label (left of the button, full row height) folds the panel; the button keeps its own clicks.
            UiStyle.FoldClick(new Rect(x, y, labelR.xMax - x, height), Plugin.SideCollapsed);
            var oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && local > 0 && other > 0 && other != local;
            if (UiStyle.Button(new Rect(inner.xMax - btnW, inner.y, btnW, inner.height), $"Control slot {(other > 0 ? other.ToString() : "?")}"))
                _w.Enqueue(() =>
                {
                    _w.Status = VisionControl.SwitchControl(other) ? $"Now controlling slot {other}" : $"Switch to slot {other} failed (see log).";
                });
            GUI.enabled = oldEnabled;
        }
    }
}
