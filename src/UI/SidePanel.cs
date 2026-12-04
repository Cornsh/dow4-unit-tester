using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Always-on one-row panel while a battle runs: "Playing: Faction (slot N)" and a "Control slot M" button that queues
    /// VisionControl.SwitchControl(other), other = the other test slot relative to the local slot (as in the Settings panel).
    /// The faction comes from BattleParticipantSystem.GetFaction(BattleSlotId), read on the sim thread (SelectionBridge).
    /// </summary>
    internal sealed class SidePanel
    {
        internal const float Width = SelectionOverlay.Width;
        internal const float Height = UiStyle.Row + 12f;

        private readonly TesterWindow _w;

        internal SidePanel(TesterWindow w) { _w = w; }

        internal static bool ShouldShow => GameBridge.IsTesterAllowed;

        internal void Draw(float x, float y)
        {
            var rect = new Rect(x, y, Width, Height);
            OverlayHover.Mark(rect);
            UiStyle.Fill(rect, UiStyle.PanelBg);
            UiStyle.Fill(new Rect(x, y, 3f, Height), UiStyle.Accent);

            var local = _w.MySlot;
            var other = _w.EnemySlot;
            var faction = SelectionBridge.FactionName(local);
            var text = local > 0
                ? (faction != null ? $"Playing: {faction} (slot {local})" : $"Playing: slot {local}")
                : "Playing: slot ?";
            const float btnW = 130f;
            var inner = new Rect(x + UiStyle.Pad, y + 6f, Width - 2 * UiStyle.Pad, UiStyle.Row);
            UiStyle.Label(new Rect(inner.x, inner.y, inner.width - btnW - UiStyle.Gap, inner.height), text, UiStyle.Text, text.Length > 26 ? UiStyle.FontSmall : UiStyle.FontNormal, TextAnchor.MiddleLeft, bold: true);   // long faction names fit at the small size
            var oldEnabled = GUI.enabled;
            GUI.enabled = oldEnabled && local > 0 && other > 0 && other != local;
            if (GUI.Button(new Rect(inner.xMax - btnW, inner.y, btnW, inner.height), $"Control slot {(other > 0 ? other.ToString() : "?")}"))
                _w.Enqueue(() =>
                {
                    _w.Status = VisionControl.SwitchControl(other) ? $"Now controlling slot {other}" : $"Switch to slot {other} failed (see log).";
                });
            GUI.enabled = oldEnabled;
        }
    }
}
