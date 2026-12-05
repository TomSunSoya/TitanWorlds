using System;
using System.Reflection;
using UnityEngine;

namespace TitanWorlds.Compatibility
{
    internal static class UxAssistStationTips
    {
        internal const string PluginGuid = "org.soardev.uxassist";
        private static readonly Guid Module164 = new Guid("d94ce335-4446-4f7a-aea8-aa2cf76dc6b5");
        private const string PanelType = "UXAssist.Patches.Logistics.RealtimeLogisticsInfoPanel";

        internal static string DetachForQuit(Assembly assembly, Action<GameObject> hideRoot)
        {
            if (assembly == null || assembly.ManifestModule.ModuleVersionId != Module164) return null;
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
            // The panel initializer loads Unity sprites. Only inspect it between
            // UXAssist.StartAll and UninitAll; the registry itself only owns managed state.
            var registry = assembly.GetType("UXAssist.Common.ModFeatures.ModFeatureRegistry", true);
            var started = registry.GetField("_deferredLifecycleStarted", flags) ??
                throw new MissingFieldException(registry.FullName, "_deferredLifecycleStarted");
            if (!(bool)started.GetValue(null)) return null;

            Type panel = assembly.GetType(PanelType, true);
            FieldInfo Field(string name) => panel.GetField(name, flags) ?? throw new MissingFieldException(PanelType, name);
            var rootField = Field("_stationTipsRoot");
            var prefab = Field("_tipPrefab");
            var active = Field("_stationTips");
            var recycled = Field("StationTipsRecycle");
            var count = Field("_stationTipsRecycleCount");
            var transport = Field("_lastTransport");
            var root = (GameObject)rootField.GetValue(null);

            // The scene owns the root, its prefab and all tip children. Nothing can
            // reuse this pool after quit. A surviving tip may already have lost
            // individual icons or labels that UXAssist's ResetStationTip touches.
            rootField.SetValue(null, null);
            prefab.SetValue(null, null);
            var tips = (Array)active.GetValue(null);
            Array.Clear(tips, 0, tips.Length);
            var pool = (Array)recycled.GetValue(null);
            Array.Clear(pool, 0, pool.Length);
            count.SetValue(null, 0);
            transport.SetValue(null, null);
            if (root == null) return ReferenceEquals(root, null) ? "null" : "destroyed";
            hideRoot(root);
            return "live";
        }
    }
}
