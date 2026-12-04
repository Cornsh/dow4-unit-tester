using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Spawn-point marker at the exact screen centre (Screen.width/2, Screen.height/2), the pixel that
    /// TesterWindow.TryGetScreenCentreOnGround casts its ray through. Drawn in unscaled screen pixels (GUI.matrix = identity)
    /// with solid fills only (GUI.Box with a style, no button), so it never takes mouse input.
    /// </summary>
    internal static class Crosshair
    {
        private const int Arm = 22;        // length of each arm, screen px
        private const int CentreGap = 6;   // empty space between the centre and each arm
        private const int Thick = 3;
        private const int Outline = 1;     // dark border for contrast on bright terrain
        private const int Dot = 3;

        private static readonly Color Line = new Color(1f, 1f, 1f, 1f);
        private static readonly Color Shadow = new Color(0f, 0f, 0f, 0.85f);

        internal static void Draw()
        {
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.identity;
            try
            {
                var cx = Screen.width / 2;
                var cy = Screen.height / 2;
                // Outline first (1 px larger on every side), then the bright shape on top.
                DrawArms(cx, cy, Thick + 2 * Outline, Arm + 2 * Outline, CentreGap - Outline, Shadow);
                Square(cx, cy, Dot + 2 * Outline, Shadow);
                DrawArms(cx, cy, Thick, Arm, CentreGap, Line);
                Square(cx, cy, Dot, Line);
            }
            finally { GUI.matrix = old; }
        }

        // Integer pixel rects centred on (cx, cy); odd sizes keep the centre pixel exactly in the middle.
        private static void Square(int cx, int cy, int size, Color c)
            => UiStyle.Fill(new Rect(cx - size / 2, cy - size / 2, size, size), c);

        private static void DrawArms(int cx, int cy, int thick, int arm, int gap, Color c)
        {
            var h = thick / 2;
            UiStyle.Fill(new Rect(cx - gap - arm, cy - h, arm, thick), c);     // left
            UiStyle.Fill(new Rect(cx + gap + 1, cy - h, arm, thick), c);       // right
            UiStyle.Fill(new Rect(cx - h, cy - gap - arm, thick, arm), c);     // up
            UiStyle.Fill(new Rect(cx - h, cy + gap + 1, thick, arm), c);       // down
        }
    }
}
