using System;
using System.Collections.Generic;
using DOW4UnitTester.Integration;
using UnityEngine;

namespace DOW4UnitTester.UI
{
    /// <summary>
    /// "Spawn" panel: owner (Me / Enemy), one tab per faction, a search field and an accordion of three sections
    /// (Structures, Skirmish units, Game units; one open at a time, default Skirmish units), a debug-units toggle and a
    /// one-line status. Clicking a unit queues a single-squad spawn at the crosshair (TesterWindow.RequestSpawn); clicking a
    /// structure queues a finished structure (TesterWindow.RequestSpawnStructure).
    ///
    /// No GUI.BeginScrollView: in game (2026-12-02) the native scroll view mis-mapped clicks together with the GUI.matrix
    /// scaling (wrong rows spawned, clicks elsewhere leaked into the list). The list is plain absolute buttons for the visible
    /// rows, with an integer first-row offset driven by the mouse wheel (Event.current ScrollWheel over the list) and ^/v buttons.
    /// </summary>
    internal sealed class SpawnPanel
    {
        internal const float MaxWidth = 560f;
        internal const float MinWidth = 440f;
        internal const float MinHeight = 420f;
        /// <summary>Current height (UI.SpawnHeight, clamped to the screen by TesterWindow each frame).</summary>
        internal static float Height = 860f;
        private const float RowStride = UiStyle.Row + 2f;
        private const float ScrollColW = 36f;

        private static readonly string[] FactionNames =
            { "Space Marines", "Orks", "Necrons", "Adeptus Mechanicus", "Imperial Guard" };

        private readonly TesterWindow _w;
        private int _factionIndex;
        private string _search = "";
        private int _first;   // index of the first visible row

        private sealed class Item
        {
            public string Name;
            public string Id;
            public UnitEntry Unit;             // set for unit rows
            public StructureEntry Structure;   // set for structure rows
            public bool IsHeader;              // producer sub-header in the Skirmish section: drawn, not clickable
        }

        private static readonly string[] SectionNames = { "Structures", "Skirmish units", "Game units" };
        private const int SectionStructures = 0, SectionSkirmish = 1, SectionGame = 2;
        private const float SectionHeaderH = 32f;
        // Structures / Skirmish units / Game units as a horizontal tab row (true) or the vertical accordion (false); config UI.SpawnSectionsHorizontal.
        private static bool HorizontalSections => Plugin.SpawnSectionsHorizontal.Value;
        private const float SectionTabH = 44f;
        private int _open = SectionSkirmish;

        // Cache of the filtered lists of all three sections, rebuilt when their inputs change (Draw runs several times per frame).
        private readonly List<Item>[] _sections = { new List<Item>(), new List<Item>(), new List<Item>() };
        private int _cacheFaction = -1;
        private string _cacheSearch;
        private bool _cacheDebug;
        private int _cacheVersion = -1;

        internal SpawnPanel(TesterWindow w) { _w = w; }

        internal void Draw(float x, float y0, float width)
        {
            var pad = UiStyle.Pad;
            var inner = width - 2 * pad;
            var left = x + pad;
            var panel = new Rect(x, y0, width, Plugin.SpawnCollapsed.Value ? UiStyle.TitleH : Height);
            OverlayHover.Mark(panel);   // clicks over the panel do not reach the game (PickingSystem.OverUI postfix)
            var y = UiStyle.CollapsiblePanel(panel, "Spawn", Plugin.SpawnCollapsed, out var folded, "click: spawn for me at the crosshair");
            if (folded) return;

            // ---- Faction tabs (widths proportional to the label length) ----
            y = DrawTabs(left, y, inner);
            y += UiStyle.Gap + 4f;

            // ---- Search (applies to the open section) ----
            RefreshLists();
            const float searchLabelW = 64f;
            UiStyle.Label(new Rect(left, y, searchLabelW, UiStyle.Row), "Search", UiStyle.Dim);
            var newSearch = UiStyle.TextField(new Rect(left + searchLabelW, y + 2f, inner - searchLabelW, UiStyle.Row - 4f), _search ?? "");
            if (newSearch != _search) { _search = newSearch; _first = 0; }
            y += UiStyle.Row + UiStyle.Gap;

            // ---- Accordion: three section headers, the open one followed by its list ----
            const float footerH = UiStyle.Row * 2 + UiStyle.Gap + UiStyle.Pad + 8f;
            const float headerStride = SectionHeaderH + 4f;
            const float positionLineH = 22f;   // the "x–y of n" line under the open list
            var regionBottom = panel.yMax - footerH;
            var horizontal = HorizontalSections;
            if (horizontal)
            {
                // Horizontal section tabs (name + count), the open section's list directly below.
                var tabW = inner / SectionNames.Length;
                var ev = Event.current;
                for (var s = 0; s < SectionNames.Length; s++)
                {
                    var open = s == _open;
                    var tr = new Rect(left + s * tabW, y, tabW, SectionTabH);
                    var cell = new Rect(tr.x + (s > 0 ? 1f : 0f), tr.y, tr.width - (s > 0 ? 1f : 0f), tr.height);
                    var hover = ev != null && tr.Contains(ev.mousePosition);
                    UiStyle.Fill(cell, open ? UiStyle.SectionOpenBg : hover ? UiStyle.SectionHoverBg : UiStyle.SectionBg);
                    UiStyle.Fill(new Rect(tr.x, tr.yMax - 3f, tr.width, 3f), open ? UiStyle.Accent : new Color(0f, 0f, 0f, 0f));
                    UiStyle.Label(new Rect(tr.x + 6f, tr.y + 3f, tr.width - 12f, 22f), SectionNames[s],
                        open ? Color.white : UiStyle.Text, UiStyle.FontNormal, TextAnchor.MiddleCenter, bold: true);
                    UiStyle.Label(new Rect(tr.x + 6f, tr.y + 23f, tr.width - 12f, 16f), CountText(s),
                        open ? Color.white : UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleCenter);
                    if (ev != null && ev.type == EventType.MouseDown && ev.button == 0 && hover)
                    {
                        if (!open) { _open = s; _first = 0; }
                        ev.Use();
                    }
                }
                y += SectionTabH;
                var hListH = regionBottom - y - positionLineH - 4f;
                var hListRect = new Rect(left, y, inner, hListH);
                UiStyle.Fill(hListRect, UiStyle.GroupBg);
                UiStyle.Outline(hListRect, UiStyle.PanelBorder);
                DrawList(hListRect, _sections[_open], _open);
                y += hListH + positionLineH + 4f;
            }
            var listH = regionBottom - y - SectionNames.Length * headerStride - positionLineH - 4f;
            for (var s = 0; s < SectionNames.Length && !horizontal; s++)
            {
                var open = s == _open;
                var hr = new Rect(left, y, inner, SectionHeaderH);
                var ev = Event.current;
                var hover = ev != null && hr.Contains(ev.mousePosition);
                // Flat accordion bar (not a button): steel-blue, brighter + amber edge and underline when open.
                UiStyle.Fill(hr, open ? UiStyle.SectionOpenBg : hover ? UiStyle.SectionHoverBg : UiStyle.SectionBg);
                UiStyle.Fill(new Rect(hr.x, hr.y, 4f, hr.height), open ? UiStyle.Accent : UiStyle.SectionStripe);
                if (open) UiStyle.Fill(new Rect(hr.x, hr.yMax - 2f, hr.width, 2f), UiStyle.Accent);
                Icons.Chevron(new Rect(hr.x + 12f, hr.y + (hr.height - 18f) / 2f, 18f, 18f), open, open ? Color.white : UiStyle.Text);
                UiStyle.Label(new Rect(hr.x + 36f, hr.y, hr.width * 0.7f, hr.height), SectionNames[s],
                    open ? Color.white : UiStyle.Text, UiStyle.FontNormal, TextAnchor.MiddleLeft, bold: true);
                UiStyle.Label(new Rect(hr.x, hr.y, hr.width - 12f, hr.height), CountText(s), open ? Color.white : UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
                if (ev != null && ev.type == EventType.MouseDown && ev.button == 0 && hover)
                {
                    if (!open) { _open = s; _first = 0; }
                    ev.Use();
                }
                y += open ? SectionHeaderH : headerStride;   // the open list hangs directly under its header
                if (!open) continue;
                var listRect = new Rect(left, y, inner, listH);
                UiStyle.Fill(listRect, UiStyle.GroupBg);
                UiStyle.Outline(listRect, UiStyle.PanelBorder);
                DrawList(listRect, _sections[s], s);
                y += listH + positionLineH + 4f;
            }

            // ---- Footer: debug toggle + status ----
            var fy = panel.yMax - footerH + 8f;
            UiStyle.Fill(new Rect(left, fy - 4f, inner, 1f), UiStyle.Divider);
            var showDebug = UiStyle.Checkbox(new Rect(left, fy + 2f, inner, UiStyle.Row - 4f), _w.ShowDebugUnits, "Show debug / TLS / deprecated entries");
            if (showDebug != _w.ShowDebugUnits) { _w.ShowDebugUnits = showDebug; _first = 0; }
            fy += UiStyle.Row + UiStyle.Gap;
            var status = _w.Status ?? "";
            var statusColour = status.StartsWith("Spawned", StringComparison.Ordinal) ? UiStyle.Ok
                : status.StartsWith("Error", StringComparison.Ordinal) || status.Contains("failed") || status.Contains("not confirmed") ? UiStyle.Warn
                : UiStyle.Text;
            UiStyle.Label(new Rect(left, fy, inner, UiStyle.Row), status, statusColour);
        }

        private float DrawTabs(float left, float y, float inner)
        {
            const float tabGap = 4f, tabH = 34f, tabPad = 14f;
            var totalChars = 0;
            foreach (var n in FactionNames) totalChars += n.Length;
            var free = inner - tabGap * (FactionNames.Length - 1) - tabPad * FactionNames.Length;
            var tx = left;
            for (var i = 0; i < FactionNames.Length; i++)
            {
                var tw = tabPad + free * FactionNames[i].Length / totalChars;
                var selected = i == _factionIndex;
                if (UiStyle.ToggleButton(new Rect(tx, y, tw, tabH), FactionNames[i], selected, 14) && !selected)
                {
                    _factionIndex = i;
                    _first = 0;
                }
                tx += tw + tabGap;
            }
            return y + tabH;
        }

        private const float EnemyBtnW = 104f;

        private void DrawList(Rect listRect, List<Item> items, int section)
        {
            if (!_w.CatalogueLoaded)
            {
                UiStyle.Label(new Rect(listRect.x + 12f, listRect.y + 12f, listRect.width - 24f, UiStyle.Row),
                    "Unit list not loaded yet (loads automatically once a battle runs).", UiStyle.Dim);
                if (UiStyle.Button(new Rect(listRect.x + 12f, listRect.y + 12f + UiStyle.Row + UiStyle.Gap, 160f, UiStyle.Row), "Load units now", UiStyle.ButtonKind.Primary))
                    _w.RequestLoadUnits();
                return;
            }
            if (items.Count == 0)
            {
                var msg = _search.Trim().Length > 0 ? "Nothing matches the search."
                    : section == SectionGame ? "No units." : "Nothing found (see BepInEx/DOW4UnitTester/catalogue.txt).";
                UiStyle.Label(new Rect(listRect.x + 12f, listRect.y + 12f, listRect.width - 24f, UiStyle.Row), msg, UiStyle.Dim);
                return;
            }

            var visible = Math.Max(1, (int)((listRect.height - 4f) / RowStride));
            var maxFirst = Math.Max(0, items.Count - visible);
            var needsScroll = maxFirst > 0;

            // Mouse wheel over the list: 3 rows per notch.
            var e = Event.current;
            if (needsScroll && e != null && e.type == EventType.ScrollWheel && listRect.Contains(e.mousePosition))
            {
                if (e.delta.y > 0f) _first += 3; else if (e.delta.y < 0f) _first -= 3;
                e.Use();
            }
            _first = Math.Clamp(_first, 0, maxFirst);

            var rowW = listRect.width - (needsScroll ? ScrollColW + 4f : 0f) - 4f;
            var nameW = rowW * 0.58f;
            var last = Math.Min(items.Count - 1, _first + visible - 1);
            for (var i = _first; i <= last; i++)
            {
                var item = items[i];
                var r = new Rect(listRect.x + 2f, listRect.y + 2f + (i - _first) * RowStride, rowW, UiStyle.Row);
                if (item.IsHeader)
                {
                    // Group header: dim uppercase label with a short amber tick and a divider; no button, so clicks do nothing.
                    UiStyle.Fill(new Rect(r.x + 4f, r.y + r.height / 2f - 5f, 3f, 10f), UiStyle.Accent);
                    UiStyle.Fill(new Rect(r.x + 4f, r.yMax - 1f, r.width - 8f, 1f), UiStyle.Divider);
                    UiStyle.Label(new Rect(r.x + 14f, r.y, nameW, r.height), Ellipsize(item.Name.ToUpperInvariant(), nameW, 8.2f), UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleLeft, bold: true);
                    UiStyle.Label(new Rect(r.x + nameW, r.y, r.width - nameW - 10f, r.height), Ellipsize(item.Id, r.width - nameW - 10f, 6.2f), UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
                    continue;
                }
                // Flat row: subtle alternation, slate highlight + amber edge on hover; an invisible button takes the click.
                var rowHover = UiStyle.Hover(r);
                UiStyle.Fill(r, rowHover ? UiStyle.RowHover : (i % 2 == 1 ? UiStyle.RowAlt : new Color(0f, 0f, 0f, 0f)));
                UiStyle.Fill(new Rect(r.x, r.y, 2f, r.height), rowHover ? UiStyle.Accent : new Color(0f, 0f, 0f, 0f));
                // "SPAWN ENEMY" at the right end, drawn before the row button so it takes clicks over its own area.
                var enemyR = new Rect(r.xMax - EnemyBtnW - 2f, r.y + 2f, EnemyBtnW, r.height - 4f);
                if (UiStyle.Button(enemyR, "SPAWN ENEMY", UiStyle.ButtonKind.Danger, UiStyle.FontSmall))
                {
                    if (item.Structure != null) _w.RequestSpawnStructure(item.Structure, forEnemy: true);
                    else _w.RequestSpawn(item.Unit, forEnemy: true);
                }
                if (UiStyle.InvisibleButton(r))
                {
                    // The item comes from the tab, section and search drawn in this very frame and is captured by the queued spawn.
                    if (item.Structure != null) _w.RequestSpawnStructure(item.Structure);
                    else _w.RequestSpawn(item.Unit);
                }
                // Text drawn on top of the (empty) button; labels take no mouse input, so the click still hits the button.
                var indent = section == SectionSkirmish || section == SectionStructures ? 14f : 0f;   // unit rows sit under their group header
                // Columns: title | cost badges | dim identifier (shrinks first).
                var titleW = rowW * 0.44f;
                const float costW = 150f;
                var idX = r.x + titleW + costW;
                UiStyle.Label(new Rect(r.x + 10f + indent, r.y, titleW - 14f - indent, r.height), Ellipsize(item.Name, titleW - 14f - indent, 7.6f), rowHover ? Color.white : UiStyle.Text);
                UiStyle.CostBadges(new Rect(r.x + titleW, r.y, costW - 6f, r.height),
                    item.Structure != null ? PriceTable.ForStructure(item.Structure.Identifier) : PriceTable.ForUnit(item.Id));
                var idW = r.xMax - EnemyBtnW - 8f - idX - 10f;
                if (idW > 40f)
                    UiStyle.Label(new Rect(idX, r.y, idW, r.height), Ellipsize(item.Id, idW, 6.2f), UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
            }

            if (!needsScroll) return;
            // Scroll column: ^ button, position track, v button.
            var cx = listRect.xMax - ScrollColW - 2f;
            var upR = new Rect(cx, listRect.y + 2f, ScrollColW, UiStyle.Row);
            var downR = new Rect(cx, listRect.yMax - 2f - UiStyle.Row, ScrollColW, UiStyle.Row);
            if (UiStyle.Button(upR, "^")) _first = Math.Max(0, _first - Math.Max(1, visible - 1));
            if (UiStyle.Button(downR, "v")) _first = Math.Min(maxFirst, _first + Math.Max(1, visible - 1));
            var track = new Rect(cx + ScrollColW / 2f - 3f, upR.yMax + 6f, 6f, downR.y - upR.yMax - 12f);
            UiStyle.Fill(track, UiStyle.Divider);
            var thumbH = Math.Max(24f, track.height * visible / items.Count);
            var thumbY = track.y + (track.height - thumbH) * _first / maxFirst;
            UiStyle.Fill(new Rect(track.x, thumbY, track.width, thumbH), UiStyle.Accent);
            UiStyle.Label(new Rect(listRect.x, listRect.yMax + 2f, listRect.width - 4f, 18f),
                $"{_first + 1}–{last + 1} of {items.Count}  (mouse wheel or ^ v)", UiStyle.Dim, UiStyle.FontSmall, TextAnchor.MiddleRight);
        }

        /// <summary>Shortens text with "…" when it would not fit (rough average glyph width estimate); the label also clips.</summary>
        private static string Ellipsize(string text, float width, float avgGlyph)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var max = Math.Max(4, (int)(width / avgGlyph));
            return text.Length <= max ? text : text.Substring(0, max - 1).TrimEnd() + "…";
        }

        private string CountText(int section)
        {
            if (!_w.CatalogueLoaded) return "";
            if (section == SectionSkirmish)
            {
                // Groups may share units (one unit offered by several buildings): count distinct units.
                var distinct = new HashSet<string>(StringComparer.Ordinal);
                foreach (var it in _sections[section]) if (!it.IsHeader && it.Id != null) distinct.Add(it.Id);
                return distinct.Count == 1 ? "1 unit" : $"{distinct.Count} units";
            }
            var n = 0;
            foreach (var it in _sections[section]) if (!it.IsHeader) n++;
            return n == 1 ? "1 item" : $"{n} items";
        }

        private void RefreshLists()
        {
            var version = _w.CatalogueVersion;
            if (_cacheFaction == _factionIndex && _cacheSearch == _search && _cacheDebug == _w.ShowDebugUnits && _cacheVersion == version) return;
            var faction = GameBridge.PlayableFactions[_factionIndex];
            foreach (var list in _sections) list.Clear();
            foreach (var (title, items) in _w.GetStructureGroups(faction, _search))
            {
                _sections[SectionStructures].Add(new Item { Name = title, Id = items.Count == 1 ? "1 structure" : $"{items.Count} structures", IsHeader = true });
                foreach (var st in items)
                    _sections[SectionStructures].Add(new Item { Name = st.Title, Id = st.Identifier, Structure = st });
            }
            foreach (var (group, units) in _w.GetSkirmishGroups(faction, _search))
            {
                _sections[SectionSkirmish].Add(new Item { Name = group.Title, Id = units.Count == 1 ? "1 unit" : $"{units.Count} units", IsHeader = true });
                foreach (var su in units)
                    _sections[SectionSkirmish].Add(new Item { Name = su.Unit.Title, Id = su.Unit.Identifier, Unit = su.Unit });
            }
            foreach (var u in _w.GetUnits(faction, _search))
                _sections[SectionGame].Add(new Item { Name = u.Title, Id = u.Identifier, Unit = u });
            _cacheFaction = _factionIndex;
            _cacheSearch = _search;
            _cacheDebug = _w.ShowDebugUnits;
            _cacheVersion = version;
        }

        private static string SlotText(int slot) => slot > 0 ? slot.ToString() : "?";
    }
}
