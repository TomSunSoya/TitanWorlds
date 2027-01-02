using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using TitanWorlds.Compatibility;

namespace MethodProfileGenerator
{
    internal static class Program
    {
        private sealed class MethodSpec
        {
            public string Key;
            public MethodSpec(string key) { Key = key; }
        }

        private sealed class ShapeSpec
        {
            public string Type;
            public string[] Fields;
            public ShapeSpec(string type, params string[] fields) { Type = type; Fields = fields; }
        }

        private sealed class FeatureSpec
        {
            public string Feature;
            public string Variant = "";
            public MethodSpec[] Methods;
            public ShapeSpec[] Shapes;
        }

        private static readonly FeatureSpec[] Features =
        {
            new FeatureSpec
            {
                Feature = "LoadingWaitDraw",
                Methods = new[]
                {
                    M("FactoryModel::LateUpdate()"),
                    M("FactoryModel::DrawInstancedBatches(UnityEngine.Camera,System.Boolean)"),
                    M("FactoryModel::DrawMinimapBatches(UnityEngine.Camera)"),
                    M("GameMain::get_isLoading()"),
                    M("GameMain::get_isRunning()"),
                    M("GameMain::get_gameTick()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_localStar()"),
                    M("GameMain::get_instance()"),
                    M("StarData::get_loaded()"),
                },
                Shapes = new[]
                {
                    S("FactoryModel", "planet"),
                    S("PlanetData", "galaxy", "star", "factoryModel", "factoryLoaded", "factoryLoading",
                        "factory", "wanted", "loaded", "factingCompletedStage"),
                    S("StarData", "galaxy", "id", "planetCount", "planets")
                }
            },
            new FeatureSpec
            {
                Feature = "ModelingAdvance",
                Methods = new[]
                {
                    M("PlanetModelingManager::ModelingPlanetCoroutine()"),
                    M("PlanetModelingManager::ModelingPlanetMain(PlanetData)"),
                    M("GameMain::get_isRunning()"),
                    M("GameMain::get_isLoading()"),
                    M("GameMain::get_isPaused()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_localStar()"),
                    M("GameMain::get_instance()"),
                    M("StarData::get_loaded()"),
                },
                Shapes = new[]
                {
                    S("PlanetModelingManager", "currentModelingPlanet", "currentModelingStage",
                        "currentModelingSeamNormal"),
                    S("PlanetData", "wanted", "loaded", "star", "galaxy", "factoryLoaded"),
                    S("StarData", "galaxy", "id", "planets", "planetCount")
                }
            },
            new FeatureSpec
            {
                Feature = "MinimapUpload",
                Methods = new[]
                {
                    M("MiniBlockContainer::Draw(UnityEngine.Camera)"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_isRunning()"),
                    M("GameMain::get_isLoading()"),
                    M("GameMain::get_instance()"),
                    M("PlanetFactory::get_planet()"),
                },
                Shapes = new[]
                {
                    S("MiniBlockContainer", "blockPool", "cursor", "computeBuffer"),
                    S("MiniBlock", "*"),
                    S("PlanetData", "factoryModel", "factory", "factoryLoaded")
                }
            },
            new FeatureSpec
            {
                Feature = "FirstLandingUpload",
                Methods = new[]
                {
                    M("PlanetModelingManager::LoadingPlanetFactoryMain(PlanetData)"),
                    M("PlanetFactory::CreateEntityDisplayComponents(System.Int32)"),
                    M("GPUInstancingManager::AddModel(System.Int32,System.Int32,UnityEngine.Vector3,UnityEngine.Quaternion,System.Boolean)"),
                    M("GPUInstancingManager::get_activeFactory()"),
                    M("PlanetFactory::get_planet()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_gpuiManager()"),
                    M("GameMain::get_instance()"),
                },
                Shapes = new[]
                {
                    S("PlanetModelingManager", "currentFactingPlanet", "currentFactingStage"),
                    S("PlanetData", "factoryLoading", "factoryLoaded", "factingCompletedStage", "factory")
                }
            },
            new FeatureSpec
            {
                Feature = "FlattenLocalization",
                Methods = new[]
                {
                    M("PlanetFactory::LocalizeEntities()"),
                    M("PlanetFactory::FlattenTerrain(UnityEngine.Vector3,UnityEngine.Quaternion,UnityEngine.Bounds,System.Single,System.Single,System.Boolean,System.Boolean,System.Boolean,System.Boolean,SkillTarget,UnityEngine.Bounds)"),
                    M("PlanetFactory::BeginFlattenTerrain()"),
                    M("PlanetFactory::EndFlattenTerrain()"),
                    M("PlanetFactory::get_planet()"),
                    M("PlanetData::get_realRadius()"),
                    M("EntityData::get_localized()"),
                    M("PlanetRawData::get_dataLength()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_instance()"),
                },
                Shapes = new[]
                {
                    S("PlanetFactory", "entityPool", "entityCursor", "vegePool", "vegeCursor", "veinPool", "veinCursor"),
                    S("PlanetData", "data", "modData", "type", "factoryLoading", "factoryLoaded",
                        "factingCompletedStage", "factory"),
                    S("EntityData", "id"),
                    S("VeinData", "id", "pos"),
                    S("VegeData", "id"),
                    S("PlanetRawData", "modData")
                }
            },
            new FeatureSpec
            {
                Feature = "SingleInputSmelt",
                Methods = new[]
                {
                    M("GameLogic::_assembler_parallel(System.Int32,System.Int32,System.Int32,System.Int32)"),
                    M("FactorySystem::GameTick(System.Int64,System.Boolean)"),
                    M("AssemblerComponent::SetPCState(PowerConsumerComponent[])"),
                    M("PowerConsumerComponent::SetRequiredEnergy(System.Boolean,System.Int32)"),
                    M("AssemblerComponent::UpdateNeeds()"),
                    M("AssemblerComponent::InternalUpdate(System.Single,System.Int32[],System.Int32[])"),
                    M("GameMain::Begin()"),
                    M("GameMain::End()"),
                    M("GameMain::get_galaxy()"),
                    M("GameMain::get_isPaused()"),
                    M("GameMain::get_instance()"),
                },
                Shapes = new[]
                {
                    S("AssemblerComponent", "*"),
                    S("PowerConsumerComponent", "*"),
                    S("RecipeExecuteData", "*")
                }
            },
            new FeatureSpec
            {
                Feature = "ProliferatorGoalRead",
                Methods = new[]
                {
                    M("GD_ProliferatorIncEffect::Determine()"),
                },
                Shapes = new[]
                {
                    S("AssemblerComponent", "*")
                }
            },
            new FeatureSpec
            {
                Feature = "UnsprayedCompletion",
                Methods = new[] { M("AssemblerComponent::split_inc_level(System.Int32&,System.Int32&,System.Int32)") },
                Shapes = new[] { S("Cargo", "incTableMilli", "powerTable") }
            },
            new FeatureSpec
            {
                Feature = "GalaxySaveLock",
                Methods = new[]
                {
                    M("GameSave::SaveCurrentGame(System.String)"),
                    M("GameData::Export(System.IO.BinaryWriter)"),
                    M("GalaxyData::ExportRuntimeData(System.IO.BinaryWriter)"),
                    M("PlanetData::get_astroId()"),
                    M("PlanetData::ValidateScanningStatus(System.Boolean&)"),
                    M("PlanetData::ExportScannedData(System.IO.BinaryWriter)"),
                    M("VeinGroup::Export(System.IO.BinaryWriter)"),
                    M("PlanetModelingManager::PlanetScanThreadMain()"),
                    M("PlanetModelingManager::PlanetComputeThreadMain()"),
                },
                Shapes = new[]
                {
                    S("PlanetModelingManager", "planetProcessingLock", "scanBusy", "computeBusy"),
                    S("GalaxyData", "stars", "starCount"),
                    S("StarData", "planets", "planetCount"),
                    S("PlanetData", "scanned", "birthPoint", "veinGroups", "veinGroupsLock", "vegeCollectionActive"),
                    S("VeinGroup", "*")
                }
            },
            new FeatureSpec
            {
                Feature = "CentralMultiStarPhysics",
                Variant = "legacy-flight",
                Methods = new[]
                {
                    M("PlayerController::ApplyGravity()"),
                    M("PlayerMove_Sail::GameTick(System.Int64)"),
                    M("ArmorWreckage::UpdatePhysic()"),
                    M("UIGame::_OnUpdate()"),
                    M("GuideMissionStandardMode::CalculateCurve()"),
                    M("PlayerMove_Sail::SoftLimit(VectorLF3,System.Double,System.Double,System.Single,VectorLF3&,VectorLF3&)"),
                    M("StarData::get_physicsRadius()"),
                    M("StarData::get_viewRadius()"),
                    M("GameMain::get_localStar()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_gameTick()"),
                    M("GameMain::get_instance()"),
                },
                Shapes = new[]
                {
                    S("GameDesc", "*"),
                    S("PlayerController", "player", "gameData"),
                    S("Player", "uPosition", "uVelocity"),
                    S("PlayerAction", "player", "controller"),
                    S("PlayerMove_Sail", "uForce", "visual_uvel", "input_aff_1", "input_aff_2", "sailPoser"),
                    S("ArmorWreckage", "uVel", "nearStar"),
                    S("StarData", "galaxy", "id", "type", "radius", "mass", "uPosition")
                }
            },
            new FeatureSpec
            {
                Feature = "CentralMultiStarPhysics",
                Variant = "environment-damage",
                Methods = new[]
                {
                    M("PlayerController::ApplyGravity()"),
                    M("PlayerController::UpdateAstroEnvironmentDamage()"),
                    M("PlayerMove_Sail::GameTick(System.Int64)"),
                    M("ArmorWreckage::UpdatePhysic()"),
                    M("UIGame::_OnUpdate()"),
                    M("GuideMissionStandardMode::CalculateCurve()"),
                    M("PlayerMove_Sail::SoftLimit(VectorLF3,System.Double,System.Double,System.Single,VectorLF3&,VectorLF3&)"),
                    M("StarData::get_physicsRadius()"),
                    M("StarData::get_viewRadius()"),
                    M("GameMain::get_localStar()"),
                    M("GameMain::get_localPlanet()"),
                    M("GameMain::get_gameTick()"),
                    M("GameMain::get_instance()"),
                },
                Shapes = new[]
                {
                    S("GameDesc", "*"),
                    S("PlayerController", "player", "gameData"),
                    S("Player", "uPosition", "uVelocity"),
                    S("PlayerAction", "player", "controller"),
                    S("PlayerMove_Sail", "uForce", "visual_uvel", "input_aff_1", "input_aff_2", "sailPoser"),
                    S("ArmorWreckage", "uVel", "nearStar"),
                    S("StarData", "galaxy", "id", "type", "radius", "mass", "uPosition")
                }
            },
            new FeatureSpec
            {
                Feature = "NativeTerrainNoise",
                Methods = new[]
                {
                    M("PlanetAlgorithm1::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm2::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm3::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm4::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm5::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm6::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm7::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm8::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm9::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm10::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm11::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm12::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm13::GenerateTerrain(System.Double,System.Double)"),
                    M("PlanetAlgorithm14::GenerateTerrain(System.Double,System.Double)"),
                    M("SimplexNoise::Noise(System.Double,System.Double,System.Double)"),
                    M("SimplexNoise::Noise3DFBM(System.Double,System.Double,System.Double,System.Int32,System.Double,System.Double)"),
                    M("SimplexNoise::Noise3DFBMInitialAmp(System.Double,System.Double,System.Double,System.Int32,System.Double,System.Double,System.Double)"),
                    M("SimplexNoise::RidgedNoise(System.Double,System.Double,System.Double,System.Int32,System.Double,System.Double,System.Double)"),
                    M("SimplexNoise::fastfloor(System.Double)"),
                    M("SimplexNoise::dot(SimplexNoise+Grad,System.Double,System.Double,System.Double)"),
                    M("SimplexNoise::InitMember(System.Int32)"),
                    M("SimplexNoise::.cctor()"),
                    M("Maths::Levelize(System.Double,System.Double,System.Double)"),
                    M("Maths::Levelize2(System.Double,System.Double,System.Double)"),
                    M("Maths::Levelize3(System.Double,System.Double,System.Double)"),
                    M("Maths::Levelize4(System.Double,System.Double,System.Double)"),
                    M("PlanetAlgorithm3::Lerp(System.Double,System.Double,System.Double)"),
                    M("PlanetAlgorithm10::Max(System.Double,System.Double)"),
                    M("PlanetAlgorithm10::Remap(System.Double,System.Double,System.Double,System.Double,System.Double)"),
                    M("PlanetAlgorithm11::Remap(System.Double,System.Double,System.Double,System.Double,System.Double)"),
                    M("PlanetAlgorithm12::Remap(System.Double,System.Double,System.Double,System.Double,System.Double)"),
                    M("PlanetAlgorithm12::CurveEvaluate(System.Double)"),
                    M("PlanetAlgorithm13::Remap(System.Double,System.Double,System.Double,System.Double,System.Double)"),
                },
                Shapes = new[]
                {
                    S("SimplexNoise", "perm", "permMod12", "grad3", "F3", "G3", "p"),
                    S("PlanetRawData", "vertices", "heightData", "biomoData", "precision"),
                    S("PlanetData", "seed", "radius", "scale", "algoId", "data"),
                    S("PlanetAlgorithm4", "circles", "heights"),
                    S("PlanetAlgorithm10", "ellipses", "eccentricities", "heights"),
                }
            },
            new FeatureSpec
            {
                Feature = "NativeQueryHeight",
                Methods = new[]
                {
                    M("PlanetRawData::QueryHeight(UnityEngine.Vector3)"),
                    M("PlanetRawData::PositionHash(UnityEngine.Vector3,System.Int32)"),
                    M("PlanetRawData::trans(System.Single,System.Int32)"),
                    M("PlanetRawData::get_stride()"),
                    M("PlanetRawData::get_dataLength()"),
                },
                Shapes = new[]
                {
                    S("PlanetRawData", "precision", "heightData", "vertices", "indexMap",
                        "indexMapPrecision", "indexMapFaceStride", "indexMapCornerStride"),
                }
            }
        };

        private static MethodSpec M(string key) => new MethodSpec(key);
        private static ShapeSpec S(string type, params string[] fields) => new ShapeSpec(type, fields);

        private static int Main(string[] args)
        {
            if (args.Length != 4)
            {
                Console.Error.WriteLine("Usage: MethodProfileGenerator <buildTag> <assemblyPath> <managedDirectory> <outputJson>");
                return 2;
            }
            string build = args[0];
            string assemblyPath = Path.GetFullPath(args[1]);
            string managed = Path.GetFullPath(args[2]);
            string output = Path.GetFullPath(args[3]);
            AssemblyLoadContext.Default.Resolving += (_, name) =>
            {
                foreach (string folder in new[] { managed, Path.GetDirectoryName(assemblyPath) })
                {
                    if (string.IsNullOrEmpty(folder)) continue;
                    string candidate = Path.Combine(folder, name.Name + ".dll");
                    if (File.Exists(candidate)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
                }
                return null;
            };
            Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
            using var stream = File.OpenRead(assemblyPath);
            string sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            var methodsByKey = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
            foreach (Type type in SafeTypes(assembly))
            {
                foreach (MethodBase method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                    .Concat(type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)))
                {
                    string key;
                    try { key = MethodFingerprint.MethodKey(method); }
                    catch { continue; }
                    if (!methodsByKey.ContainsKey(key)) methodsByKey[key] = method;
                }
            }

            var root = new Dictionary<string, object>
            {
                ["build"] = build,
                ["assemblySha256"] = sha,
                ["mvid"] = assembly.ManifestModule.ModuleVersionId.ToString(),
                ["profileVersion"] = "titanworlds-compat-v1",
                ["features"] = BuildFeatures(methodsByKey, assembly)
            };
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            File.WriteAllText(output, JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true }) + "\n");
            Console.WriteLine("Wrote " + output + " sha256=" + sha);
            return 0;
        }

        private static IEnumerable<Type> SafeTypes(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
        }

        private static List<object> BuildFeatures(Dictionary<string, MethodBase> methods, Assembly assembly)
        {
            var features = new List<object>();
            int errors = 0;
            foreach (FeatureSpec spec in Features)
            {
                var methodEntries = new List<object>();
                foreach (MethodSpec item in spec.Methods)
                {
                    if (!methods.TryGetValue(item.Key, out MethodBase method))
                    {
                        methodEntries.Add(new Dictionary<string, object>
                        {
                            ["key"] = item.Key, ["digest"] = "", ["error"] = "method not found"
                        });
                        Console.Error.WriteLine("MISSING " + spec.Feature + "/" + spec.Variant + " method " + item.Key);
                        foreach (string candidate in CandidateKeys(methods.Keys, item.Key))
                            Console.Error.WriteLine("  candidate " + candidate);
                        errors++;
                        continue;
                    }
                    MethodFingerprint.Result result = MethodFingerprint.Compute(method);
                    if (!result.Valid)
                    {
                        methodEntries.Add(new Dictionary<string, object>
                        {
                            ["key"] = item.Key, ["digest"] = "", ["error"] = result.Error
                        });
                        Console.Error.WriteLine("ERROR " + spec.Feature + " method " + item.Key + ": " + result.Error);
                        errors++;
                        continue;
                    }
                    methodEntries.Add(new Dictionary<string, object>
                    {
                        ["key"] = item.Key, ["digest"] = result.Digest
                    });
                }
                var shapeEntries = new List<object>();
                foreach (ShapeSpec item in spec.Shapes)
                {
                    Type type = assembly.GetType(item.Type, throwOnError: false);
                    if (type == null)
                    {
                        Console.Error.WriteLine("MISSING " + spec.Feature + "/" + spec.Variant + " type " + item.Type);
                        errors++;
                        continue;
                    }
                    string[] fields = item.Fields;
                    if (fields.Length == 1 && fields[0] == "*")
                    {
                        fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                            .Select(f => f.Name).ToArray();
                    }
                    MethodFingerprint.ShapeResult shape = MethodFingerprint.ComputeFieldShape(type, fields);
                    if (!shape.Valid)
                    {
                        Console.Error.WriteLine("SHAPE ERROR " + spec.Feature + " " + shape.Key + ": " + shape.Error);
                        shapeEntries.Add(new Dictionary<string, object>
                        {
                            ["typeKey"] = shape.Key, ["fields"] = fields, ["digest"] = "", ["error"] = shape.Error
                        });
                        errors++;
                        continue;
                    }
                    shapeEntries.Add(new Dictionary<string, object>
                    {
                        ["typeKey"] = shape.Key,
                        ["typeName"] = item.Type,
                        ["fields"] = fields,
                        ["digest"] = shape.Digest
                    });
                }
                features.Add(new Dictionary<string, object>
                {
                    ["feature"] = spec.Feature,
                    ["variant"] = spec.Variant,
                    ["methods"] = methodEntries,
                    ["shapes"] = shapeEntries
                });
            }
            Console.WriteLine("Profile dependency errors: " + errors);
            return features;
        }

        private static IEnumerable<string> CandidateKeys(IEnumerable<string> keys, string missing)
        {
            int split = missing.IndexOf("::", StringComparison.Ordinal);
            string owner = split < 0 ? "" : missing.Substring(0, split);
            int paren = missing.IndexOf('(', split < 0 ? 0 : split);
            string name = split < 0 ? missing : missing.Substring(split + 2, (paren < 0 ? missing.Length : paren) - split - 2);
            return keys.Where(k =>
            {
                int s = k.IndexOf("::", StringComparison.Ordinal);
                if (s < 0 || k.Substring(0, s) != owner) return false;
                int p = k.IndexOf('(', s + 2);
                string n = k.Substring(s + 2, (p < 0 ? k.Length : p) - s - 2);
                return n == name || n.EndsWith("." + name, StringComparison.Ordinal);
            }).Take(8);
        }
    }
}
