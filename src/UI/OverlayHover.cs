using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// "Mouse is over one of our always-on panels" (side switcher, selection overlay). Each OnGUI pass starts with Begin(),
    /// every visible always-on panel calls Mark(rect) in the current (scaled) GUI coordinates, and End() publishes the result.
    /// Read by the PickingSystem.OverUI postfix (Hooks) and by the input fallback in TesterWindow.
    /// </summary>
    internal static class OverlayHover
    {
        internal static volatile bool Any;
        private static bool _acc;

        internal static void Begin() => _acc = false;

        internal static void Mark(Rect r)
        {
            var e = Event.current;
            if (e != null && r.Contains(e.mousePosition)) _acc = true;
        }

        internal static void End() => Any = _acc;

        internal static void Clear() { _acc = false; Any = false; }
    }
}
