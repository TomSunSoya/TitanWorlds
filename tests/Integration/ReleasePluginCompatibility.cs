using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using HarmonyLib;

namespace TitanWorlds.ValidationTests
{
    internal static partial class CompatInstructionStream
    {
        private static readonly Dictionary<string, Assembly> Plugins = new Dictionary<string, Assembly>();
        private static readonly ConditionalWeakTable<System.Reflection.Emit.ILGenerator, MethodBase> Originals =
            new ConditionalWeakTable<System.Reflection.Emit.ILGenerator, MethodBase>();

        // A separate process runs CIL checks with the game's HarmonyX.
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 7 && (args[0] == "--upgrade-pairs" || args[0] == "--upgrade-plans"))
                {
                    UpgradeReaderChecks.CheckInputs(args);
                    UpgradeReaderChecks.ComparePairs(args[5], args[6], args[0] == "--upgrade-plans");
                    return 0;
                }
                if (args.Length == 5 && args[0] == "--upgrade-reader")
                {
                    UpgradeReaderChecks.CheckInputs(args);
                    CompatibilityReleaseChecks.EnsureSyntheticBepInExPaths();
                    UpgradeReaderChecks.Run();
                    return 0;
                }
                bool companion = args.Length == 5 && args[0] == "--upgrade-companion";
                if (companion) args = args.Skip(1).ToArray();
                if (args.Length != 3 && args.Length != 4)
                    throw new ArgumentException("Expected managed directory, BepInEx core, candidate DLL and optional plugin directory.");
                string[] pluginFiles = args.Length == 4 ? Directory.GetFiles(args[3], "*.dll", SearchOption.AllDirectories) : Array.Empty<string>();
                string PluginFile(string name)
                {
                    var matches = pluginFiles.Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), name,
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matches.Length > 1) throw new InvalidDataException("Multiple copies of " + name + " in " + args[3]);
                    return matches.SingleOrDefault();
                }
                AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
                {
                    string name = new AssemblyName(request.Name).Name;
                    if (name == "TitanWorlds") return Assembly.LoadFrom(args[2]);
                    foreach (string dir in new[] { args[1], args[0] })
                    {
                        string file = Path.Combine(dir, name + ".dll");
                        if (File.Exists(file)) return Assembly.LoadFrom(file);
                    }
                    string plugin = PluginFile(name);
                    return plugin == null ? null : Assembly.LoadFrom(plugin);
                };
                Assembly.LoadFrom(Path.Combine(args[1], "0Harmony.dll"));
                CompatibilityReleaseChecks.EnsureSyntheticBepInExPaths();
                if (companion)
                {
                    UpgradeCompanionChecks.Run(PluginFile("DSPModSave"), PluginFile("UXAssist"));
                    return 0;
                }
                CompatibilityReleaseChecks.CheckMetadataObservers();
                CheckNativeVeinQueries();
                if (args.Length == 3)
                {
                    ScaledPlanetHeightmapTests.CheckCaptures();
                    LoadingPerformanceTests.CheckInstallation();
                    return 0;
                }
                foreach (string name in new[] { "UXAssist", "CheatEnabler" })
                {
                    string path = PluginFile(name) ?? throw new FileNotFoundException(name + ".dll not found in " + args[3]);
                    Assembly plugin = Assembly.LoadFrom(path);
                    Plugins.Add(name, plugin);
                    LogAssembly("TW_COMPAT_DLL", plugin);
                }
                RunCases();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        // Bind game and Harmony types after the resolver for this run is installed.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckNativeVeinQueries()
        {
            Type patch = typeof(TitanWorlds.GameIntegration.GeometryCompatibilityPatches);
            var rewrite = patch.GetMethod("UseBaseVeinHeights", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (var type in new[] { typeof(PlanetAlgorithm), typeof(PlanetAlgorithm11), typeof(PlanetAlgorithm12), typeof(PlanetAlgorithm13) })
            {
                IList source = Read(type.GetMethod(nameof(PlanetAlgorithm.GenerateVeins)));
                IList result = (IList)rewrite.Invoke(null, new object[] { source });
                VerifyTargets(result);
                var calls = result.Cast<CodeInstruction>().Select(c => c.operand).OfType<MethodInfo>().Where(m => m.DeclaringType == patch);
                if (!calls.Select(m => m.Name).SequenceEqual(new[] { "QueryScreeningVeinHeight", "QueryBaseVeinHeight", "AddWorldVein" }))
                    throw new InvalidProgramException("Unexpected native vein calls in " + type);
            }
            Console.WriteLine("PASS release DLL vein screening and final placement in all four native generators");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunCases()
        {
            LogAssembly("TW_COMPAT_HARMONY", typeof(PatchProcessor).Assembly);
            CompatibilityReleaseChecks.RunReview3();
            CheatEnablerCompatTests.RegisterCases((name, check) =>
            {
                check();
                Console.WriteLine("PASS release DLLs: " + name);
            });
            UxAssistStationTipQuitChecks.Run(Plugins["UXAssist"]);
        }

        private static void LogAssembly(string marker, Assembly assembly)
        {
            using var file = File.OpenRead(assembly.Location);
            using var sha = SHA256.Create();
            Console.WriteLine(marker + " " + assembly.FullName + " sha256=" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""));
        }

        internal static IList Read(MethodBase method)
        {
            var code = PatchProcessor.GetOriginalInstructions(method, out var generator);
            Generators.Add(code, generator);
            Originals.Add(generator, method);
            VerifyTargets(code);
            return code;
        }

        internal static bool ApplyExternal(IList code, string typeName, string methodName)
        {
            string plugin = typeName.Substring(0, typeName.IndexOf('.'));
            Type owner = Plugins[plugin].GetType(typeName, true);
            MethodInfo method = owner.GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic |
                BindingFlags.Public | BindingFlags.DeclaredOnly) ?? throw new MissingMethodException(typeName, methodName);
            // UXAssist 1.6.5 also receives the original method from HarmonyX.
            // Rewritten streams retain their generator and thus their original target.
            object[] args = method.GetParameters().Select(p =>
            {
                if (p.ParameterType == typeof(System.Reflection.Emit.ILGenerator)) return (object)Generator(code);
                if (p.ParameterType == typeof(MethodBase) && Originals.TryGetValue(Generator(code), out var original))
                    return original;
                if (p.ParameterType.IsInstanceOfType(code)) return code;
                throw new InvalidOperationException("Unsupported external transpiler parameter " + p.ParameterType);
            }).ToArray();
            var result = (IEnumerable)method.Invoke(null, args);
            object[] instructions = result.Cast<object>().ToArray();
            code.Clear();
            foreach (object instruction in instructions) code.Add(instruction);
            VerifyTargets(code);
            return true;
        }
    }
}
