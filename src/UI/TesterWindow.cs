using System;
using System.Collections.Generic;
using System.Linq;
using DOW4UnitTester.Integration;
using KingArt.BattleLib.Config;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// Coordinator and state of the tester UI. Draws the crosshair plus two panels (SpawnPanel, SettingsPanel), all with
    /// absolute-position IMGUI (GUILayout/GUI.Window are stripped in this build, per DoW4-debug-UI).
    /// Button handlers only queue work into _pending; the queue runs in the Update hook.
    /// The batch runner and command file backend (team configs _a/_b) stay here but are no longer drawn.
    /// </summary>
    internal sealed class TesterWindow
    {
        internal static readonly TesterWindow Instance = new TesterWindow();

        private sealed class TeamConfig
        {
            public int FactionIndex;
            public int UnitIndex = 0;   // legacy picker index; batches now come from the command file (OverrideId)
            public int Squads = 1;
            public int Slot;
            public string Search = "";
            public string OverrideId;   // set by the command file; takes precedence over the picker
            public List<(string id, int count)> Composition;   // command file "A=id*2,id2*1"; overrides OverrideId/Squads
            public int Veterancy;           // 0 = none
            public float Health = 1f;       // starting health fraction passed to Game.SpawnUnit
            public Vectrics.Vector2D Anchor;
        }

        private readonly TeamConfig _a = new TeamConfig();
        private readonly TeamConfig _b = new TeamConfig { FactionIndex = 1 };
        private readonly Queue<Action> _pending = new Queue<Action>();
        private Dictionary<Faction, List<UnitEntry>> _catalogue;
        private bool _visible;
        private bool _slotsInitialised;
        private bool _autoLoadTried;
        private bool _showDebugUnits;
        private float _distance = 40f;   // command-file batches only
        private string _status = "Start an offline skirmish; the unit list loads automatically.";
        private Key _toggleKey = Key.F9;
        private Key _swapKey = Key.None;
        private readonly SpawnPanel _spawnPanel;
        private readonly SettingsPanel _settingsPanel;
        private readonly SelectionOverlay _selectionOverlay;
        private readonly SidePanel _sidePanel;
        private readonly ArmyPanel _armyPanel;
        private float _spawnPanelX;
        private const float MinColumnWidth = 380f;
        private const float BottomMargin = 48f;   // keeps the last title bar clear of a taskbar in borderless-window mode
        private int _drag;   // 0 none, 1 column width (left edge), 2 spawn height (bottom edge)
        private float _dragValue;   // live size while dragging; written to the config (and disk) only on release

        /// <summary>
        /// Drag the column's left edge (width, right edge fixed) or the Spawn panel's bottom edge (height). Sizes are saved
        /// to UI.ColumnWidth / UI.SpawnHeight when the mouse is released.
        /// </summary>
        private static readonly string[] TabTitles3 = { "Army value", "Spawn", "Settings" };
        private static readonly string[] TabTitles2 = { "Spawn", "Settings" };
        private static BepInEx.Configuration.ConfigEntry<bool>[] TabEntries3 => new[] { Plugin.ArmyCollapsed, Plugin.SpawnCollapsed, Plugin.SettingsCollapsed };
        private static BepInEx.Configuration.ConfigEntry<bool>[] TabEntries2 => new[] { Plugin.SpawnCollapsed, Plugin.SettingsCollapsed };

        private void HandleResize(Rect widthGrip, Rect heightGrip, float right, float top, float maxW, float maxH)
        {
            var e = Event.current;
            if (e == null) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (widthGrip.Contains(e.mousePosition)) { _drag = 1; _dragValue = right - widthGrip.center.x; e.Use(); }
                else if (heightGrip.width > 0f && heightGrip.Contains(e.mousePosition)) { _drag = 2; _dragValue = heightGrip.center.y - top; e.Use(); }
            }
            else if (_drag != 0 && e.type == EventType.MouseDrag)
            {
                if (_drag == 1) _dragValue = Math.Clamp(right - e.mousePosition.x, MinColumnWidth, maxW);
                else _dragValue = Math.Clamp(e.mousePosition.y - top, SpawnPanel.MinHeight, Math.Max(SpawnPanel.MinHeight, maxH));
                e.Use();
            }
            else if (_drag != 0 && (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp))
            {
                if (_drag == 1) Plugin.ColumnWidth.Value = _dragValue; else Plugin.SpawnHeight.Value = _dragValue;
                _drag = 0;
                e.Use();
            }
        }
        private readonly Dictionary<string, UnitEntry> _unitById = new Dictionary<string, UnitEntry>(StringComparer.Ordinal);
        // Game input is no longer disabled while the window is open. IInputService.DisableLogic() is used only while our
        // search field has keyboard focus (so typing does not trigger game hotkeys), or, as a fallback when the
        // PickingSystem.OverUI hook is missing, while the mouse is over one of our panels.
        private bool _logicDisabled;
        private volatile bool _textFocus;     // set in OnGUI: GUIUtility.keyboardControl != 0 while the window is open
        private bool _zoomBlocked;            // we set RTSCameraInputMode.DisableZoom while the mouse is over our panels
        private bool _zoomWasDisabled;        // its value before we set it

        private TesterWindow()
        {
            Bootstrap.WindowCreated = true;
            if (!Enum.TryParse(Plugin.ToggleKey.Value, true, out _toggleKey))
            {
                Plugin.Logger.LogWarning($"Invalid ToggleKey '{Plugin.ToggleKey.Value}', using F9.");
                _toggleKey = Key.F9;
            }
            if (!string.IsNullOrWhiteSpace(Plugin.SwapSidesKey.Value) && !Enum.TryParse(Plugin.SwapSidesKey.Value, true, out _swapKey))
            {
                Plugin.Logger.LogWarning($"Invalid SwapSidesKey '{Plugin.SwapSidesKey.Value}', swap hotkey off.");
                _swapKey = Key.None;
            }
            _spawnPanel = new SpawnPanel(this);
            _settingsPanel = new SettingsPanel(this);
            _selectionOverlay = new SelectionOverlay(this);
            _sidePanel = new SidePanel(this);
            _armyPanel = new ArmyPanel(this);
        }

        /// <summary>Keyboard.ctrlKey / altKey / shiftKey (either side) .isPressed, per Plugin.ToggleModifierName.</summary>
        private static bool ModifierHeld(Keyboard keyboard)
        {
            switch (Plugin.ToggleModifierName)
            {
                case "None": return true;
                case "Alt": return keyboard.altKey.isPressed;
                case "Shift": return keyboard.shiftKey.isPressed;
                default: return keyboard.ctrlKey.isPressed;
            }
        }

        /// <summary>User-facing swap hotkey, e.g. "Ctrl+F10" (empty when off).</summary>
        internal string SwapKeyName => _swapKey == Key.None ? "" : Plugin.ToggleModifierName == "None" ? _swapKey.ToString() : $"{Plugin.ToggleModifierName}+{_swapKey}";

        /// <summary>Take control of the other test slot (SWAP SIDES button / hotkey / "Control slot N"): Game.SwitchBattleSlot via VisionControl.</summary>
        internal void SwapSides()
        {
            var other = EnemySlot;
            if (MySlot <= 0 || other <= 0 || other == MySlot) return;
            Enqueue(() => { Status = VisionControl.SwitchControl(other) ? $"Now controlling slot {other}" : $"Switch to slot {other} failed (see log)."; });
        }

        // ---- State shared with the panels ----
        /// <summary>User-facing toggle combination, e.g. "Ctrl+F9".</summary>
        internal string ToggleKeyName => Plugin.ToggleModifierName == "None" ? _toggleKey.ToString() : $"{Plugin.ToggleModifierName}+{_toggleKey}";
        internal bool CatalogueLoaded => _catalogue != null;
        /// <summary>Incremented on every catalogue (re)load, so panels can refresh cached lists.</summary>
        internal int CatalogueVersion { get; private set; }
        internal string Status { get => _status; set => _status = value ?? ""; }
        internal bool ShowDebugUnits { get => _showDebugUnits; set => _showDebugUnits = value; }
        internal int SlotA => _a.Slot;
        internal int SlotB => _b.Slot;
        /// <summary>Spawn for the enemy slot instead of the slot the local player controls (default: me).</summary>
        /// <summary>Veterancy 0..5 for the next manual spawns.</summary>
        internal int SpawnVeterancy { get; set; }
        /// <summary>Starting health fraction 0.1..1 for the next manual spawns.</summary>
        internal float SpawnHealth { get; set; } = 1f;

        /// <summary>The slot the local player currently controls (Game.LocalPlayerBattleSlotId).</summary>
        internal int MySlot => GameBridge.LocalSlot;

        /// <summary>The other of the two test slots (_a/_b, initialised from the local slot at battle start).</summary>
        internal int EnemySlot
        {
            get
            {
                var local = GameBridge.LocalSlot;
                if (local == _a.Slot) return _b.Slot;
                if (local == _b.Slot) return _a.Slot;
                return local == 1 ? 2 : 1;
            }
        }


        internal void Enqueue(Action work) => _pending.Enqueue(work);

        /// <summary>Player-facing title of a unit identifier (catalogue), else the identifier itself.</summary>
        internal string TitleFor(string identifier)
            => identifier != null && _unitById.TryGetValue(identifier, out var u) ? u.Title : identifier ?? "?";

        // ---- Full Waaagh: top up ResourceType.Waaagh every 2 s while enabled ----
        private bool _inBattleRebuildTried;
        private bool _fullWaaagh;
        private float _nextWaaaghAt;
        private bool _waaaghFirstLogged;
        private bool _waaaghFailing;

        internal bool FullWaaagh
        {
            get => _fullWaaagh;
            set { _fullWaaagh = value; _nextWaaaghAt = 0f; }
        }

        private void TickFullWaaagh()
        {
            if (!_fullWaaagh || !GameBridge.IsTesterAllowed) return;
            var now = Time.realtimeSinceStartup;
            if (now < _nextWaaaghAt) return;
            _nextWaaaghAt = now + 2f;
            _pending.Enqueue(() =>
            {
                var ok = GameBridge.AddResource(KingArt.BattleLib.Resources.ResourceType.Waaagh, 9999f, log: false);
                if (ok && !_waaaghFirstLogged)
                {
                    _waaaghFirstLogged = true;
                    Plugin.Logger.LogInfo($"Full Waaagh: topping up Waaagh every 2 s (slot {GameBridge.LocalSlot}).");
                }
                if (!ok && !_waaaghFailing) Plugin.Logger.LogWarning("Full Waaagh: AddResource(Waaagh) failed; further failures are not logged until it works again.");
                _waaaghFailing = !ok;
            });
        }

        internal void RequestLoadUnits() => _pending.Enqueue(LoadUnits);

        /// <summary>Queue a single-squad spawn of <paramref name="unit"/> for me (or the enemy test slot) at the screen centre.</summary>
        internal void RequestSpawn(UnitEntry unit, bool forEnemy = false)
        {
            if (unit == null) return;
            var slot = forEnemy ? EnemySlot : MySlot;
            var vet = SpawnVeterancy;
            var health = SpawnHealth;
            _pending.Enqueue(() => SpawnSingle(unit, slot, vet, health));
        }

        private bool _multiplayerLogged;

        internal void Update()
        {
            // Multiplayer guard: no panels, no F9, no command file, no AI changes, no timers while the game is multiplayer.
            if (GameBridge.IsBattleRunning && GameBridge.IsMultiplayerGame)
            {
                if (!_multiplayerLogged)
                {
                    _multiplayerLogged = true;
                    Plugin.Logger.LogInfo("Multiplayer game detected: Unit Tester inactive");
                }
                _visible = false;
                _textFocus = false;
                OverlayHover.Clear();
                ApplyInputBlocking();
                _pending.Clear();
                return;
            }
            if (!GameBridge.IsBattleRunning) _multiplayerLogged = false;   // log again for the next multiplayer battle

            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard[_toggleKey].wasPressedThisFrame && ModifierHeld(keyboard))
            {
                _visible = !_visible;
                if (!_visible) _textFocus = false;
            }
            if (keyboard != null && _swapKey != Key.None && !_textFocus && GameBridge.IsTesterAllowed
                && keyboard[_swapKey].wasPressedThisFrame && ModifierHeld(keyboard))
                SwapSides();

            Integration.SelectionBridge.Tick(Time.realtimeSinceStartup);
            Integration.ArmyValue.Tick(Time.realtimeSinceStartup, _a.Slot, _b.Slot);
            ApplyInputBlocking();

            GameBridge.TryResolveFromServiceLocator();
            Simulation.SpawnTracker.Drain();
            Simulation.BattleMonitor.Drain(Time.time);
            TickCombat();
            TickSingleSpawns();
            _runner ??= new Simulation.BatchRunner(new Host(this));
            _runner.Tick(Time.time);
            _commands ??= new Simulation.CommandFile(new CommandHost(this));
            if (GameBridge.IsTesterAllowed && _catalogue != null) _commands.Tick(Time.realtimeSinceStartup);

            // Auto-load the unit catalogue once a battle is running (no button click needed).
            if (_catalogue == null && !_autoLoadTried && GameBridge.IsBattleRunning)
            {
                _autoLoadTried = true;
                _pending.Enqueue(LoadUnits);
            }

            // Names: localization keys may need battle-time registration. A catalogue loaded before a battle is rebuilt once.
            if (_catalogue != null && !Catalogue.BuiltInBattle && !_inBattleRebuildTried && GameBridge.IsBattleRunning)
            {
                _inBattleRebuildTried = true;
                _pending.Enqueue(LoadUnits);
            }

            TickFullWaaagh();

            if (!_slotsInitialised && GameBridge.IsTesterAllowed && GameBridge.LocalSlot > 0)
            {
                _a.Slot = GameBridge.LocalSlot;
                _b.Slot = GameBridge.LocalSlot + 1;
                _slotsInitialised = true;
                if (Plugin.DisableEnemyAiOnStart.Value)
                    Integration.AiControl.Disable(_b.Slot);
            }

            while (_pending.Count > 0)
            {
                var action = _pending.Dequeue();
                try { action(); }
                catch (Exception ex)
                {
                    _status = "Error: " + ex.Message;
                    Plugin.Logger.LogError(ex);
                }
            }
        }

        internal void Draw()
        {
            if (GameBridge.IsBattleRunning && GameBridge.IsMultiplayerGame) { OverlayHover.Clear(); return; }
            TrackTextFocus();
            var showOverlay = _selectionOverlay.ShouldShow;
            var showSide = SidePanel.ShouldShow && (_visible || Plugin.SidePanelAlwaysVisible.Value);
            var showArmy = ArmyPanel.ShouldShow && (_visible || Plugin.ArmyValueAlwaysVisible.Value);
            var showBar = Plugin.ShowToggleBar.Value && GameBridge.IsTesterAllowed;
            if (!_visible && !showOverlay && !showSide && !showArmy && !showBar) { OverlayHover.Clear(); return; }

            // Crosshair first, in raw screen pixels: it marks the exact pixel the spawn ray goes through.
            if (_visible) Crosshair.Draw();

            // Scale to the screen: logical height 1080 px. Both panels are anchored to the right edge, leaving the screen
            // centre (crosshair) and the bottom-left minimap free.
            var scale = Math.Max(1f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            UiStyle.BeginFrame();
            OverlayHover.Begin();
            try
            {
                var logicalW = Screen.width / scale;
                // Tester window: Spawn, Settings and Army value stacked in one right-aligned column without gaps (an
                // accordion: opening one folds the others). Its width keeps the crosshair and the side/selection column
                // to its left clear of each other on narrower screens (e.g. 16:9).
                var colW = Math.Clamp(logicalW - UiStyle.RightMargin - (logicalW / 2f + 60f) - UiStyle.PanelGap - SelectionOverlay.Width,
                    SpawnPanel.MinWidth, SpawnPanel.MaxWidth);
                var maxColW = Math.Max(MinColumnWidth, logicalW - UiStyle.RightMargin - SelectionOverlay.Width - 2 * UiStyle.PanelGap);
                var wantW = _drag == 1 ? _dragValue : Plugin.ColumnWidth.Value;
                if (wantW > 0f) colW = Math.Clamp(wantW, MinColumnWidth, maxColW);
                var colX = logicalW - UiStyle.RightMargin - colW;
                _spawnPanelX = colX;
                var cy = UiStyle.Top;
                // Top row (same place whether the tester is open or closed): UT icon at the right edge, the "Playing" panel
                // directly left of it. Fixed height so folding "Playing" never moves the column below.
                const float topRowH = 42f;
                const float swapW = 120f;
                var iconW = showBar ? 36f + UiStyle.Gap + swapW + UiStyle.Gap : 0f;
                if (showSide) _sidePanel.Draw(logicalW - UiStyle.RightMargin - iconW - SidePanel.Width, cy);
                if (showBar)
                {
                    // Always-visible SWAP SIDES button directly left of the UT icon (same as "Control slot N" / the hotkey).
                    var sr = new Rect(logicalW - UiStyle.RightMargin - 36f - UiStyle.Gap - swapW, cy, swapW, 36f);
                    OverlayHover.Mark(sr);
                    var oldEnabled = GUI.enabled;
                    GUI.enabled = oldEnabled && MySlot > 0 && EnemySlot > 0 && EnemySlot != MySlot;
                    if (UiStyle.Button(sr, "SWAP SIDES")) SwapSides();
                    GUI.enabled = oldEnabled;

                    // Small always-visible toggle icon in the top-right corner (same as the toggle key); highlighted while
                    // the tester is open. The tester column starts below it.
                    const float icon = 36f;
                    var r = new Rect(logicalW - UiStyle.RightMargin - icon, cy, icon, icon);
                    OverlayHover.Mark(r);
                    if (UiStyle.ToggleButton(r, "UT", _visible))
                    {
                        _visible = !_visible;
                        if (!_visible) _textFocus = false;
                    }
                }
                if (showBar || showSide) cy += topRowH + UiStyle.Gap;
                var columnTop = cy;
                if (_visible)
                {
                    // Resize handles are handled before the panels so their edge strips win over title-bar clicks.
                    // Horizontal tabs (Army value | Spawn | Settings) in one row; the open tab's panel sits directly below,
                    // drawn without its own title bar (its rect still starts at the row, the row covers that title area).
                    var spawnOpen = !Plugin.SpawnCollapsed.Value;
                    var maxSpawnH = 1080f - cy - BottomMargin;
                    SpawnPanel.Height = Math.Clamp(_drag == 2 ? _dragValue : Plugin.SpawnHeight.Value, SpawnPanel.MinHeight, Math.Max(SpawnPanel.MinHeight, maxSpawnH));
                    var bodyH = spawnOpen ? SpawnPanel.Height
                        : !Plugin.SettingsCollapsed.Value ? _settingsPanel.Height
                        : showArmy && !Plugin.ArmyCollapsed.Value ? _armyPanel.LastHeight
                        : UiStyle.TitleH;
                    var colBottom = cy + bodyH;
                    var widthGrip = new Rect(colX - 5f, cy, 10f, colBottom - cy);
                    var heightGrip = new Rect(colX, cy + SpawnPanel.Height - 5f, colW, 10f);
                    HandleResize(widthGrip, spawnOpen ? heightGrip : Rect.zero, colX + colW, cy, maxColW, maxSpawnH);

                    var tabRect = new Rect(colX, cy, colW, UiStyle.TitleH);
                    OverlayHover.Mark(tabRect);
                    UiStyle.TabBody = true;
                    try
                    {
                        _spawnPanel.Draw(colX, cy, colW);
                        _settingsPanel.Draw(colX, cy, colW);
                        if (showArmy) _armyPanel.Draw(colX, cy, colW);
                    }
                    finally { UiStyle.TabBody = false; }
                    if (showArmy) UiStyle.TabBar(tabRect, TabTitles3, TabEntries3);
                    else UiStyle.TabBar(tabRect, TabTitles2, TabEntries2);

                    // Grip feedback: amber line while hovered or dragging.
                    OverlayHover.Mark(widthGrip);
                    UiStyle.Fill(new Rect(colX - 1f, widthGrip.y, 3f, widthGrip.height),
                        _drag == 1 || UiStyle.Hover(widthGrip) ? UiStyle.Accent : Color.clear);
                    UiStyle.Fill(new Rect(colX, heightGrip.y + 4f, colW, 3f),
                        spawnOpen && (_drag == 2 || UiStyle.Hover(heightGrip)) ? UiStyle.Accent : Color.clear);
                }

                // Selection overlay below the top row: tester open, left of the column; closed, at the right edge.
                var ox = _visible ? colX - UiStyle.PanelGap - SelectionOverlay.Width : logicalW - UiStyle.RightMargin - SelectionOverlay.Width;
                var oy = columnTop;
                if (showOverlay)
                {
                    _selectionOverlay.Draw(ox, oy);
                    oy += _selectionOverlay.LastHeight + UiStyle.Gap;
                }

                // Army value with the window closed (only when UI.ArmyValueAlwaysVisible): left of the side/selection column.
                if (showArmy && !_visible)
                    _armyPanel.Draw(ox - UiStyle.PanelGap - ArmyPanel.Width, columnTop);
            }
            finally
            {
                OverlayHover.End();
                UiStyle.EndFrame();
                GUI.matrix = Matrix4x4.identity;
            }
        }

        /// <summary>
        /// Main thread, every Update: game logic input is disabled only while our search field has keyboard focus (or,
        /// without the OverUI hook, while the mouse is over our panels); camera zoom is disabled while the mouse is over
        /// our panels, so the wheel scrolls our list instead of zooming.
        /// </summary>
        private void ApplyInputBlocking()
        {
            var over = OverlayHover.Any;
            var wantDisabled = (_visible && _textFocus) || (!Hooks.OverUiHooked && over);
            if (wantDisabled != _logicDisabled)
            {
                _logicDisabled = wantDisabled;
                SetGameInput(!wantDisabled);
            }
            // RTSCameraInputMode.DisableZoom is a static field of the game's RTS camera input mode. Whether Zoom() already
            // respects PickingSystem.OverUI could not be verified offline, so it is set explicitly while hovering.
            if (over != _zoomBlocked)
            {
                try
                {
                    if (over)
                    {
                        _zoomWasDisabled = KingArt.Input.InputModes.RTSCameraInputMode.DisableZoom;
                        KingArt.Input.InputModes.RTSCameraInputMode.DisableZoom = true;
                    }
                    else KingArt.Input.InputModes.RTSCameraInputMode.DisableZoom = _zoomWasDisabled;
                }
                catch (Exception ex) { Plugin.Logger.LogWarning($"RTSCameraInputMode.DisableZoom failed: {ex.Message}"); }
                _zoomBlocked = over;
            }
        }

        /// <summary>
        /// OnGUI, while the window is drawn: track whether an IMGUI text field (our search field; buttons and toggles take no
        /// keyboard focus) has focus via GUIUtility.keyboardControl, and clear it on Escape. When the window is hidden,
        /// clear the focus once so it does not stay set.
        /// </summary>
        private void TrackTextFocus()
        {
            try
            {
                if (!_visible)
                {
                    if (_textFocus) { GUIUtility.keyboardControl = 0; _textFocus = false; }
                    return;
                }
                var e = Event.current;
                if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && GUIUtility.keyboardControl != 0)
                {
                    GUIUtility.keyboardControl = 0;
                    e.Use();
                }
                _textFocus = GUIUtility.keyboardControl != 0;
            }
            catch (Exception ex)
            {
                _textFocus = false;
                Plugin.Logger.LogWarning($"Text focus tracking failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Called by Bootstrap.Stop after the hooks are removed (hot reload / unload): re-enables game input and restores
        /// RTSCameraInputMode.DisableZoom if this window had changed them, since no further Update will undo it.
        /// </summary>
        internal void ReleaseGameState()
        {
            if (_logicDisabled)
            {
                _logicDisabled = false;
                SetGameInput(true);
            }
            if (_zoomBlocked)
            {
                try { KingArt.Input.InputModes.RTSCameraInputMode.DisableZoom = _zoomWasDisabled; }
                catch (Exception ex) { Plugin.Logger.LogWarning($"RTSCameraInputMode.DisableZoom restore failed: {ex.Message}"); }
                _zoomBlocked = false;
            }
        }

        private KingArt.Input.Services.IInputService _inputService;

        /// <summary>
        /// ServiceLocator.GetService&lt;IInputService&gt;().DisableLogic()/EnableLogic() (as DoW4-debug-UI). Used only while
        /// typing in our search field (see ApplyInputBlocking). The cursor is left alone.
        /// </summary>
        private void SetGameInput(bool enabled)
        {
            try
            {
                _inputService ??= KingArt.GameCore.ServiceLocator.GetService<KingArt.Input.Services.IInputService>();
                if (_inputService == null) return;
                if (enabled) _inputService.EnableLogic(); else _inputService.DisableLogic();
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogWarning($"Could not {(enabled ? "enable" : "disable")} game input: {ex.Message}");
            }
        }

        // Staged attack-move: one team per step, 0.5 s apart, so a second selection cannot overwrite the first
        // before the AttackMove command executes. Step 3 clears the selections again.
        private int _combatStep;
        private float _nextCombatStepAt;


        private void StartCombat()
        {
            _combatStep = 1;
            _nextCombatStepAt = 0f;
        }

        private void TickCombat()
        {
            if (_combatStep == 0 || Time.realtimeSinceStartup < _nextCombatStepAt) return;
            var a = Simulation.SpawnTracker.Get(_a.Slot);
            var b = Simulation.SpawnTracker.Get(_b.Slot);
            switch (_combatStep)
            {
                case 1:
                    var okA = GameBridge.AttackMove(a, _a.Slot, _b.Anchor.X, _b.Anchor.Y);
                    _status = $"Attack-move A ({a.Count} units): {okA}";
                    break;
                case 2:
                    var okB = GameBridge.AttackMove(b, _b.Slot, _a.Anchor.X, _a.Anchor.Y);
                    _status += $", B ({b.Count} units): {okB}";
                    break;
                default:
                    GameBridge.ClearSelection(a, _a.Slot);
                    GameBridge.ClearSelection(b, _b.Slot);
                    _combatStep = 0;
                    return;
            }
            _combatStep++;
            _nextCombatStepAt = Time.realtimeSinceStartup + 0.5f;
        }

        private void LoadUnits()
        {
            _catalogue = GameBridge.LoadUnitCatalogue();
            Catalogue.Build(_catalogue);
            // Data prices (sim thread): every structure and unit identifier is a potential producer of build options.
            var owners = new HashSet<string>(StringComparer.Ordinal);
            foreach (var list in Catalogue.Structures.Values) foreach (var st in list) if (st.Identifier != null) owners.Add(st.Identifier);
            foreach (var list in _catalogue.Values) foreach (var u in list) if (u.Identifier != null) owners.Add(u.Identifier);
            PriceTable.RequestBuild(owners);
            _unitById.Clear();
            foreach (var list in _catalogue.Values) foreach (var u in list) if (u.Identifier != null) _unitById[u.Identifier] = u;
            CatalogueVersion++;
            GameBridge.DumpCatalogue(_catalogue);
            var total = 0;
            foreach (var list in _catalogue.Values) total += list.Count;
            _status = $"Loaded {total} units (also written to BepInEx/DOW4UnitTester/units.txt).";
        }

        /// <summary>Units of a faction, minus [Debug]/[TLS*]/[Deprecated*] entries unless ShowDebugUnits, filtered by search text.</summary>
        internal List<UnitEntry> GetUnits(Faction faction, string search)
        {
            if (_catalogue == null || !_catalogue.TryGetValue(faction, out var list)) return new List<UnitEntry>();
            search = (search ?? "").Trim();
            return list.FindAll(u =>
            {
                var name = u.DisplayName ?? "";
                if (!_showDebugUnits && (name.StartsWith("[Debug]", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("[TLS", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("[Deprecated", StringComparison.OrdinalIgnoreCase)
                    || (u.Identifier ?? "").EndsWith("_tls", StringComparison.OrdinalIgnoreCase))) return false;
                return Matches(u.LocalizedName, name, u.Identifier, search);
            });
        }

        /// <summary>Skirmish-buildable units of a faction (Catalogue production-graph walk), filtered by search text.</summary>
        internal List<SkirmishUnit> GetSkirmishUnits(Faction faction, string search)
        {
            if (!Catalogue.SkirmishUnits.TryGetValue(faction, out var list)) return new List<SkirmishUnit>();
            search = (search ?? "").Trim();
            return list.FindAll(u => Matches(u.Unit.LocalizedName, u.Unit.DisplayName, u.Unit.Identifier, search));
        }

        /// <summary>Skirmish units grouped by producing building (HQ first); groups left empty by the search are dropped.</summary>
        internal List<(SkirmishGroup group, List<SkirmishUnit> units)> GetSkirmishGroups(Faction faction, string search)
        {
            var result = new List<(SkirmishGroup, List<SkirmishUnit>)>();
            if (!Catalogue.SkirmishGroups.TryGetValue(faction, out var groups)) return result;
            search = (search ?? "").Trim();
            foreach (var g in groups)
            {
                var units = g.Units.FindAll(u => Matches(u.Unit.LocalizedName, u.Unit.DisplayName, u.Unit.Identifier, search));
                if (units.Count > 0) result.Add((g, units));
            }
            return result;
        }

        /// <summary>Structures of a faction (Debug/TLS/Test/Deprecated folders only with ShowDebugUnits), filtered by search text.</summary>
        internal List<StructureEntry> GetStructures(Faction faction, string search)
        {
            if (!Catalogue.Structures.TryGetValue(faction, out var list)) return new List<StructureEntry>();
            search = (search ?? "").Trim();
            return list.FindAll(s => (_showDebugUnits || !s.Hidden) && Matches(s.LocalizedName, s.DisplayName, s.Identifier, search));
        }

        /// <summary>Structures of a faction grouped under their headings (Catalogue order), filtered like GetStructures.</summary>
        internal List<(string title, List<StructureEntry> items)> GetStructureGroups(Faction faction, string search)
        {
            var result = new List<(string, List<StructureEntry>)>();
            foreach (var s in GetStructures(faction, search))
            {
                var title = s.Group ?? "Structures";
                if (result.Count == 0 || result[result.Count - 1].Item1 != title) result.Add((title, new List<StructureEntry>()));
                result[result.Count - 1].Item2.Add(s);
            }
            return result;
        }

        /// <summary>Search matches the localized name, the internal name or the identifier.</summary>
        private static bool Matches(string localized, string name, string id, string search)
            => search.Length == 0
               || (localized ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
               || (name ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
               || (id ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Queue a finished structure of <paramref name="structure"/> for me (or the enemy test slot) at the screen centre.</summary>
        internal void RequestSpawnStructure(StructureEntry structure, bool forEnemy = false)
        {
            if (structure == null) return;
            var slot = forEnemy ? EnemySlot : MySlot;
            _pending.Enqueue(() =>
            {
                if (slot <= 0) { _status = "No battle slot yet: start a skirmish first."; return; }
                if (!TryGetCentreAndDirection(out var v, out var direction)) return;
                _status = GameBridge.SpawnStructure(structure.Identifier, slot, v.X, v.Y, direction)
                    ? $"Spawned structure {structure.Title} for slot {slot}"
                    : $"Spawn of structure {structure.Title} failed (see log).";
            });
        }

        /// <summary>Screen-centre ground point as Vector2D plus the camera-forward facing (radians, atan2 convention: ASSUMPTION).</summary>
        private bool TryGetCentreAndDirection(out Vectrics.Vector2D v, out float direction)
        {
            v = default; direction = 0f;
            if (!TryGetScreenCentreOnGround(out var centre, out _, out var forward))
            {
                _status = "No camera / ground point found.";
                return false;
            }
            v = Vectrics.Vector2DUtil.ToVector2D(centre);
            var ahead = Vectrics.Vector2DUtil.ToVector2D(centre + forward * 10f);
            direction = (float)Math.Atan2(ahead.Y - v.Y, ahead.X - v.X);
            return true;
        }

        private List<UnitEntry> GetUnits(TeamConfig team) => GetUnits(GameBridge.PlayableFactions[team.FactionIndex], team.Search);

        // ---- Single spawns from the Spawn panel ----
        private sealed class PendingSpawn
        {
            public int Slot;
            public int TrackerIndex;   // index in SpawnTracker.Get(Slot) the confirmed entity id will appear at
            public int Veterancy;
            public string Name;
            public float Deadline;     // Time.realtimeSinceStartup
        }

        private readonly List<PendingSpawn> _pendingSpawns = new List<PendingSpawn>();

        /// <summary>
        /// One squad of <paramref name="unit"/> for <paramref name="slot"/> at the screen-centre ground point, distance 0, no jitter,
        /// facing along the camera's forward direction. Veterancy is applied once SpawnTracker confirms the entity id.
        /// </summary>
        private void SpawnSingle(UnitEntry unit, int slot, int veterancy, float health)
        {
            var name = unit.Title;
            if (slot <= 0) { _status = "No battle slot yet: start a skirmish first."; return; }
            if (!TryGetCentreAndDirection(out var v, out var direction)) return;
            if (!GameBridge.SpawnUnit(unit.Identifier, slot, v.X, v.Y, direction, health))
            {
                _status = $"Spawn of {name} failed (see log).";
                return;
            }
            var index = Simulation.SpawnTracker.Get(slot).Count;
            foreach (var p in _pendingSpawns) if (p.Slot == slot) index++;
            _pendingSpawns.Add(new PendingSpawn { Slot = slot, TrackerIndex = index, Veterancy = veterancy, Name = name, Deadline = Time.realtimeSinceStartup + 5f });
            _status = $"Spawned {name} for slot {slot}" + (veterancy > 0 ? $" (vet {veterancy} pending)" : "") + (health < 0.999f ? $", {health * 100:F0}% health" : "");
        }

        private void TickSingleSpawns()
        {
            if (_pendingSpawns.Count == 0) return;
            var now = Time.realtimeSinceStartup;
            for (var i = 0; i < _pendingSpawns.Count; i++)
            {
                var p = _pendingSpawns[i];
                var tracked = Simulation.SpawnTracker.Get(p.Slot);
                if (tracked.Count > p.TrackerIndex)
                {
                    var entityId = tracked[p.TrackerIndex];
                    if (p.Veterancy > 0)
                    {
                        GameBridge.SetVeterancy(entityId, p.Veterancy);
                        _status = $"Spawned {p.Name} for slot {p.Slot} (vet {p.Veterancy})";
                    }
                }
                else if (now > p.Deadline)
                {
                    Plugin.Logger.LogWarning($"Spawn of {p.Name} (slot {p.Slot}) not confirmed within 5 s; veterancy not applied.");
                    if (p.Veterancy > 0) _status = $"Spawn of {p.Name} not confirmed; veterancy not applied.";
                }
                else continue;
                _pendingSpawns.RemoveAt(i--);
            }
        }

        /// <summary>Remove every unit of a slot and forget its tracked spawns.</summary>
        internal void RequestKillAll(int slot)
        {
            _pending.Enqueue(() =>
            {
                GameBridge.KillAllUnits(slot);
                Simulation.SpawnTracker.Clear(slot);
                _pendingSpawns.RemoveAll(p => p.Slot == slot);
                _status = $"Remove requested for all units of slot {slot}.";
            });
        }

        private bool SpawnBoth(bool swapSides)
        {
            if (!TryGetScreenCentreOnGround(out var centre, out var right, out var forward))
            {
                _status = "No camera / ground point found.";
                return false;
            }

            // Teams left/right of the screen centre (camera-relative), converted with the game's own Vector2DUtil.ToVector2D.
            // swapSides puts team A on the right, to alternate starting positions across batch iterations.
            var sign = swapSides ? -1f : 1f;
            var posA = centre - right * (sign * _distance / 2f) + Jitter();
            var posB = centre + right * (sign * _distance / 2f) + Jitter();
            var spawned = SpawnTeam(_a, posA, posB, forward) + SpawnTeam(_b, posB, posA, forward);
            _status = $"Requested {spawned} squad(s) around world ({centre.x:F1}, {centre.y:F1}, {centre.z:F1}). See log.";
            return spawned == _a.Squads + _b.Squads;
        }

        // ---- BatchRunner host ----
        private Simulation.BatchRunner _runner;

        private sealed class Host : Simulation.BatchRunner.IHost
        {
            private readonly TesterWindow _w;
            public Host(TesterWindow w) { _w = w; }
            public int SlotA => _w._a.Slot;
            public int SlotB => _w._b.Slot;
            public string UnitA => Describe(_w._a, _w.SelectedId(_w._a));
            public string UnitB => Describe(_w._b, _w.SelectedId(_w._b));
            public int SquadsA => _w.SquadIds(_w._a).Count;
            public int SquadsB => _w.SquadIds(_w._b).Count;
            public IReadOnlyList<string> SquadIdsA => _w.SquadIds(_w._a);
            public IReadOnlyList<string> SquadIdsB => _w.SquadIds(_w._b);
            public float Distance => _w._distance;
            public int VeterancyA => _w._a.Veterancy;
            public int VeterancyB => _w._b.Veterancy;
            public float HealthA => _w._a.Health;
            public float HealthB => _w._b.Health;
            public bool Spawn(bool swapSides) => _w.SpawnBoth(swapSides);
            public void StartCombat() => _w.StartCombat();
        }

        // ---- Command file host ----
        private Simulation.CommandFile _commands;

        private sealed class CommandHost : Simulation.CommandFile.IHost
        {
            private readonly TesterWindow _w;
            public CommandHost(TesterWindow w) { _w = w; }
            public bool BatchRunning => _w._runner != null && _w._runner.Running;
            public string LastSummaryPath => _w._runner?.LastSummaryPath ?? "";
            public void KillAll()
            {
                GameBridge.KillAllUnits(_w._a.Slot);
                GameBridge.KillAllUnits(_w._b.Slot);
            }

            public bool ApplyAndStartBatch(Dictionary<string, string> args, out string error)
            {
                error = "";
                if (!args.TryGetValue("a", out var a) || !args.TryGetValue("b", out var b)) { error = "A= and B= unit identifiers are required"; return false; }
                if (!_w.TryParseComposition(a, out var compA, out error)) return false;
                if (!_w.TryParseComposition(b, out var compB, out error)) return false;
                _w._a.OverrideId = compA[0].id; _w._a.Composition = compA.Count > 1 || compA[0].count > 1 ? compA : null;
                _w._b.OverrideId = compB[0].id; _w._b.Composition = compB.Count > 1 || compB[0].count > 1 ? compB : null;
                _w._a.Squads = Int(args, "squadsa", _w._a.Squads, 1, 20);
                _w._b.Squads = Int(args, "squadsb", _w._b.Squads, 1, 20);
                _w._distance = Flt(args, "distance", _w._distance, 5f, 300f);
                _w._a.Veterancy = Int(args, "veta", 0, 0, 5);
                _w._b.Veterancy = Int(args, "vetb", 0, 0, 5);
                _w._a.Health = Flt(args, "healtha", 1f, 0.05f, 1f);
                _w._b.Health = Flt(args, "healthb", 1f, 0.05f, 1f);
                if (args.TryGetValue("fog", out var fog)) VisionControl.SetFog(!(fog.Equals("off", StringComparison.OrdinalIgnoreCase) || fog == "0" || fog.Equals("false", StringComparison.OrdinalIgnoreCase)));
                if (args.TryGetValue("speed", out var sp) && float.TryParse(sp, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var spf))
                    GameBridge.SetSpeed(spf);
                var runs = Int(args, "runs", 10, 1, 1000);
                var timeout = Flt(args, "timeout", 120f, 10f, 3600f);
                _w._runner.Start(runs, timeout);
                return true;
            }

            private static int Int(Dictionary<string, string> d, string k, int def, int min, int max)
                => d.TryGetValue(k, out var v) && int.TryParse(v, out var i) ? Math.Clamp(i, min, max) : def;
            private static float Flt(Dictionary<string, string> d, string k, float def, float min, float max)
                => d.TryGetValue(k, out var v) && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? Math.Clamp(f, min, max) : def;
        }

        /// <summary>"id" or "id*2,id2*1" (also '+' as separator).</summary>
        private bool TryParseComposition(string spec, out List<(string id, int count)> comp, out string error)
        {
            comp = new List<(string, int)>();
            error = "";
            foreach (var part in spec.Split(new[] { ',', '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var bits = part.Split('*');
                var id = bits[0].Trim();
                var n = bits.Length > 1 && int.TryParse(bits[1], out var k) ? Math.Clamp(k, 1, 20) : 1;
                if (!KnownUnit(id)) { error = $"unknown unit '{id}' (see units.txt)"; return false; }
                comp.Add((id, n));
            }
            if (comp.Count == 0) { error = "empty unit spec"; return false; }
            return true;
        }

        private bool KnownUnit(string identifier)
        {
            if (_catalogue == null) return false;
            foreach (var list in _catalogue.Values)
                foreach (var u in list)
                    if (string.Equals(u.Identifier, identifier, StringComparison.Ordinal)) return true;
            return false;
        }

        private string SelectedId(TeamConfig team)
        {
            if (!string.IsNullOrEmpty(team.OverrideId)) return team.OverrideId;
            var units = GetUnits(team);
            return units.Count > 0 && team.UnitIndex < units.Count ? units[team.UnitIndex].Identifier : "";
        }

        private int SpawnTeam(TeamConfig team, Vector3 anchor, Vector3 enemyAnchor, Vector3 forward)
        {
            var ids = SquadIds(team);
            if (ids.Count == 0) return 0;
            var own = Vectrics.Vector2DUtil.ToVector2D(anchor);
            var enemy = Vectrics.Vector2DUtil.ToVector2D(enemyAnchor);
            team.Anchor = own;
            var direction = (float)Math.Atan2(enemy.Y - own.Y, enemy.X - own.X); // ASSUMPTION: radians, atan2 convention.
            var count = 0;
            for (var i = 0; i < ids.Count; i++)
            {
                // Squads in a column (screen-vertical), 8 m apart, centred on the team anchor.
                var world = anchor + forward * ((i - (ids.Count - 1) / 2f) * 8f);
                var v = Vectrics.Vector2DUtil.ToVector2D(world);
                if (GameBridge.SpawnUnit(ids[i], team.Slot, v.X, v.Y, direction, team.Health)) count++;
            }
            return count;
        }

        /// <summary>One identifier per squad to spawn (composition if set, else the selected unit x Squads).</summary>
        private List<string> SquadIds(TeamConfig team)
        {
            var result = new List<string>();
            if (team.Composition != null && team.Composition.Count > 0)
            {
                foreach (var (id, n) in team.Composition) for (var k = 0; k < n; k++) result.Add(id);
                return result;
            }
            var single = SelectedId(team);
            if (!string.IsNullOrEmpty(single)) for (var k = 0; k < team.Squads; k++) result.Add(single);
            return result;
        }

        private static string Describe(TeamConfig team, string selected)
            => team.Composition != null && team.Composition.Count > 0
                ? string.Join("+", team.Composition.Select(c => c.count > 1 ? $"{c.id}*{c.count}" : c.id))
                : selected;

        /// <summary>
        /// Ray from the screen centre to the terrain: intersect with a horizontal plane, then refine its height with
        /// the game's BattlefieldUtilExtension.GetFloorHeight(Vector2D) (3 iterations).
        /// </summary>
        private static bool TryGetScreenCentreOnGround(out Vector3 point, out Vector3 right, out Vector3 forward)
        {
            point = Vector3.zero; right = Vector3.right; forward = Vector3.forward;
            var camera = Camera.main;
            if (camera == null) return false;
            var ray = camera.ScreenPointToRay(new Vector3(Screen.width / 2f, Screen.height / 2f, 0f));
            if (Math.Abs(ray.direction.y) < 1e-4f) return false;
            var height = 0f;
            for (var i = 0; i < 3; i++)
            {
                var t = (height - ray.origin.y) / ray.direction.y;
                if (t <= 0f) return false;
                point = ray.origin + ray.direction * t;
                try { height = Assets.Code.BattleUtil.BattlefieldUtilExtension.GetFloorHeight(Vectrics.Vector2DUtil.ToVector2D(point)); }
                catch (Exception ex) { Plugin.Logger.LogWarning($"GetFloorHeight failed: {ex.Message}"); break; }
            }
            var r = camera.transform.right; r.y = 0f; right = r.normalized;
            var f = camera.transform.forward; f.y = 0f; forward = f.normalized;
            var v2 = Vectrics.Vector2DUtil.ToVector2D(point);
            Plugin.Logger.LogInfo($"Camera {camera.transform.position} -> ground {point} -> Vector2D ({v2.X:F1}, {v2.Y:F1})");
            return true;
        }

        // Random offset per team and spawn (Stats.SpawnJitter metres, horizontal). The game simulation is deterministic, so
        // without jitter repeated runs of the same matchup are near-identical; jitter samples terrain/cover variation.
        private static readonly System.Random _rng = new System.Random();
        private static Vector3 Jitter()
        {
            var j = Plugin.SpawnJitter.Value;
            if (j <= 0f) return Vector3.zero;
            return new Vector3((float)(_rng.NextDouble() * 2 - 1) * j, 0f, (float)(_rng.NextDouble() * 2 - 1) * j);
        }
    }
}
