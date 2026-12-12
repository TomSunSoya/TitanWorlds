using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;

namespace TitanWorlds.ValidationTests
{
    internal static class SurfaceFeedbackTests
    {
        internal static void Register(Action<string, Action> run)
        {
            FoundationReformTests.Register(run);
            run("world-space construction plane matches scaled foundation while preserving the native belt layer interval",
                P5DysonUiTests.WithReferences(ConstructionPlaneHeights));
            run("manual snap, copy, paste, grid rendering and collision thresholds use the same construction plane",
                P5DysonUiTests.WithReferences(ConstructionPlaneSites));
            run("new multiplier worlds freeze gen-5 surface rules without editing the setup profile", NewSurfaceContract);
            run("gen-4 and gen-5 surface policies remain distinct through contract serialization", SurfaceRoundTrip);
            run("starmap roster resolves all four registered hosts and excludes other galaxies",
                P5DysonUiTests.WithReferences(RegisteredRoster));
            run("whole-planet exposed veins use the scaled terrain plane; partial and buried legacy nodes keep their height",
                P5DysonUiTests.WithReferences(PavedVeinBoundaries));
            run("attachment placement and inserter depth use the building datum in the verified game methods",
                P5DysonUiTests.WithReferences(AttachmentPlaneSites));
            run("legacy belt attachments move only the corresponding inserter endpoints, power and sign anchors",
                P5DysonUiTests.WithReferences(LegacyAttachmentPositions));
            run("copied legacy machines and connected sorter sockets use the destination ground plane",
                P5DysonUiTests.WithReferences(LegacyBlueprintHeightTests.CopyMixedFactory));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ConstructionPlaneHeights()
        {
            var rocky = new PlanetData { radius = 200, type = EPlanetType.Desert };
            var previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                for (int step = 2; step <= 10; step++)
                {
                    rocky.scale = step * 0.5f;
                    float ground = (rocky.radius + 0.2f) * rocky.scale;
                    float radius = BuildSurfacePlane.Radius(rocky);
                    Check(Math.Abs(radius - ground) < 0.0001f, "zero layer differs from actual paved surface");
                    for (int layer = 0; layer <= 5; layer++)
                    {
                        float placed = layer * 1.3333333f + 0.2f + BuildSurfacePlane.LayerOrigin(rocky);
                        float copied = (placed - BuildSurfacePlane.LayerOrigin(rocky) - 0.2f) / 1.3333333f;
                        Check(Math.Abs(placed - ground - layer * 1.3333333f) < 0.0001f &&
                            Math.Abs(copied - layer) < 0.0001f, "belt storey no longer round trips");
                    }
                }
                rocky.type = EPlanetType.Gas;
                Check(BuildSurfacePlane.Offset(rocky) == 0f, "collector planet received a construction datum shift");
                rocky.type = EPlanetType.Desert;
                P2Runtime.CurrentContract = null;
                Check(BuildSurfacePlane.Offset(rocky) == 0f, "ordinary world state received the expanded datum");
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ConstructionPlaneSites()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            foreach (var (owner, name, expected) in new[]
            {
                (typeof(PlanetAuxData), "Snap", 4), (typeof(PlanetAuxData), "SnapLineNonAlloc", 2),
                (typeof(BuildTool_Path), "DeterminePreviews", 2), (typeof(BuildTool_Path), "CheckBuildConditions", 7),
                (typeof(BlueprintUtils), "GenerateBlueprintData", 2), (typeof(BlueprintUtils), "RefreshBuildPreview", 2),
                (typeof(BuildTool_BlueprintCopy), "UpdateRaycast", 2), (typeof(BuildTool_BlueprintPaste), "CheckBuildConditions", 6),
                (typeof(BuildTool_Click), "UpdateRaycast", 1), (typeof(BuildTool_Click), "CheckBuildConditions", 4),
                (typeof(UIBuildingGrid), "Update", 1)
            })
            {
                MethodInfo[] originals = owner.GetMethods(flags | BindingFlags.DeclaredOnly).Where(m => m.Name == name).ToArray();
                Check(originals.Length == (name == "Snap" ? 2 : 1), "unexpected original overload count: " + name);
                MethodInfo patch = typeof(BuildSurfacePlane).GetMethod(owner == typeof(PlanetAuxData) ? "AlignSnap" : "AlignPlacement", flags);
                foreach (MethodInfo original in originals)
                {
                    IList code = P5DysonUiTests.OriginalInstructions(original);
                    IList patched = (IList)patch.Invoke(null, new object[] { code, original });
                    FieldInfo operand = patched[0].GetType().GetField("operand");
                    Check(patched.Cast<object>().Count(i => operand.GetValue(i) is MethodInfo m && m.DeclaringType == typeof(BuildSurfacePlane)) == expected,
                        owner.Name + "." + name + " changed an unexpected number of world-space operands.");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AttachmentPlaneSites()
        {
            foreach (var (tool, original, transform, target, count) in new[]
            {
                (typeof(BuildTool_Addon), "UpdateRaycast", "AlignAttachmentRaycast", "LayerOrigin", 1),
                (typeof(BuildTool_Addon), "CheckBuildConditions", "AlignAttachmentLimits", "LayerOrigin", 3),
                (typeof(BuildTool_Inserter), "CheckBuildConditions", "AlignInserterBurialLimit", "LayerOrigin", 1),
                (typeof(BuildTool_BlueprintPaste), "CheckBuildConditions", "AlignInserterBurialLimit", "LayerOrigin", 1),
                (typeof(PlanetFactory), "KillEntityFinally", "AlignWreckGroundLimit", "LayerOrigin", 1),
                (typeof(CargoTraffic), "AlterBeltRenderer", "AlignBeltCollider", "BuiltColliderHalfFactor", 3),
                (typeof(PlanetFactory), "PostRefreshPrebuildDisplay", "AlignPrebuildCollider", "PrebuildColliderFactor", 1)
            })
            {
                IList before = P5DysonUiTests.OriginalInstructions(tool.GetMethod(original));
                var patch = typeof(BuildSurfaceAttachmentPatches).GetMethod(transform, BindingFlags.Static | BindingFlags.NonPublic);
                IList after = (IList)patch.Invoke(null, new object[] { before });
                var operand = after[0].GetType().GetField("operand");
                Check(after.Cast<object>().Count(site => operand.GetValue(site) is MethodInfo method &&
                    method.Name == target) == count,
                    tool.Name + "." + original + " did not use the expected building references");
            }
            var previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                var planet = new PlanetData { radius = 200f, scale = 5f, type = EPlanetType.Desert };
                float clearance = 1000f * (BuildSurfaceAttachmentPatches.ColliderFactor(planet) - 1f);
                Check(Math.Abs(clearance - 0.064f) < 0.0001f, "5x belt picking clearance changed");
                planet.scale = 1f;
                Check(BuildSurfaceAttachmentPatches.ColliderFactor(planet) == 1.00032f,
                    "1x belt picking factor changed");
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LegacyAttachmentPositions()
        {
            var oldDescriptors = PlanetFactory.PrefabDescByModelIndex;
            var arm = (PrefabDesc)RuntimeHelpers.GetUninitializedObject(typeof(PrefabDesc));
            arm.isInserter = true;
            var monitor = (PrefabDesc)RuntimeHelpers.GetUninitializedObject(typeof(PrefabDesc));
            monitor.addonType = EAddonType.Belt;
            var origin = new UnityEngine.Vector3(0f, 1000.2f, 0f);
            var endpoint = new UnityEngine.Vector3(0f, 1002f, 0f);
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            factory.entityPool = new EntityData[8];
            factory.entitySignPool = new SignData[8];
            factory.entityConnPool = new int[8 * 16];
            factory.entityCursor = 5;
            factory.factorySystem = (FactorySystem)RuntimeHelpers.GetUninitializedObject(typeof(FactorySystem));
            factory.factorySystem.inserterPool = new InserterComponent[3];
            factory.factorySystem.inserterPosePool = new InserterPose[3];
            factory.powerSystem = (PowerSystem)RuntimeHelpers.GetUninitializedObject(typeof(PowerSystem));
            factory.powerSystem.consumerPool = new PowerConsumerComponent[3];
            factory.prebuildCursor = 3;
            factory.prebuildPool = new PrebuildData[8];
            factory.prebuildConnPool = new int[8 * 16];
            try
            {
                PlanetFactory.PrefabDescByModelIndex = new[] { null, arm, monitor };
                factory.entityPool[1] = new EntityData { id = 1, beltId = 1 };
                factory.entityPool[2] = new EntityData { id = 2, inserterId = 1, pos = origin, modelIndex = 1 };
                factory.entityPool[3] = new EntityData { id = 3, monitorId = 1, pos = origin, modelIndex = 2, powerConId = 1 };
                factory.entityPool[4] = new EntityData { id = 4, inserterId = 2, pos = origin, modelIndex = 1 };
                factory.factorySystem.inserterPool[1].pickTarget = 1;
                factory.factorySystem.inserterPool[2].insertTarget = 1;
                factory.factorySystem.inserterPosePool[1].pos2 = endpoint;
                factory.factorySystem.inserterPosePool[2].pos2 = endpoint;
                factory.entitySignPool[3].y = 1001.2f;
                factory.powerSystem.consumerPool[1].plugPos = origin;
                factory.prebuildPool[1] = new PrebuildData { id = 1, pos = origin, pos2 = endpoint, modelIndex = 1 };
                factory.prebuildPool[2] = new PrebuildData { id = 2, pos = origin, pos2 = origin, modelIndex = 2 };
                factory.WriteObjectConn(-1, 0, true, 1, 4);
                var rehashed = new System.Collections.Generic.HashSet<int>();
                LegacyBeltAttachments.Restore(factory, 0.8f, new System.Collections.Generic.HashSet<int> { 1 },
                    id => rehashed.Add(id));
                Check(factory.entityPool[2].pos.y == 1001f && factory.factorySystem.inserterPosePool[1].pos2 == endpoint
                    && factory.entityPool[4].pos == origin && factory.factorySystem.inserterPosePool[2].pos2.y == 1002.8f,
                    "mixed belt/ordinary machine endpoints were shifted together");
                Check(factory.entityPool[3].alt == 1001f && factory.entitySignPool[3].y == 1002f &&
                    factory.powerSystem.consumerPool[1].plugAlt == 1001f, "monitor anchors fell behind its belt");
                Check(factory.prebuildPool[1].pos == origin && factory.prebuildPool[1].pos2.y == 1002.8f &&
                    factory.prebuildPool[2].pos.y == 1001f && factory.prebuildPool[2].pos2.y == 1001f,
                    "pending inserter or monitor cannot finish at the corrected height");
                Check(rehashed.SetEquals(new[] { 2, 3, -2 }), "shifted object hash updates differ from their origins");
            }
            finally { PlanetFactory.PrefabDescByModelIndex = oldDescriptors; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PavedVeinBoundaries()
        {
            var rocky = new PlanetData { radius = 200, scale = 5, type = EPlanetType.Desert };
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, rocky);
            var node = new VeinData { id = 1, amount = 123, type = EVeinType.Copper };
            factory.veinCursor = 2;
            factory.veinPool = new VeinData[] { default, node };
            var radius = typeof(PavedVeinPatches).GetMethod("ExposedRadius", BindingFlags.NonPublic | BindingFlags.Static);
            var restore = typeof(PavedVeinPatches).GetMethod("RestoreLegacyWholePlanetVeins", BindingFlags.NonPublic | BindingFlags.Static);
            var previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                foreach (float scale in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 3.5f, 4f, 4.5f, 5f })
                {
                    rocky.scale = scale;
                    float target = (float)radius.Invoke(null, new object[] { rocky });
                    Check(Math.Abs(200.2f * scale - target - 0.13f) < 0.0002f, "incorrect whole-planet vein height");
                }
                foreach (var control in new[] { (5f, 1000.07f, (byte)0x32), (5f, 950f, (byte)0x33),
                    (5f, 1000.87f, (byte)0x33), (5f, 1000.21f, (byte)0x33), (1f, 200.07f, (byte)0x33) })
                {
                    rocky.scale = control.Item1;
                    rocky.modData = new byte[] { 0x33, control.Item3 };
                    factory.veinPool[1].pos = new UnityEngine.Vector3(0, control.Item2, 0);
                    restore.Invoke(null, new object[] { factory });
                    Check(factory.veinPool[1].pos.y == control.Item2 && factory.veinPool[1].amount == 123,
                        "unrelated or already repaired imported node was modified");
                }
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        private static void NewSurfaceContract()
        {
            P2Profile old = P2Profile.CreateNewGeneration();
            old.TerrestrialSizeSteps = 10;
            MasterDesign draft = MasterDesign.CreateNewTemplate(4);
            draft.Stars[0].Layout.TerrestrialSizeSteps = 7;
            P2Contract prepared = P2Runtime.PrepareNewSurfaceContract(old, draft);
            Check(prepared.UsesSizeMultipliers && prepared.UsesRefinedSurface &&
                prepared.Profile.TerrestrialSizeSteps == 10 &&
                prepared.Master.Stars[0].Layout.TerrestrialSizeSteps == 7, "new surface policy preserves size choices");
            foreach (MasterStar host in prepared.Master.Stars)
                Check(host.Layout.GeneratorVersionStamp == P2Profile.SurfaceGeneratorVersion, "per-host surface rule");
            Check(old.GeneratorVersionStamp == P2Profile.GeneratorVersion &&
                draft.Stars[0].Layout.GeneratorVersionStamp == P2Profile.GeneratorVersion, "editable presets remain intact");
        }

        private static void SurfaceRoundTrip()
        {
            P2Profile prior = P2Profile.CreateNewGeneration();
            P2Profile latest = P2Runtime.PrepareNewSurfaceContract(prior, null).Profile;
            P2Contract oldSave = SizeMultiplierTests.CreateContract(prior, true, true);
            P2Contract newSave = SizeMultiplierTests.CreateContract(latest, true, true);
            P2Contract oldLoaded = P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(oldSave));
            P2Contract newLoaded = P2ContractJson.FromJson(P2ContractJson.FromRoundTrip(newSave));
            Check(oldLoaded.UsesSizeMultipliers && !oldLoaded.UsesRefinedSurface, "previous saves keep their old lattice");
            Check(newLoaded.UsesRefinedSurface && newLoaded.LayoutFor(1).GeneratorVersionStamp == P2Profile.SurfaceGeneratorVersion,
                "the refined lattice and ore revision stays frozen for reloading");
            Check(oldLoaded.ContractSha256 != newLoaded.ContractSha256, "surface revisions have distinct contracts");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RegisteredRoster()
        {
            var galaxy = new GalaxyData { starCount = 5, stars = new StarData[5] };
            for (int i = 0; i < galaxy.starCount; i++)
                galaxy.stars[i] = new StarData { galaxy = galaxy, index = i, id = i + 1 };
            var contract = new P2Contract
            {
                Master = MasterDesign.CreateNewTemplate(4), Input = new GenerationInput { Seed = 12535397 }
            };
            MasterGalaxyAdapter.Attach(galaxy, new MasterGalaxyAdapter.MovingGroup(contract, default));
            try
            {
                for (int i = 0; i < 4; i++)
                    Check(MasterStarmapRoster.TryGetRoster(galaxy.stars[i], galaxy, out int members) && members == 4,
                        "every physical host can open the four-member roster");
                Check(!MasterStarmapRoster.TryGetRoster(galaxy.stars[4], galaxy, out _) &&
                    !MasterStarmapRoster.TryGetRoster(galaxy.stars[0], new GalaxyData(), out _) &&
                    !MasterStarmapRoster.TryGetRoster(new StarData { galaxy = galaxy, index = 0, id = 1 }, galaxy, out _),
                    "fixed, foreign and detached records cannot expose the roster");
            }
            finally { MasterGalaxyAdapter.Detach(galaxy); }
            Check(!MasterStarmapRoster.TryGetRoster(galaxy.stars[0], galaxy, out _), "free/detach hides the roster");
        }

        private static void Check(bool result, string reason)
        {
            if (!result) throw new InvalidOperationException(reason);
        }
    }
}
