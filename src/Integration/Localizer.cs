using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Data;
using KingArt.Data;
using KingArt.ListWrapper;
using KingArt.Localization.Public;
using KingArt.Localization.Public.Text;

namespace DOW4UnitTester.Integration
{
    /// <summary>
    /// Player-facing names (main thread only). Routes, tried in this order, each logged when Debug.LogLocalization is on
    /// (full detail for the first lookups and for a few well-known identifiers):
    ///  1. UIEntityData inside the asset's UnitySystemData: LocaKeyName, then LocaKeyNameOverride, then _cachedLocaKeyName.
    ///  2. The REGISTERED UIEntityData instances: AbstractSystemData&lt;UIEntitySimulationData&gt;.GetAllEntries(ownerIdentifier)
    ///     (UIEntityData.Register sets the runtime fields such as _identifier, which the asset copy may lack), same keys.
    ///  Each key: ILocalizationService.HasKey(key, true); Localize(key, null, null) is also tried WITHOUT the HasKey gate and
    ///  accepted when it returns non-empty text that differs from the key.
    ///  3. Units only: CrusadeViewModel.GetLocalizedUnitName(identifier) (static), accepted when non-empty and != identifier.
    /// Returns null when nothing was found (callers fall back to DisplayName, then Identifier). Cached per identifier.
    /// </summary>
    internal static class Localizer
    {
        private static ILocalizationService _service;
        private static readonly Dictionary<string, string> _cache = new Dictionary<string, string>(StringComparer.Ordinal);
        private static bool _serviceLookedUp;
        private static int _detailed;
        private const int DetailedLimit = 6;
        private static readonly HashSet<string> AlwaysDetail = new HashSet<string>(StringComparer.Ordinal)
        {
            "bdg_spm_production1_s1", "unit_spm_intercessor_boltrifle_default", "unit_spm_infiltrat_boltcarbine_default",
        };

        internal static int Resolved { get; private set; }
        internal static int Missing { get; private set; }
        internal static readonly Dictionary<string, int> RouteHits = new Dictionary<string, int>(StringComparer.Ordinal);

        internal static void Reset()
        {
            _cache.Clear();
            _service = null;
            _serviceLookedUp = false;
            _detailed = 0;
            Resolved = 0;
            Missing = 0;
            RouteHits.Clear();
        }

        internal static string NameFor(string identifier, SystemDataList systemData, bool isUnit)
        {
            if (string.IsNullOrEmpty(identifier)) return null;
            if (_cache.TryGetValue(identifier, out var cached)) return cached;

            var log = Plugin.LogLocalization.Value && (_detailed < DetailedLimit || AlwaysDetail.Contains(identifier)
                || (identifier.IndexOf("_hq", StringComparison.OrdinalIgnoreCase) >= 0 && identifier.Contains("spm")));
            if (log) _detailed++;
            var trace = log ? new System.Text.StringBuilder($"Loca '{identifier}': service={(Service() != null ? "ok" : "NULL")}") : null;

            string result = null, route = null;
            try
            {
                // Route 1: asset UIEntityData in UnitySystemData.
                var ui = FindUiEntityData(systemData, trace);
                if (ui != null)
                {
                    result = FromUiEntity(ui, "asset", trace);
                    if (result != null) route = "asset UIEntityData";
                }
                else trace?.Append(" | asset UIEntityData: none");

                // Route 2: registered UIEntityData instances for this owner identifier.
                if (result == null)
                {
                    try
                    {
                        var entries = KingArt.Data.AbstractSystemData<UIEntitySimulationData>.GetAllEntries(identifier);
                        var n = entries?.Count ?? 0;
                        trace?.Append($" | registered entries={n}");
                        for (var i = 0; i < n && result == null; i++)
                        {
                            var reg = entries[i]?.TryCast<UIEntityData>();
                            if (reg == null) { trace?.Append($" [#{i} not UIEntityData]"); continue; }
                            result = FromUiEntity(reg, $"registered#{i}", trace);
                            if (result != null) route = "registered UIEntityData";
                        }
                    }
                    catch (Exception ex) { trace?.Append($" | registered: EXC {ex.Message}"); }
                }

                // Route 3: units only, the crusade UI helper.
                if (result == null && isUnit)
                {
                    try
                    {
                        var name = Assets.Code.UI.com.kingart.dow.ui.ViewModels.CrusadeViewModel.GetLocalizedUnitName(identifier);
                        trace?.Append($" | CrusadeViewModel.GetLocalizedUnitName='{name}'");
                        if (!string.IsNullOrWhiteSpace(name) && name != identifier) { result = name.Trim(); route = "CrusadeViewModel"; }
                    }
                    catch (Exception ex) { trace?.Append($" | CrusadeViewModel: EXC {ex.Message}"); }
                }
            }
            catch (Exception ex) { trace?.Append($" | EXC {ex.Message}"); }

            if (result != null)
            {
                Resolved++;
                RouteHits[route] = RouteHits.TryGetValue(route, out var h) ? h + 1 : 1;
            }
            else Missing++;
            if (trace != null)
            {
                trace.Append(result != null ? $" => '{result}' via {route}" : " => (none)");
                Plugin.Logger.LogInfo(trace.ToString());
            }
            _cache[identifier] = result;
            return result;
        }

        private static string FromUiEntity(UIEntityData ui, string label, System.Text.StringBuilder trace)
        {
            if (trace != null)
            {
                trace.Append($" | {label}: _identifier='{Get(() => ui._identifier)}' Identifier='{Get(() => ui.Identifier)}'");
                trace.Append($" _cachedLocaKeyName='{Get(() => ui._cachedLocaKeyName)}'");
            }
            foreach (var (keyName, getter) in new (string, Func<string>)[]
                     {
                         ("LocaKeyName", () => ui.LocaKeyName),
                         ("LocaKeyNameOverride", () => ui.LocaKeyNameOverride),
                         ("_cachedLocaKeyName", () => ui._cachedLocaKeyName),
                     })
            {
                string key;
                try { key = getter(); }
                catch (Exception ex) { trace?.Append($" {keyName}=EXC {ex.Message}"); continue; }
                trace?.Append($" {keyName}='{key}'");
                var text = Localize(key, trace);
                if (text != null) return text;
            }
            return null;
        }

        private static UIEntityData FindUiEntityData(SystemDataList list, System.Text.StringBuilder trace)
        {
            if (list == null) { trace?.Append(" | UnitySystemData=null"); return null; }
            int count;
            try { count = list.Count; }
            catch (Exception ex) { trace?.Append($" | UnitySystemData.Count EXC {ex.Message}"); return null; }
            trace?.Append($" | UnitySystemData.Count={count} [");
            UIEntityData found = null;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var entry = list[i];
                    if (trace != null)
                    {
                        string typeName;
                        try { typeName = entry?.TryCast<Il2CppSystem.Object>()?.GetIl2CppType()?.FullName ?? "null"; }
                        catch (Exception ex) { typeName = "EXC " + ex.Message; }
                        trace.Append(i > 0 ? ", " : "").Append(typeName);
                    }
                    if (found == null) found = entry?.TryCast<UIEntityData>();
                    if (found != null && trace == null) break;
                }
                catch (Exception ex) { trace?.Append($" #{i} EXC {ex.Message}"); }
            }
            trace?.Append(']');
            return found;
        }

        private static string Localize(string key, System.Text.StringBuilder trace)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            var svc = Service();
            if (svc == null) return null;
            var hasKey = false;
            try { hasKey = svc.HasKey(key, true); }
            catch (Exception ex) { trace?.Append($" HasKey=EXC {ex.Message}"); }
            string text = null;
            try { text = svc.Localize(key, null, (Il2CppReferenceArray<TextReplacement>)null); }
            catch (Exception ex) { trace?.Append($" Localize=EXC {ex.Message}"); }
            trace?.Append($" HasKey={hasKey} Localize='{text}'");
            if (string.IsNullOrWhiteSpace(text) || text == key) return null;
            // Without HasKey, reject obvious "missing key" echoes that still contain the key.
            if (!hasKey && text.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0) return null;
            return text.Trim();
        }

        private static ILocalizationService Service()
        {
            if (_service != null || _serviceLookedUp) return _service;
            _serviceLookedUp = true;
            try { _service = KingArt.GameCore.ServiceLocator.GetService<ILocalizationService>(); }
            catch (Exception ex) { Plugin.Logger.LogWarning($"Localizer: ILocalizationService unavailable: {ex.Message}"); }
            if (_service == null) Plugin.Logger.LogWarning("Localizer: ServiceLocator.GetService<ILocalizationService>() returned null.");
            return _service;
        }

        private static string Get(Func<string> get)
        {
            try { return get(); }
            catch (Exception ex) { return "EXC " + ex.Message; }
        }
    }
}
