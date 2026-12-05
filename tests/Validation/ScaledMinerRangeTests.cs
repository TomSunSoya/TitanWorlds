using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class ScaledMinerRangeTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("scaled miners retain fixed-metre footprints and their aimed orientation",
                P5DysonUiTests.WithReferences(MinerFootprints));
            run("scaled miner completion validates only pending IDs and retains the native large-miner header",
                P5DysonUiTests.WithReferences(PendingBindings));
            run("scaled mineral candidates use the owning factory's native collider chunks and physical centre",
                P5DysonUiTests.WithReferences(OwnerColliderQuery));
            run("click, blueprint, outline and completion bind the exact native mining CIL sites",
                P5DysonUiTests.WithReferences(VerifiedSites));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OwnerColliderQuery()
        {
            PlanetFactory factory = Factory(1000f), staleFactory = Factory(800f);
            NearColliderLogic owner = AssignPhysics(factory), stale = AssignPhysics(staleFactory);
            var pose = new Pose(new Vector3(0f, 1000f, 0f), Quaternion.identity);
            var ordinary = new PrefabDesc { veinMiner = true };
            factory.veinPool = new VeinData[5];
            factory.veinCursor = 5;
            Add(1, EVeinType.Iron, 1001, Point(1000f, 0f, -6f));
            Add(2, EVeinType.Copper, 1002, Point(1000f, 1f, -8f));
            Add(3, EVeinType.Iron, 1001, Point(1000f, 0f, -4f).normalized * 950f);
            int[] stock = new int[8];
            Check(owner.GetVeinsInAreaNonAlloc(pose.position + pose.forward * -1.2f, 12f, ref stock) == 2,
                "the shipped discovery method admits the two visible collider IDs");
            staleFactory.planet.physics.AddColliderData(new ColliderData { idType = ((int)EObjectType.Vein << 26) | 4,
                pos = new Vector3(0f, 800f, -1.2f) });

            var query = typeof(ScaledMinerRangePatches).GetMethod("QueryCandidateVeins", BindingFlags.NonPublic | BindingFlags.Static);
            var parameters = new object[] { stale, new Vector3(0f, 800f, -1.2f), 12f, new int[8], pose,
                new BuildPreview { desc = ordinary, filterId = 1001 }, factory };
            int count = (int)query.Invoke(null, parameters);
            Check(count == 1 && ((int[])parameters[3])[0] == 1,
                "stale cursor plane and collider source cannot leak another planet, a buried node or the wrong product into placement");

            void Add(int id, EVeinType type, int product, Vector3 point)
            {
                factory.veinPool[id] = new VeinData { id = id, type = type, productId = product, pos = point };
                factory.planet.physics.AddColliderData(new ColliderData { idType = ((int)EObjectType.Vein << 26) | id,
                    pos = point });
            }
        }

        private static NearColliderLogic AssignPhysics(PlanetFactory factory)
        {
            var physics = new PlanetPhysics(factory.planet)
            {
                colChunks = Enumerable.Range(0, 600).Select(_ => new ColliderContainer()).ToArray()
            };
            factory.planet.physics = physics;
            physics.nearColliderLogic = new NearColliderLogic();
            physics.nearColliderLogic.Init(factory.planet);
            return physics.nearColliderLogic;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void MinerFootprints()
        {
            const float radius = 1000f;
            var pose = new Pose(new Vector3(0f, radius, 0f), Quaternion.identity);
            var ordinary = new PrefabDesc { veinMiner = true };
            var large = new PrefabDesc { veinMiner = true, isVeinCollector = true };
            Vector3 tooFarBehind = Point(radius, 0f, -11f);
            Vector3 largeCenter = Point(radius, 0f, -10f);
            Check(MinerComponent.IsTargetVeinInRange(tooFarBehind, pose, ordinary) &&
                !ScaledMinerRangePatches.FitsProjectedVein(tooFarBehind, pose, radius, false),
                "R200 stock projection false positive eleven metres behind a 5× regular miner");
            Check(!MinerComponent.IsTargetVeinInRange(largeCenter, pose, large) &&
                ScaledMinerRangePatches.FitsProjectedVein(largeCenter, pose, radius, true),
                "R200 stock projection misses the centre ten metres behind a 5× large miner");

            Check(ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 0f, -8.94f), pose, radius, false) &&
                !ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 0f, -8.96f), pose, radius, false) &&
                !ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 6f, -2f), pose, radius, false),
                "regular radius, rear wedge and adjacent side keep their native limits");
            Check(ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 6.24f, -10f), pose, radius, true) &&
                !ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 6.26f, -10f), pose, radius, true) &&
                ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 0f, -17.74f), pose, radius, true) &&
                !ScaledMinerRangePatches.FitsProjectedVein(Point(radius, 0f, -17.76f), pose, radius, true),
                "large width and fore-aft dimensions are physical units");

            var rotated = new Pose(pose.position, new Quaternion(0f, 0.70710677f, 0f, 0.70710677f));
            Check(ScaledMinerRangePatches.FitsProjectedVein(Point(radius, -10f, 0f), rotated, radius, true) &&
                !ScaledMinerRangePatches.FitsProjectedVein(largeCenter, rotated, radius, true),
                "rotating the collector rotates its eccentric physical footprint");
            foreach (float rockRadius in new[] { 100f, 200f, 500f, 1000f })
            {
                var spot = new Pose(new Vector3(0f, rockRadius, 0f), Quaternion.identity);
                foreach (float rear in new[] { -3f, -7f, -9.2f, -13f })
                {
                    Vector3 vein = Point(rockRadius, 0f, rear);
                    bool ordinaryMatch = ScaledMinerRangePatches.FitsProjectedVein(vein, spot, rockRadius, false);
                    bool largeMatch = ScaledMinerRangePatches.FitsProjectedVein(vein, spot, rockRadius, true);
                    Check(ordinaryMatch == (rear >= -7f) && largeMatch, "fixed-metre reach on R" + rockRadius);
                    if (rockRadius != 200f) continue;
                    Check(ordinaryMatch == MinerComponent.IsTargetVeinInRange(vein, spot, ordinary) &&
                        largeMatch == MinerComponent.IsTargetVeinInRange(vein, spot, large), "1× stock equivalence");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PendingBindings()
        {
            PlanetFactory owner = Factory(1000f);
            owner.veinPool = new VeinData[7];
            owner.veinCursor = 7;
            owner.veinPool[1] = new VeinData { id = 1, type = EVeinType.Iron, pos = Point(1000f, 0f, -6f), productId = 1001, amount = 80 };
            owner.veinPool[2] = new VeinData { id = 2, type = EVeinType.Iron, pos = Point(1000f, 0f, -11f), productId = 1001, amount = 85 };
            owner.veinPool[3] = new VeinData { id = 3, type = EVeinType.Copper, pos = Point(1000f, 2f, -5f), productId = 1002, amount = 90 };
            owner.veinPool[5] = new VeinData { id = 5, type = EVeinType.Oil, pos = Point(1000f, 0f, -6f), productId = 1007, amount = 95 };
            owner.veinPool[6] = new VeinData { id = 6, type = EVeinType.Iron, pos = Point(1000f, 0f, -7f), productId = 1001, amount = 105 };

            var ordinary = new PrefabDesc { veinMiner = true };
            var pending = new PrebuildData { parameters = new[] { 1, 2, 4, 3, 5, 9 }, paramCount = 6,
                pos = new Vector3(0f, 1002f, 0f), rot = Quaternion.identity };
            int count = pending.paramCount;
            Check(ScaledMinerRangePatches.ValidatePendingBinding(owner, ref pending, ordinary, ref count) && count == 2 &&
                pending.paramCount == 2 && pending.parameters.SequenceEqual(new[] { 1, 3, 0, 0, 0, 0 }),
                "unfiltered pending IDs are range-checked without rediscovering neighbouring ore");

            var large = new PrefabDesc { veinMiner = true, isVeinCollector = true };
            pending.parameters = Enumerable.Repeat(771, 2048).Concat(new[] { 3, 2, 5, 4, 1 }).ToArray();
            pending.paramCount = pending.parameters.Length;
            pending.filterId = 1001;
            count = pending.paramCount - 2048;
            Check(ScaledMinerRangePatches.ValidatePendingBinding(owner, ref pending, large, ref count) && count == 2 &&
                pending.paramCount == 2050 && pending.parameters.Take(2048).All(value => value == 771) &&
                pending.parameters.Skip(2048).SequenceEqual(new[] { 2, 1, 0, 0, 0 }),
                "selected product filters the saved IDs without changing the station header or source order");

            Check(owner.veinPool[1].amount == 80 && owner.veinPool[2].amount == 85 && owner.veinPool[3].amount == 90 &&
                owner.veinPool[5].amount == 95 && owner.veinPool[6].amount == 105, "no ore amount changed during validation");
            var oil = new PrefabDesc { oilMiner = true };
            Check(!ScaledMinerRangePatches.ValidatePendingBinding(owner, ref pending, oil, ref count) &&
                !ScaledMinerRangePatches.ValidatePendingBinding(Factory(200f), ref pending, ordinary, ref count),
                "oil and stock radius continue through their original path");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VerifiedSites()
        {
            var targets = new[]
            {
                (typeof(BuildTool_Click), nameof(BuildTool_Click.CheckBuildConditions), "AdaptClick",
                    new[] { "QueryCandidateVeins", "PlacementRange", "QueryCandidateVeins", "PlacementRange" }),
                (typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CheckBuildConditions), "AdaptBlueprint",
                    new[] { "QueryCandidateVeins", "BlueprintDelta", "QueryCandidateVeins", "BlueprintDelta" }),
                (typeof(PlayerControlGizmo), nameof(PlayerControlGizmo.OnOutlineDraw), "AdaptOutline", new[] { "OutlineRange" }),
                (typeof(PlanetFactory), nameof(PlanetFactory.CreateEntityLogicComponents), "AdaptCompletion", new[] { "ValidatePendingBinding" })
            };
            foreach (var (type, name, transform, helpers) in targets)
            {
                MethodInfo target = type.GetMethod(name);
                MethodInfo transpiler = typeof(ScaledMinerRangePatches).GetMethod(transform, BindingFlags.NonPublic | BindingFlags.Static);
                IList original = P5DysonUiTests.OriginalInstructions(target);
                var result = ((IEnumerable)transpiler.Invoke(null, new object[] { original, target })).Cast<object>().ToArray();
                FieldInfo operand = result[0].GetType().GetField("operand");
                MethodInfo[] calls = result.Select(instruction => operand.GetValue(instruction)).OfType<MethodInfo>().ToArray();
                Check(calls.Where(method => method.DeclaringType == typeof(ScaledMinerRangePatches))
                    .Select(method => method.Name).SequenceEqual(helpers), name + " native sites match their verified owner locals");
                if (type == typeof(BuildTool_Click) || type == typeof(BuildTool_BlueprintPaste))
                    Check(calls.Count(method => method.DeclaringType == typeof(NearColliderLogic) &&
                        method.Name == nameof(NearColliderLogic.GetVeinsInAreaNonAlloc)) == 1, "oil remains a native unmodified query");
            }
        }

        private static Vector3 Point(float radius, float east, float north) =>
            new Vector3(east, radius, north).normalized * (radius + 0.6f);

        private static PlanetFactory Factory(float radius)
        {
            var owner = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(owner,
                new PlanetData { type = EPlanetType.Desert, radius = radius, scale = 1f });
            return owner;
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
    }
}
