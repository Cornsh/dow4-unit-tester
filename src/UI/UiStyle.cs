using System;
using BepInEx.Configuration;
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

        // ---- Colours (modern dark flat: near-black slate panels, slate surfaces, amber identity) ----
        internal static readonly Color PanelBg = new Color(0.06f, 0.07f, 0.09f, 0.94f);
        internal static readonly Color PanelBorder = new Color(1f, 1f, 1f, 0.07f);
        internal static readonly Color TitleBg = new Color(0.10f, 0.12f, 0.15f, 0.97f);
        internal static readonly Color TitleHoverBg = new Color(0.13f, 0.15f, 0.19f, 0.98f);
        internal static readonly Color GroupBg = new Color(0f, 0f, 0f, 0.22f);           // inset areas (spawn list)
        internal static readonly Color Accent = new Color(0.98f, 0.72f, 0.20f, 1f);      // amber: headers, selection
        internal static readonly Color SelectedTint = new Color(1.0f, 0.78f, 0.30f, 1f);  // hover of selected (amber) buttons
        internal static readonly Color Dim = new Color(0.60f, 0.64f, 0.71f, 1f);
        internal static readonly Color Text = new Color(0.92f, 0.93f, 0.95f, 1f);
        internal static readonly Color Ink = new Color(0.08f, 0.08f, 0.10f, 1f);         // text on amber fills
        internal static readonly Color Ok = new Color(0.55f, 0.90f, 0.55f, 1f);
        internal static readonly Color Warn = new Color(1.0f, 0.55f, 0.45f, 1f);
        internal static readonly Color RowAlt = new Color(1f, 1f, 1f, 0.025f);
        internal static readonly Color RowHover = new Color(0.18f, 0.21f, 0.26f, 0.95f);
        internal static readonly Color Divider = new Color(1f, 1f, 1f, 0.08f);
        // Surfaces: buttons, inputs, checkbox boxes.
        internal static readonly Color Surface = new Color(0.13f, 0.15f, 0.19f, 1f);
        internal static readonly Color SurfaceHover = new Color(0.18f, 0.21f, 0.26f, 1f);
        internal static readonly Color SurfaceBorder = new Color(1f, 1f, 1f, 0.07f);
        internal static readonly Color SurfaceBorderHover = new Color(1f, 1f, 1f, 0.16f);
        internal static readonly Color Highlight = new Color(1f, 1f, 1f, 0.04f);         // 1 px top highlight on surfaces
        internal static readonly Color Danger = new Color(0.85f, 0.30f, 0.28f, 1f);
        internal static readonly Color DangerText = new Color(1f, 0.74f, 0.71f, 1f);
        // Accordion section headers: flat steel-blue bars, clearly different from the slate buttons.
        internal static readonly Color SectionBg = new Color(0.11f, 0.22f, 0.30f, 0.95f);
        internal static readonly Color SectionHoverBg = new Color(0.15f, 0.29f, 0.39f, 0.98f);
        internal static readonly Color SectionOpenBg = new Color(0.19f, 0.37f, 0.50f, 1f);
        internal static readonly Color SectionStripe = new Color(0.35f, 0.62f, 0.78f, 1f);
        private static readonly Color Clear = new Color(0f, 0f, 0f, 0f);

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

        // ---- Primitives ----
        // Every helper below issues the same number of Fill calls whatever its state (hover, selected, enabled): a Fill is a
        // GUI.Box and takes a control ID, so a varying count would shift the IDs of later controls (the search field's
        // keyboard focus, button hot control) between events. Unused layers are drawn with a transparent colour instead.

        /// <summary>1 px (or t px) outline inside r.</summary>
        internal static void Outline(Rect r, Color c, float t = 1f)
        {
            Fill(new Rect(r.x, r.y, r.width, t), c);
            Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
            Fill(new Rect(r.x, r.y + t, t, r.height - 2 * t), c);
            Fill(new Rect(r.xMax - t, r.y + t, t, r.height - 2 * t), c);
        }

        internal static bool Hover(Rect r)
        {
            var e = Event.current;
            return e != null && GUI.enabled && r.Contains(e.mousePosition);
        }

        private static Color A(Color c, float a) => new Color(c.r, c.g, c.b, a);

        /// <summary>GUI.Button with its skin background tinted fully transparent: keeps IMGUI click semantics (fires on mouse-up
        /// inside the rect, respects GUI.enabled) while the caller draws the visuals.</summary>
        internal static bool InvisibleButton(Rect r)
        {
            var oldBg = GUI.backgroundColor;
            GUI.backgroundColor = Clear;
            try { return GUI.Button(r, ""); }
            finally { GUI.backgroundColor = oldBg; }
        }

        /// <summary>Panel background with a title bar; returns the y below the title bar.</summary>
        internal static float Panel(Rect r, string title, string hint = null) => PanelCore(r, title, hint, null, false);

        private static float PanelCore(Rect r, string title, string hint, string chevron, bool hoverBar)
        {
            Fill(r, PanelBg);
            var bar = new Rect(r.x, r.y, r.width, TitleH);
            Fill(bar, hoverBar && Hover(bar) ? TitleHoverBg : TitleBg);
            Fill(new Rect(r.x, r.y + TitleH - 2f, r.width, 2f), Accent);
            Outline(r, PanelBorder);
            var tx = r.x + Pad;
            if (chevron != null)
            {
                Icons.Chevron(new Rect(tx - 2f, r.y + (TitleH - 2f - 18f) / 2f, 18f, 18f), chevron == "v", Dim);
                tx += 20f;
            }
            Label(new Rect(tx, r.y, r.xMax - Pad - tx, TitleH - 2f), title, Text, FontTitle, TextAnchor.MiddleLeft, bold: true);
            if (!string.IsNullOrEmpty(hint))
                Label(new Rect(r.x + Pad, r.y, r.width - 2 * Pad, TitleH - 2f), hint, Dim, FontSmall, TextAnchor.MiddleRight);
            return r.y + TitleH + Pad;
        }

        /// <summary>
        /// Panel whose title bar folds it: draws the full panel, or only the title bar while collapsed.Value is true, with a
        /// "v" / ">" indicator. folded = the state this panel was drawn with (a click toggles the entry for the next event).
        /// The caller marks the reduced rect in OverlayHover, so the title bar is always inside the marked area.
        /// </summary>
        internal static float CollapsiblePanel(Rect r, string title, ConfigEntry<bool> collapsed, out bool folded, string hint = null)
        {
            folded = collapsed.Value;
            if (TabBody)
            {
                // Horizontal tab mode: the tab bar (TabBar) occupies the title area; draw only the body below it.
                if (folded) return r.y + TitleH;
                var body = new Rect(r.x, r.y + TitleH, r.width, Math.Max(0f, r.height - TitleH));
                Fill(body, PanelBg);
                Outline(body, PanelBorder);
                return r.y + TitleH + Pad;
            }
            var bar = new Rect(r.x, r.y, r.width, TitleH);
            var y = PanelCore(folded ? bar : r, title, hint, folded ? ">" : "v", true);
            FoldClick(bar, collapsed);
            return y;
        }

        /// <summary>While true, CollapsiblePanel draws no title bar (the panels sit under a horizontal TabBar).</summary>
        internal static bool TabBody;

        /// <summary>
        /// Horizontal tab row for the main column (Spawn / Settings / Army value). One tab open at a time; clicking the open
        /// tab folds it, so only the row stays. State lives in the panels' Collapsed config entries.
        /// </summary>
        internal static void TabBar(Rect r, string[] titles, ConfigEntry<bool>[] collapsed)
        {
            var e = Event.current;
            var open = -1;
            for (var i = 0; i < collapsed.Length; i++)
                if (!collapsed[i].Value) { if (open < 0) open = i; else collapsed[i].Value = true; }
            Fill(r, TitleBg);
            var w = r.width / titles.Length;
            for (var i = 0; i < titles.Length; i++)
            {
                var tr = new Rect(r.x + i * w, r.y, w, r.height);
                var active = i == open;
                var cell = new Rect(tr.x + (i > 0 ? 1f : 0f), tr.y, tr.width - (i > 0 ? 1f : 0f), tr.height);
                Fill(cell, active ? SectionOpenBg : Hover(tr) ? SectionHoverBg : SectionBg);
                Fill(new Rect(tr.x, tr.yMax - 3f, tr.width, 3f), active ? Accent : Color.clear);
                Icons.Chevron(new Rect(tr.x + 8f, tr.y + (tr.height - 18f) / 2f, 18f, 18f), active, active ? Color.white : Dim);
                Label(new Rect(tr.x + 28f, tr.y, tr.width - 32f, tr.height), titles[i], active ? Color.white : Text, FontNormal,
                    TextAnchor.MiddleLeft, bold: true);
                if (e != null && e.type == EventType.MouseDown && e.button == 0 && tr.Contains(e.mousePosition))
                {
                    collapsed[i].Value = !collapsed[i].Value;
                    if (!collapsed[i].Value)
                        for (var j = 0; j < collapsed.Length; j++)
                            if (j != i && !collapsed[j].Value) collapsed[j].Value = true;
                    e.Use();
                }
            }
            Outline(r, PanelBorder);
        }

        /// <summary>Left click inside r toggles the entry (saved by BepInEx); the event is consumed. Returns true if toggled.</summary>
        internal static bool FoldClick(Rect r, ConfigEntry<bool> collapsed)
        {
            var e = Event.current;
            if (e == null || e.type != EventType.MouseDown || e.button != 0 || !r.Contains(e.mousePosition)) return false;
            collapsed.Value = !collapsed.Value;
            if (!collapsed.Value) FoldOthersInGroup(collapsed);
            e.Use();
            return true;
        }

        /// <summary>
        /// Accordion group (Spawn, Settings, Army value): opening one folds the others, like the Spawn panel's sections.
        /// Off when UI.ExclusivePanels is false.
        /// </summary>
        internal static void FoldOthersInGroup(ConfigEntry<bool> opened)
        {
            if (!Plugin.ExclusivePanels.Value) return;
            var group = new[] { Plugin.SpawnCollapsed, Plugin.SettingsCollapsed, Plugin.ArmyCollapsed };
            if (Array.IndexOf(group, opened) < 0) return;
            foreach (var entry in group)
                if (entry != opened && !entry.Value) entry.Value = true;
        }

        /// <summary>Section header: small dim uppercase label over a thin divider with a short amber tick; returns the y below it.</summary>
        internal static float Header(float x, float y, float w, string text)
        {
            Label(new Rect(x, y, w, HeaderH - 3f), text.ToUpperInvariant(), Dim, FontSmall, TextAnchor.MiddleLeft, bold: true);
            Fill(new Rect(x, y + HeaderH - 1f, w, 1f), Divider);
            Fill(new Rect(x, y + HeaderH - 1f, 18f, 1f), A(Accent, 0.85f));
            return y + HeaderH + 6f;
        }

        internal enum ButtonKind { Normal, Primary, Danger, Ghost }

        /// <summary>Flat button. Normal = slate surface; Primary = amber outline + amber text; Danger = red-tinted, solid red on
        /// hover; Ghost = no surface until hovered.</summary>
        internal static bool Button(Rect r, string text, ButtonKind kind = ButtonKind.Normal, int fontSize = FontNormal)
            => DrawButton(r, text, kind, false, fontSize);

        /// <summary>Selectable button (tabs, owner, speed): selected = solid amber with dark text.</summary>
        internal static bool ToggleButton(Rect r, string text, bool selected, int fontSize = FontNormal)
            => DrawButton(r, text, ButtonKind.Normal, selected, fontSize);

        private static bool DrawButton(Rect r, string text, ButtonKind kind, bool selected, int fontSize)
        {
            var enabled = GUI.enabled;
            var hover = Hover(r);
            Color border, bg, top, fg;
            if (selected)
            {
                bg = hover ? SelectedTint : Accent; border = bg; top = new Color(1f, 1f, 1f, 0.18f); fg = Ink;
            }
            else switch (kind)
            {
                case ButtonKind.Primary:
                    bg = hover ? A(Accent, 0.26f) : A(Accent, 0.14f); border = A(Accent, hover ? 1f : 0.75f); top = Clear; fg = Accent;
                    break;
                case ButtonKind.Danger:
                    bg = hover ? Danger : A(Danger, 0.20f); border = A(Danger, hover ? 1f : 0.60f); top = Clear;
                    fg = hover ? Color.white : DangerText;
                    break;
                case ButtonKind.Ghost:
                    bg = hover ? SurfaceHover : Clear; border = hover ? SurfaceBorder : Clear; top = Clear; fg = hover ? Text : Dim;
                    break;
                default:
                    bg = hover ? SurfaceHover : Surface; border = hover ? SurfaceBorderHover : SurfaceBorder; top = Highlight; fg = Text;
                    break;
            }
            if (!enabled)
            {
                bg = A(Surface, 0.55f); border = A(SurfaceBorder, 0.04f); top = Clear; fg = A(Dim, 0.55f);
            }
            Fill(r, border);
            Fill(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f), bg);
            Fill(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, 1f), top);
            var clicked = InvisibleButton(r);
            if (!string.IsNullOrEmpty(text))
                Label(r, text, fg, fontSize, TextAnchor.MiddleCenter, bold: selected || kind == ButtonKind.Primary);
            return clicked;
        }

        /// <summary>Flat checkbox: 16 px box (outlined when off, amber with a dark check when on) and label; the whole row r is
        /// clickable. Returns the new value (like GUI.Toggle).</summary>
        internal static bool Checkbox(Rect r, bool value, string label)
        {
            const float box = 16f;
            var hover = Hover(r);
            var enabled = GUI.enabled;
            var b = new Rect(r.x + 2f, r.y + (r.height - box) / 2f, box, box);
            Fill(r, hover ? A(Color.white, 0.035f) : Clear);
            Fill(b, value ? (hover ? SelectedTint : Accent) : hover ? A(Color.white, 0.35f) : A(Color.white, 0.22f));
            Fill(new Rect(b.x + 1f, b.y + 1f, box - 2f, box - 2f), value ? (hover ? SelectedTint : Accent) : hover ? SurfaceHover : Surface);
            // Check mark from small squares (stair-stepped "v"): short arm down, long arm up.
            var m = value ? Ink : Clear;
            const float d = 2.2f;
            Fill(new Rect(b.x + 3.5f, b.y + 7.5f, d, d), m);
            Fill(new Rect(b.x + 5f, b.y + 9f, d, d), m);
            Fill(new Rect(b.x + 6.5f, b.y + 10.5f, d, d), m);
            Fill(new Rect(b.x + 8f, b.y + 9f, d, d), m);
            Fill(new Rect(b.x + 9.5f, b.y + 7.5f, d, d), m);
            Fill(new Rect(b.x + 11f, b.y + 6f, d, d), m);
            Fill(new Rect(b.x + 12.5f, b.y + 4.5f, d, d), m);
            var clicked = InvisibleButton(r);
            Label(new Rect(b.xMax + 10f, r.y, r.xMax - b.xMax - 10f, r.height), label, enabled ? Text : A(Dim, 0.6f));
            return clicked ? !value : value;
        }

        /// <summary>Single-line text field on a flat inset surface (amber border while a text field has keyboard focus). The
        /// real GUI.TextField is drawn on top with a transparent background, so focus and editing behave as before.</summary>
        internal static string TextField(Rect r, string text)
        {
            var focused = GUIUtility.keyboardControl != 0;
            var hover = Hover(r);
            Fill(r, focused ? A(Accent, 0.85f) : hover ? SurfaceBorderHover : A(Color.white, 0.10f));
            Fill(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f), new Color(0.09f, 0.10f, 0.13f, 1f));
            var oldBg = GUI.backgroundColor;
            GUI.backgroundColor = Clear;
            try { return GUI.TextField(r, text); }
            finally { GUI.backgroundColor = oldBg; }
        }

        // ---- Cost badges (placeholder for real game icons): coloured square with a letter + amount ----
        internal static readonly Color ReqColor = new Color(0.95f, 0.62f, 0.15f, 1f);
        internal static readonly Color PowColor = new Color(0.30f, 0.62f, 1.00f, 1f);
        internal static readonly Color OtherColor = new Color(0.40f, 0.85f, 0.40f, 1f);

        internal static string Amount(float v) => Math.Round(v).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Draws the cost as pill badges left to right inside r (Requisition, Power, other non-zero types); "–" if unknown.</summary>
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
            var text = Amount(amount);
            var w = 8f + text.Length * 7f;
            // Pill: faint tint behind letter + amount, solid letter chip at its left end.
            Fill(new Rect(x, by, Math.Min(size + 3f + w - 2f, r.xMax - x), size), A(color, 0.16f));
            Fill(new Rect(x, by, size, size), color);
            Label(new Rect(x, by, size, size), letter, Ink, 11, TextAnchor.MiddleCenter, bold: true);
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
            if (Button(new Rect(bx, y + 1f, btn, Row - 2f), "-")) result = -1;
            Fill(new Rect(bx + btn + 4f, y + 1f, valW - 8f, Row - 2f), A(Color.white, 0.03f));
            Label(new Rect(bx + btn, y, valW, Row), value, Text, FontNormal, TextAnchor.MiddleCenter, bold: true);
            if (Button(new Rect(bx + btn + valW, y + 1f, btn, Row - 2f), "+")) result = 1;
            return result;
        }
    }
}
