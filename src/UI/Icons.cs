using System;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Vector icons rasterised at runtime into small textures and drawn as a GUIStyle background (GUI.DrawTexture is broken
    /// in this game; style backgrounds work, see UiStyle.Fill). Shapes: Lucide "chevron-right" / "chevron-down"
    /// (https://lucide.dev, ISC licence): polyline on a 24x24 grid, stroke width 2, round caps and joins.
    /// If texture creation fails, Draw falls back to the ASCII markers ">" / "v". Always exactly one draw call, so IMGUI
    /// control IDs stay stable between events.
    /// </summary>
    internal static class Icons
    {
        private const int Size = 32;
        private static readonly Vector2[] ChevronRightPts = { new Vector2(9, 6), new Vector2(15, 12), new Vector2(9, 18) };
        private static readonly Vector2[] ChevronDownPts = { new Vector2(6, 9), new Vector2(12, 15), new Vector2(18, 9) };

        private static GUIStyle _right, _down;
        private static bool _failed;

        /// <summary>Chevron: open = pointing down, closed = pointing right. Tinted with colour c, centred in r.</summary>
        internal static void Chevron(Rect r, bool open, Color c)
        {
            var style = open ? Get(ref _down, ChevronDownPts) : Get(ref _right, ChevronRightPts);
            if (style == null)
            {
                UiStyle.Label(r, open ? "v" : ">", c, UiStyle.FontNormal, TextAnchor.MiddleCenter, bold: true);
                return;
            }
            var side = Math.Min(r.width, r.height);
            var sq = new Rect(r.x + (r.width - side) / 2f, r.y + (r.height - side) / 2f, side, side);
            var oldBg = GUI.backgroundColor;
            GUI.backgroundColor = c;
            try { GUI.Box(sq, GUIContent.none, style); }
            finally { GUI.backgroundColor = oldBg; }
        }

        private static GUIStyle Get(ref GUIStyle cache, Vector2[] pts)
        {
            if (_failed) return null;
            // Unity may destroy textures on scene unload; rebuild if the native object is gone.
            if (cache != null && cache.normal.background != null) return cache;
            try
            {
                var tex = new Texture2D(Size, Size);
                tex.hideFlags = HideFlags.HideAndDontSave;
                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;
                var scale = Size / 24f;
                var half = 1f * scale;   // stroke width 2 on the 24 grid
                for (var py = 0; py < Size; py++)
                for (var px = 0; px < Size; px++)
                {
                    // Texture rows start at the bottom; the SVG grid starts at the top.
                    var p = new Vector2((px + 0.5f) / scale, (Size - 1 - py + 0.5f) / scale);
                    var d = float.MaxValue;
                    for (var i = 0; i < pts.Length - 1; i++) d = Math.Min(d, DistToSegment(p, pts[i], pts[i + 1]));
                    var a = Mathf.Clamp01(half + 0.5f - d * scale);   // ~1 px anti-aliased edge
                    tex.SetPixel(px, py, new Color(1f, 1f, 1f, a));
                }
                tex.Apply();
                var s = new GUIStyle();
                s.normal.background = tex;
                cache = s;
                return s;
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Logger.LogWarning($"Icon textures unavailable, using text markers: {ex.Message}");
                return null;
            }
        }

        private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Vector2.Distance(p, a + ab * t);
        }
    }
}
