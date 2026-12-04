using System;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Shared sizes, colours and drawing helpers for the tester UI. Absolute-position IMGUI only.
    ///
    /// Verified in UnityEngine.IMGUIModule interop (2026-12-02): GUI.Label/Box/Button(Rect, string) and
    /// GUI.Box(Rect, GUIContent, GUIStyle) are native calls; GUI.color/backgroundColor/contentColor/skin/matrix are native
    /// properties; GUIStyle.fontSize/alignment/fontStyle/normal and GUIStyleState.textColor are native;
    /// GUIStyleState.background goes through an injected icall; Texture2D.whiteTexture is native.
    /// GUI.DrawTexture is NOT usable: its overload chain ends in "Method unstripping failed".
    /// GUIStyle has no copy constructor in this build, so skin styles are changed temporarily and restored (BeginFrame/EndFrame).
    /// </summary>
    internal static class UiStyle
    {
        // ---- Sizes (logical pixels, 1080 px high) ----
        internal const float Row = 30f;
        internal const float Pad = 12f;
        internal const float Gap = 8f;          // between controls in a row
        internal const float GroupGap = 16f;    // between groups
        internal const float HeaderH = 26f;
        internal const float TitleH = 36f;
        internal const float Top = 90f;         // clear of the game's top bar
        internal const float RightMargin = 24f;
        internal const float PanelGap = 16f;

        internal const int FontNormal = 15;
        internal const int FontSmall = 12;
        internal const int FontHeader = 15;
        internal const int FontTitle = 17;

        // ---- Colours ----
        internal static readonly Color PanelBg = new Color(0.07f, 0.08f, 0.10f, 0.90f);
        internal static readonly Color TitleBg = new Color(0.16f, 0.19f, 0.25f, 0.95f);
        internal static readonly Color GroupBg = new Color(1f, 1f, 1f, 0.04f);
        internal static readonly Color Accent = new Color(0.98f, 0.72f, 0.20f, 1f);      // amber: headers, selection
        internal static readonly Color SelectedTint = new Color(1.0f, 0.78f, 0.30f, 1f);  // GUI.backgroundColor for selected buttons
        internal static readonly Color Dim = new Color(0.62f, 0.66f, 0.72f, 1f);
        internal static readonly Color Text = new Color(0.92f, 0.93f, 0.95f, 1f);
        internal static readonly Color Ok = new Color(0.55f, 0.90f, 0.55f, 1f);
        internal static readonly Color Warn = new Color(1.0f, 0.55f, 0.45f, 1f);
        internal static readonly Color RowAlt = new Color(1f, 1f, 1f, 0.03f);

        // ---- Solid fill style (white texture tinted with GUI.backgroundColor) ----
        private static GUIStyle _fill;
        private static bool _fillFailed;

        private static GUIStyle FillStyle
        {
            get
            {
                if (_fill != null || _fillFailed) return _fill;
                try
                {
                    var s = new GUIStyle();
                    s.normal.background = Texture2D.whiteTexture;
                    _fill = s;
                }
                catch (Exception ex)
                {
                    _fillFailed = true;
                    Plugin.Logger.LogWarning($"Solid fill style unavailable, falling back to GUI.Box: {ex.Message}");
                }
                return _fill;
            }
        }

        /// <summary>Solid rectangle in the given colour. Does not take mouse input.</summary>
        internal static void Fill(Rect r, Color c)
        {
            var style = FillStyle;
            var oldBg = GUI.backgroundColor;
            GUI.backgroundColor = c;
            try
            {
                if (style != null) GUI.Box(r, GUIContent.none, style);
                else GUI.Box(r, "");
            }
            finally { GUI.backgroundColor = oldBg; }
        }

        // ---- Skin font sizes: set per frame, restored at the end (the skin may be shared with the game) ----
        private static int _oldLabel, _oldButton, _oldToggle, _oldTextField, _oldBox;
        private static TextAnchor _oldLabelAnchor;
        private static TextClipping _oldLabelClipping;
        private static bool _oldLabelWrap, _oldButtonWrap, _oldToggleWrap;
        private static bool _frameActive;

        internal static void BeginFrame()
        {
            var skin = GUI.skin;
            if (skin == null) return;
            _oldLabel = skin.label.fontSize; _oldButton = skin.button.fontSize; _oldToggle = skin.toggle.fontSize;
            _oldTextField = skin.textField.fontSize; _oldBox = skin.box.fontSize;
            _oldLabelAnchor = skin.label.alignment;
            _oldLabelClipping = skin.label.clipping;
            _oldLabelWrap = skin.label.wordWrap; _oldButtonWrap = skin.button.wordWrap; _oldToggleWrap = skin.toggle.wordWrap;
            skin.label.fontSize = FontNormal; skin.button.fontSize = FontNormal; skin.toggle.fontSize = FontNormal;
            skin.textField.fontSize = FontNormal; skin.box.fontSize = FontNormal;
            skin.label.alignment = TextAnchor.MiddleLeft;
            skin.label.clipping = TextClipping.Clip;
            skin.label.wordWrap = false; skin.button.wordWrap = false; skin.toggle.wordWrap = false;   // single-line rows
            _frameActive = true;
        }

        internal static void EndFrame()
        {
            if (!_frameActive) return;
            _frameActive = false;
            var skin = GUI.skin;
            if (skin == null) return;
            skin.label.fontSize = _oldLabel; skin.button.fontSize = _oldButton; skin.toggle.fontSize = _oldToggle;
            skin.textField.fontSize = _oldTextField; skin.box.fontSize = _oldBox;
            skin.label.alignment = _oldLabelAnchor;
            skin.label.clipping = _oldLabelClipping;
            skin.label.wordWrap = _oldLabelWrap; skin.button.wordWrap = _oldButtonWrap; skin.toggle.wordWrap = _oldToggleWrap;
        }

        // ---- Text helpers ----
        internal static void Label(Rect r, string text) => GUI.Label(r, text);

        internal static void Label(Rect r, string text, Color color, int fontSize = FontNormal, TextAnchor anchor = TextAnchor.MiddleLeft, bool bold = false)
        {
            var style = GUI.skin.label;
            var oldSize = style.fontSize;
            var oldAnchor = style.alignment;
            var oldFontStyle = style.fontStyle;
            var oldColor = GUI.contentColor;
            style.fontSize = fontSize;
            style.alignment = anchor;
            if (bold) style.fontStyle = FontStyle.Bold;
            GUI.contentColor = color;
            try { GUI.Label(r, text); }
            finally
            {
                GUI.contentColor = oldColor;
                style.fontSize = oldSize;
                style.alignment = oldAnchor;
                style.fontStyle = oldFontStyle;
            }
        }

        /// <summary>Panel background with a title bar; returns the y below the title bar.</summary>
        internal static float Panel(Rect r, string title, string hint = null)
        {
            Fill(r, PanelBg);
            var bar = new Rect(r.x, r.y, r.width, TitleH);
            Fill(bar, TitleBg);
            Fill(new Rect(r.x, r.y + TitleH - 2f, r.width, 2f), Accent);
            Label(new Rect(r.x + Pad, r.y, r.width - 2 * Pad, TitleH), title, Text, FontTitle, TextAnchor.MiddleLeft, bold: true);
            if (!string.IsNullOrEmpty(hint))
                Label(new Rect(r.x + Pad, r.y, r.width - 2 * Pad, TitleH), hint, Dim, FontSmall, TextAnchor.MiddleRight);
            return r.y + TitleH + Pad;
        }

        /// <summary>Section header: accent text with a thin rule underneath; returns the y below it.</summary>
        internal static float Header(float x, float y, float w, string text)
        {
            Label(new Rect(x, y, w, HeaderH), text.ToUpperInvariant(), Accent, FontHeader, TextAnchor.MiddleLeft, bold: true);
            Fill(new Rect(x, y + HeaderH - 1f, w, 1f), new Color(Accent.r, Accent.g, Accent.b, 0.35f));
            return y + HeaderH + 6f;
        }

        /// <summary>Button drawn with an accent tint when selected.</summary>
        internal static bool ToggleButton(Rect r, string text, bool selected, int fontSize = FontNormal)
        {
            var oldBg = GUI.backgroundColor;
            var oldContent = GUI.contentColor;
            var style = GUI.skin.button;
            var oldSize = style.fontSize;
            style.fontSize = fontSize;
            if (selected)
            {
                Fill(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), Accent);
                GUI.backgroundColor = SelectedTint;
                GUI.contentColor = Color.white;
            }
            try { return GUI.Button(r, text); }
            finally { GUI.backgroundColor = oldBg; GUI.contentColor = oldContent; style.fontSize = oldSize; }
        }

        // ---- Cost badges (placeholder for real game icons): coloured square with a letter + amount ----
        internal static readonly Color ReqColor = new Color(0.95f, 0.62f, 0.15f, 1f);
        internal static readonly Color PowColor = new Color(0.30f, 0.62f, 1.00f, 1f);
        internal static readonly Color OtherColor = new Color(0.40f, 0.85f, 0.40f, 1f);

        internal static string Amount(float v) => Math.Round(v).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Draws the cost as badges left to right inside r (Requisition, Power, other non-zero types); "–" if unknown.</summary>
        internal static void CostBadges(Rect r, Integration.Price price)
        {
            if (price == null) { Label(r, "–", Dim, FontSmall); return; }
            var x = r.x;
            var any = false;
            if (price.Requisition > 0f) { x = Badge(x, r, "R", ReqColor, price.Requisition); any = true; }
            if (price.Power > 0f) { x = Badge(x, r, "P", PowColor, price.Power); any = true; }
            foreach (var (type, amount) in price.Others)
            {
                var name = type.ToString();
                x = Badge(x, r, name.Length > 0 ? name.Substring(0, 1) : "?", OtherColor, amount);
                any = true;
            }
            if (!any) Label(r, "free", Dim, FontSmall);
        }

        private static float Badge(float x, Rect r, string letter, Color color, float amount)
        {
            const float size = 16f;
            if (x + size > r.xMax) return x;
            var by = r.y + (r.height - size) / 2f;
            Fill(new Rect(x, by, size, size), color);
            Label(new Rect(x, by, size, size), letter, Color.black, 11, TextAnchor.MiddleCenter, bold: true);
            var text = Amount(amount);
            var w = 8f + text.Length * 7f;
            Label(new Rect(x + size + 3f, r.y, Math.Min(w, r.xMax - x - size - 3f), r.height), text, Text, FontSmall);
            return x + size + 3f + w;
        }

        /// <summary>"Label  [-] value [+]" stepper; returns -1, 0 or +1.</summary>
        internal static int Stepper(float x, float y, float w, string label, string value)
        {
            const float btn = 34f, valW = 70f;
            Label(new Rect(x, y, w - 2 * btn - valW - 2 * Gap, Row), label);
            var bx = x + w - 2 * btn - valW - Gap;
            var result = 0;
            if (GUI.Button(new Rect(bx, y + 1f, btn, Row - 2f), "-")) result = -1;
            Label(new Rect(bx + btn, y, valW, Row), value, Text, FontNormal, TextAnchor.MiddleCenter, bold: true);
            if (GUI.Button(new Rect(bx + btn + valW, y + 1f, btn, Row - 2f), "+")) result = 1;
            return result;
        }
    }
}
