using System;
using UnityEngine;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Main thread. Screen-centre ground point as game Vector2D plus a facing along the camera's forward direction.
    /// Same method as TesterWindow.TryGetScreenCentreOnGround (Camera.main ray, horizontal plane, refined 3x with
    /// BattlefieldUtilExtension.GetFloorHeight), duplicated here so the command file does not depend on the window.
    /// </summary>
    internal static class ScreenGround
    {
        internal static bool TryGetCentre(out Vectrics.Vector2D v, out float direction)
        {
            v = default; direction = 0f;
            var camera = Camera.main;
            if (camera == null) return false;
            var ray = camera.ScreenPointToRay(new Vector3(Screen.width / 2f, Screen.height / 2f, 0f));
            if (Math.Abs(ray.direction.y) < 1e-4f) return false;
            var height = 0f;
            var point = Vector3.zero;
            for (var i = 0; i < 3; i++)
            {
                var t = (height - ray.origin.y) / ray.direction.y;
                if (t <= 0f) return false;
                point = ray.origin + ray.direction * t;
                try { height = Assets.Code.BattleUtil.BattlefieldUtilExtension.GetFloorHeight(Vectrics.Vector2DUtil.ToVector2D(point)); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"GetFloorHeight failed: {ex.Message}"); break; }
            }
            var f = camera.transform.forward; f.y = 0f; f = f.normalized;
            v = Vectrics.Vector2DUtil.ToVector2D(point);
            var ahead = Vectrics.Vector2DUtil.ToVector2D(point + f * 10f);
            direction = (float)Math.Atan2(ahead.Y - v.Y, ahead.X - v.X);
            return true;
        }

        /// <summary>World (x, z) to game Vector2D via the game's own converter (Vector2D.Y = -world z).</summary>
        internal static Vectrics.Vector2D FromWorld(float x, float z) => Vectrics.Vector2DUtil.ToVector2D(new Vector3(x, 0f, z));
    }
}
