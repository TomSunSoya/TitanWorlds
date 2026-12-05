using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class BlueprintReformStageTests
    {
        private const EBlueprintPasteResult Reform = EBlueprintPasteResult.HasReform;

        internal static void Register(Action<string, Action> run)
        {
            RunWithGameTypes("blueprint skips zero-cost reform on identical 5x tiles", () =>
                Check(Resolve(Reform, new byte[] { 32, 0, 254, 255, 97 }, new byte[] { 32, 64, 96, 128, 97 }) == 0));
            RunWithGameTypes("blueprint preserves zero-cost changes to foundation type or paint", () =>
            {
                Check(Resolve(Reform, new byte[] { 64 }, new byte[] { 32 }) == Reform);
                Check(Resolve(Reform, new byte[] { 33 }, new byte[] { 32 }) == Reform);
            });
            RunWithGameTypes("blueprint retains true reform and native build errors", () =>
            {
                foreach (var bit in new[] { EBlueprintPasteResult.BuildingNeedReform, EBlueprintPasteResult.HasError })
                    Check(Resolve(Reform | bit, new byte[] { 32 }, new byte[] { 32 }) == (Reform | bit));
                Check(Resolve(Reform, new byte[] { 32 }, new byte[] { 0 }, foundations: 1) == Reform);
                Check(Resolve(Reform, new byte[] { 32 }, new byte[] { 32 }, soil: -20) == Reform);
                Check(Resolve(Reform, new byte[] { 32 }, new byte[] { 32 }, soil: 20) == Reform);
            });
            RunWithGameTypes("blueprint keeps automatic fill, ruin removal, palette import and unknown buffers", () =>
            {
                var one = new byte[] { 32 };
                Check(Resolve(Reform, one, one, auto: true) == Reform);
                Check(Resolve(Reform, one, one, ruin: true) == Reform);
                Check(Resolve(Reform, one, one, palette: true) == Reform);
                Check(Resolve(Reform, one, null) == Reform);
                Check(Resolve(Reform, one, new byte[] { 32, 32 }) == Reform);
            });

            void RunWithGameTypes(string name, Action test) => run(name, () =>
            {
                var context = AssemblyLoadContext.Default;
                context.Resolving += ResolveGameType;
                try { test(); }
                finally { context.Resolving -= ResolveGameType; }
            });
        }

        private static Assembly ResolveGameType(AssemblyLoadContext context, AssemblyName name)
        {
            if (name.Name != "Assembly-CSharp") return null;
            string managed = (string)AppContext.GetData("TitanWorlds.Validation.ManagedDirectory");
            if (string.IsNullOrEmpty(managed)) return null;
            string assembly = Path.Combine(managed, "Assembly-CSharp.dll");
            return File.Exists(assembly) ? context.LoadFromAssemblyPath(assembly) : null;
        }

        private static EBlueprintPasteResult Resolve(EBlueprintPasteResult result, byte[] preview, byte[] current,
            int foundations = 0, int soil = 0, bool auto = false, bool ruin = false, bool palette = false) =>
            BlueprintReformStagePatches.ResolveStage(result, foundations, soil, auto, ruin, palette, preview, current);

        private static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("unexpected blueprint reform stage");
        }
    }
}
