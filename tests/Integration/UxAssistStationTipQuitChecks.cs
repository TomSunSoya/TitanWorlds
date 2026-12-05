using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using HarmonyLib;
using TitanWorlds.Compatibility;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class UxAssistStationTipQuitChecks
    {
        // The vendor type's static constructor loads three display sprites.
        private sealed class NoSprites : ResourcesAPI
        {
            protected override UnityEngine.Object Load(string path, Type type) => null;
        }

        internal static void Run(Assembly ux)
        {
            var other = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UXAssist") { Version = new System.Version(1, 6, 5) }, AssemblyBuilderAccess.Run);
            other.DefineDynamicModule("UXAssist");
            Check(UxAssistStationTips.DetachForQuit(other, null) == null && UxAssistStationTips.DetachForQuit(null, null) == null,
                "An absent or different UXAssist build must bypass the workaround.");
            if (ux.ManifestModule.ModuleVersionId != new Guid("d94ce335-4446-4f7a-aea8-aa2cf76dc6b5"))
            {
                Console.WriteLine("SKIP station tip quit checks for a different UXAssist build.");
                return;
            }

            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var registry = ux.GetType("UXAssist.Common.ModFeatures.ModFeatureRegistry", true);
            var started = registry.GetField("_deferredLifecycleStarted", flags);
            var startCode = PatchProcessor.GetOriginalInstructions(registry.GetMethod("StartAll", flags));
            var stopCode = PatchProcessor.GetOriginalInstructions(registry.GetMethod("UninitAll", flags));
            Check(startCode[0].opcode == OpCodes.Ldc_I4_1 && startCode[1].StoresField(started) &&
                stopCode[0].opcode == OpCodes.Ldc_I4_0 && stopCode[1].StoresField(started),
                "Unexpected vendor feature start/uninit order.");
            Check(!(bool)started.GetValue(null) && UxAssistStationTips.DetachForQuit(ux, null) == null,
                "Touching the panel before UXAssist.StartAll would initialize sprites.");
            var previous = ResourcesAPI.overrideAPI;
            ResourcesAPI.overrideAPI = new NoSprites();
            started.SetValue(null, true);
            try
            {
                CheckPanel(ux.GetType("UXAssist.Patches.Logistics.RealtimeLogisticsInfoPanel", true), started);
                Console.WriteLine("PASS UXAssist 1.6.4 station tip quit fields, Unity equality, lifecycle order, repeat and ordinary cleanup CIL");
            }
            finally
            {
                started.SetValue(null, false);
                ResourcesAPI.overrideAPI = previous;
            }
        }

        private static void CheckPanel(Type panel, FieldInfo started)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            FieldInfo Field(string name) => panel.GetField(name, flags);
            var root = Field("_stationTipsRoot");
            var active = Field("_stationTips");
            var pool = (Array)Field("StationTipsRecycle").GetValue(null);
            var count = Field("_stationTipsRecycleCount");
            var prefab = Field("_tipPrefab");
            var transport = Field("_lastTransport");
            var hide = panel.GetMethod("HideAndRecycleStationTips", flags);
            var tipType = active.FieldType.GetElementType();
            var recycle = panel.GetMethod("RecycleStationTips", flags);
            var release = panel.GetMethod("ReleaseStationTip", flags);
            // Desktop CLR cannot JIT Unity's SetActive internal call. Inspect the
            // release DLL's actual cleanup flow and exercise its input fields below.
            var hideCode = PatchProcessor.GetOriginalInstructions(hide);
            Check(hideCode[0].LoadsField(root) && hideCode[1].opcode == OpCodes.Dup &&
                (hideCode[2].opcode == OpCodes.Brtrue || hideCode[2].opcode == OpCodes.Brtrue_S) &&
                hideCode.Any(i => i.Calls(typeof(GameObject).GetMethod("SetActive"))) &&
                hideCode.Any(i => i.Calls(recycle)) && hideCode.Any(i => i.StoresField(transport)), "Unexpected root cleanup CIL.");
            var recycleCode = PatchProcessor.GetOriginalInstructions(recycle);
            Check(recycleCode.Any(i => i.LoadsField(active)) && recycleCode.Any(i => i.Calls(release)) &&
                recycleCode.Any(i => i.StoresField(active)) && PatchProcessor.GetOriginalInstructions(release)
                    .Any(i => i.Calls(tipType.GetMethod("ResetStationTip", BindingFlags.Instance | BindingFlags.NonPublic))),
                "Unexpected child recycle CIL.");
            foreach (string ordinary in new[] { "OnGameBegin", "OnGameEnd", "Enable" })
                Check(PatchProcessor.GetOriginalInstructions(panel.GetMethod(ordinary, flags)).Any(i => i.Calls(hide)),
                    ordinary + " lost its ordinary cleanup.");
            var plugin = typeof(UxAssistStationTips).Assembly.GetType("TitanWorlds.Plugin.TitanWorldsPlugin", true);
            var detach = typeof(UxAssistStationTips).GetMethod("DetachForQuit", flags);
            var beforeQuit = plugin.GetMethod("BeforeNativeQuit", flags);
            var warn = plugin.GetMethod("SafeLogWarning", flags);
            const BindingFlags handlers = BindingFlags.Instance | BindingFlags.NonPublic;
            var nativeQuit = typeof(DSPGame).GetMethod(nameof(DSPGame.HandleMonoApplicationQuit));
            var beforeQuitCode = PatchProcessor.GetOriginalInstructions(beforeQuit);
            int detachIndex = beforeQuitCode.FindIndex(i => i.Calls(detach));
            int tryStart = beforeQuitCode.FindIndex(i => i.blocks.Any(b => b.blockType == ExceptionBlockType.BeginExceptionBlock));
            int catchStart = beforeQuitCode.FindIndex(i => i.blocks.Any(b => b.blockType == ExceptionBlockType.BeginCatchBlock));
            int warnIndex = beforeQuitCode.FindIndex(i => i.Calls(warn));
            Check(PatchProcessor.GetOriginalInstructions(typeof(GlobalObject).GetMethod("OnApplicationQuit", handlers)).Any(i => i.Calls(nativeQuit)) &&
                PatchProcessor.GetOriginalInstructions(nativeQuit).First(i => i.opcode == OpCodes.Call)
                    .Calls(typeof(GameMain).GetMethod(nameof(GameMain.HandleApplicationQuit))) &&
                detachIndex >= 0 && !PatchProcessor.GetOriginalInstructions(plugin.GetMethod("OnDestroy", handlers)).Any(i => i.Calls(detach)),
                "The native quit path must detach UXAssist's UI before GameMain.End.");
            Check(beforeQuit.GetMethodBody().ExceptionHandlingClauses.Any(c =>
                    c.Flags == ExceptionHandlingClauseOptions.Clause && c.CatchType == typeof(Exception)) &&
                tryStart >= 0 && catchStart > tryStart &&
                detachIndex >= tryStart && detachIndex < catchStart && warnIndex >= catchStart,
                "BeforeNativeQuit must catch Exception around DetachForQuit so quit autosave always runs.");
            var pointer = typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
            GameObject Wrapper(bool alive)
            {
                var go = (GameObject)FormatterServices.GetUninitializedObject(typeof(GameObject));
                if (alive) pointer.SetValue(go, new IntPtr(1));
                return go;
            }
            var live = Wrapper(true);
            var destroyed = Wrapper(false);
            Check(live != null && destroyed == null && !ReferenceEquals(destroyed, null), "Unexpected Unity object equality.");

            foreach (string state in new[] { "live", "null", "destroyed" })
            {
                var go = state == "live" ? live : state == "destroyed" ? destroyed : null;
                var tip = FormatterServices.GetUninitializedObject(tipType);
                pointer.SetValue(tip, new IntPtr(1)); // Live component, missing native children.
                var tips = (Array)active.GetValue(null);
                tips.SetValue(tip, 0);
                pool.SetValue(tip, 0);
                count.SetValue(null, 1);
                root.SetValue(null, go);
                prefab.SetValue(null, destroyed);
                transport.SetValue(null, FormatterServices.GetUninitializedObject(typeof(PlanetTransport)));
                started.SetValue(null, false); // UXAssist uninitializes before Titan Worlds.
                Check(UxAssistStationTips.DetachForQuit(panel.Assembly, null) == null && ReferenceEquals(root.GetValue(null), go) &&
                    ReferenceEquals(tips.GetValue(0), tip) && (int)count.GetValue(null) == 1,
                    "Quit touched vendor fields after UXAssist.UninitAll.");
                started.SetValue(null, true);
                int hides = 0;
                string observed = UxAssistStationTips.DetachForQuit(panel.Assembly, visible =>
                {
                    Check(ReferenceEquals(visible, live), "Attempted to hide a destroyed or missing root.");
                    hides++;
                });
                Check(observed == state && hides == (state == "live" ? 1 : 0), "Wrong hide behavior for " + state);
                Check(root.GetValue(null) == null && prefab.GetValue(null) == null && transport.GetValue(null) == null &&
                    (int)count.GetValue(null) == 0 && pool.Cast<object>().All(x => x == null) &&
                    tips.Cast<object>().All(x => x == null), "Quit retained station UI state for " + state);
                Check(UxAssistStationTips.DetachForQuit(panel.Assembly, null) == "null", "Repeated quit was not harmless.");
            }
            root.SetValue(null, live);
            var unexpected = new InvalidOperationException("fixture hide failure");
            try { UxAssistStationTips.DetachForQuit(panel.Assembly, _ => throw unexpected); }
            catch (InvalidOperationException e) when (ReferenceEquals(e, unexpected)) { return; }
            throw new InvalidOperationException("Unexpected hide failure was suppressed.");
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
