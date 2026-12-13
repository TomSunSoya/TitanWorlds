using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class FoundationReformTests
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;
        private delegate void QuoteBrush(PlanetFactory factory, Vector3[] points, Vector3 center, float radius, int count,
            ref int cost, ref int returned, float fade0, float fade1);
        private delegate void TryBlueprint(BuildTool_BlueprintPaste tool, float lng, float lat, ref int cost, ref int returned,
            Dictionary<int, int> levels, out bool depression, float radiusCoef);
        private delegate void QuoteBlueprint(BuildTool_BlueprintPaste tool, float lng, float lat, ref int cost, ref int returned,
            float radiusCoef);

        internal static void Register(Action<string, Action> run)
        {
            run("both straight foundation strokes use the exact world plane across legacy and current layouts",
                P5DysonUiTests.WithReferences(StrokeSites));
            run("large foundation brush corners respect active bases and removable pits on both Shift axes",
                P5DysonUiTests.WithReferences(BrushCorners));
            run("native local reform quotes fully level size 1, 5 and 10 strokes on every supported mesh",
                P5DysonUiTests.WithReferences(LocalBrush));
            run("fresh embedded blueprint quote, depression and commit stencils match vanilla across scales and octant seams",
                P5DysonUiTests.WithReferences(BlueprintMesh));
            run("blueprint terrain support cannot bury, expose or clear objects outside the committed tiles",
                P5DysonUiTests.WithReferences(BlueprintObjects));
            run("native blueprint retention uses the original vegetation flag without changing vein lookup",
                P5DysonUiTests.WithReferences(BlueprintRetention));
        }

        private static void StrokeSites()
        {
            var raw = typeof(PlanetData).GetField(nameof(PlanetData.radius));
            var method = typeof(BuildTool_Reform).GetMethod("ProcessLineDrawingInterpolation", All);
            var hook = typeof(FoundationSurfacePatches).GetMethod("UseStrokeSurface", All);
            foreach (var other in typeof(BuildTool_Reform).GetMethods(All).Where(m => m.GetMethodBody() != null))
            {
                IList instructions = P5DysonUiTests.OriginalInstructions(other);
                Check(instructions.Cast<object>().Count(i => Equals(Operand(i), raw)) == (other == method ? 2 : 0),
                    "unexpected radius read in " + other);
            }
            IList code = CompatInstructionStream.Read(method);
            IList after = (IList)hook.Invoke(null, new object[] { code });
            CompatInstructionStream.VerifyTargets(after);
            Check(after.Cast<object>().Count(i => Equals(Operand(i), typeof(BuildSurfacePlane).GetMethod("Radius", All))) == 2,
                "stroke substitutions");
            foreach (int expected in new[] { 1, 3 })
            {
                code = CompatInstructionStream.Read(method);
                int site = Enumerable.Range(0, code.Count).First(i => Equals(Operand(code[i]), raw));
                if (expected == 1) code.RemoveAt(site);
                else
                {
                    object[] extra = code.Cast<object>().Skip(site - 1).Take(4).ToArray();
                    foreach (object instruction in extra) code.Add(Activator.CreateInstance(instruction.GetType(), instruction));
                }
                try { hook.Invoke(null, new object[] { code }); }
                catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { continue; }
                throw new InvalidOperationException("Accepted " + expected + " stroke sites");
            }
            var previous = P2Runtime.CurrentContract;
            try
            {
                var planet = new PlanetData { radius = 200f, scale = 1f, type = EPlanetType.Ocean };
                P2Runtime.CurrentContract = null;
                Check(BuildSurfacePlane.Radius(planet) == 200.2f, "vanilla stroke");
                foreach (string version in new[] { P2Profile.NaturalGeneratorVersion, P2Profile.RandomSizeGeneratorVersion,
                    P2Profile.OrderedSizeGeneratorVersion, P2Profile.BirthSizeAstrophysicalGeneratorVersion })
                {
                    P2Runtime.CurrentContract = new P2Contract { GeneratorVersion = version };
                    for (int step = 2; step <= 10; step++)
                    {
                        planet.scale = step * 0.5f;
                        Check(BuildSurfacePlane.Radius(planet) == (planet.radius + 0.2f) * planet.scale, version + " " + step);
                    }
                }
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        private static PlanetData Terrain()
        {
            var data = new PlanetRawData(200);
            CompatInstructionStream.Compile<Action<PlanetRawData>>(typeof(PlanetRawData).GetMethod(nameof(PlanetRawData.CalcVerts)),
                substitute: BirthPointTests.BindUnityCall)(data);
            data.InitModData(null);
            Array.Fill(data.heightData, (ushort)19945);
            return new PlanetData { data = data, radius = 200f, scale = 1f, precision = data.precision, type = EPlanetType.Ocean };
        }

        private static void BrushCorners()
        {
            // Verify the longitude bound used by the candidate search against
            // every row of each supported grid, including polar transitions.
            foreach (int segment in new[] { 200, 300, 400, 500 })
                for (int row = 0; row < segment / 4; row++)
                    Check(segment * Mathf.Cos(2f * Mathf.PI * row / segment) <=
                        2f * PlanetGrid.DetermineLongitudeSegmentCount(row, segment), "longitude bound");

            var original = typeof(BuildTool_Reform).GetMethod("PrepareFlattenPoints", All);
            var hook = typeof(FoundationSurfacePatches).GetMethod("IncludeBrushCorners", All);
            var quote = CompileBrushQuote();
            var prepare = CompatInstructionStream.Compile<Action<BuildTool_Reform, Vector3>>(original,
                (code, _, _) => (IList)hook.Invoke(null, new object[] { code }),
                m => m.DeclaringType == typeof(PlanetFactory) && m.Name == nameof(PlanetFactory.ComputeFlattenTerrainReform)
                    ? quote.Method : null);
            var previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                var planet = Terrain();
                var factory = new PlanetFactory();
                typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, planet);
                var tool = new BuildTool_Reform { planet = planet, factory = factory, brushSize = 10 };
                Check(FoundationSurfacePatches.BaseSearchDistanceSquared(tool, Vector3.up * 230f) == 506.25f, "vanilla");
                planet.scale = 5f;
                RockyBuildGridPatches.Register(planet);
                int grid = (int)RockyBuildGridPatches.SegmentRadius(planet);
                // Mirror the aux radius substitution without installing global Harmony detours.
                planet.aux = new PlanetAuxData(new PlanetData { radius = planet.realRadius, scale = 1 });
                planet.aux.mainGrid.segment = grid;
                factory.platformSystem = Platform(factory, grid);
                var game = (GameData)RuntimeHelpers.GetUninitializedObject(typeof(GameData));
                game.gameDesc = new GameDesc { isPeaceMode = false };
                typeof(BuildTool).GetProperty(nameof(BuildTool.gameData)).SetValue(tool, game);
                var system = (EnemyDFGroundSystem)RuntimeHelpers.GetUninitializedObject(typeof(EnemyDFGroundSystem));
                factory.enemySystem = system;
                system.factory = factory;
                system.bases = new ObjectPool<DFGBaseComponent>();
                system.bases.Reset();
                system.builders = new DataPool<EnemyBuilderComponent>();
                system.builders.Reset();
                system.builders.buffer[1].sp = 1;
                system.bases.buffer[1] = new DFGBaseComponent { id = 1, enemyId = 1, builderId = 1,
                    forms = new[] { new EnemyFormation(), new EnemyFormation(), new EnemyFormation() } };
                factory.enemyPool = new EnemyData[2];
                factory.powerSystem = (PowerSystem)RuntimeHelpers.GetUninitializedObject(typeof(PowerSystem));
                factory.ruinPool = new RuinData[2];
                float step = 2f * Mathf.PI / (grid * 5);
                // Equator and 72 degrees latitude, where longitude contracts to
                // 160 segments. The elevated cursor also exercises the height gap.
                foreach (int row in new[] { 0, 500 })
                foreach (int mode in new[] { 2, 3 })
                {
                    int longitude = PlanetGrid.DetermineLongitudeSegmentCount(row / 5, grid);
                    float lngStep = 2f * Mathf.PI / (longitude * 5);
                    Vector3 corner = Direction(7 * lngStep, (row + 7) * step) * planet.realRadius;
                    Vector3 cursor = Direction(0, row * step) * (row == 0 ? BuildSurfacePlane.Radius(planet) : 1012f);
                    typeof(BuildTool_Reform).GetField("startLineDrawPos", All).SetValue(tool, cursor);
                    typeof(BuildTool_Reform).GetField("lineDrawingMode", All).SetValue(tool, mode);
                    system.bases.cursor = 2;
                    factory.ruinCursor = 1;
                    factory.enemyPool[1].pos = corner;
                    original.Invoke(tool, new object[] { cursor });
                    Check(tool.cursorPointCount == 100 && tool.disableOrExtra == 0, "native search missed the corner");
                    prepare(tool, cursor);
                    Check(tool.cursorPointCount == 97 && tool.disableOrExtra == 1 &&
                        tool.cursorIndices.Count(i => i < 0) == 3 && tool.disableOrExtraSqrRadius == 126.5625f,
                        "exclude only the three cells inside the active base");
                    system.bases.cursor = 1;
                    factory.ruinCursor = 2;
                    factory.ruinPool[1] = new RuinData { id = 1, modelIndex = 406, pos = corner };
                    prepare(tool, cursor);
                    Check(tool.disableOrExtra == 2 && tool.circlePointCount > 0 && tool.cursorPointCount == 97,
                        "intersecting pit requires a separate circle");
                    factory.ruinPool[1].pos = Direction(10 * lngStep, row * step) * planet.realRadius;
                    prepare(tool, cursor);
                    Check(tool.disableOrExtra == 0 && tool.cursorPointCount == 100, "nearby pit outside the brush");
                }
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        private static PlatformSystem Platform(PlanetFactory factory, int grid)
        {
            var platform = (PlatformSystem)RuntimeHelpers.GetUninitializedObject(typeof(PlatformSystem));
            platform.factory = factory;
            platform.planet = factory.planet;
            platform.segment = grid;
            platform.latitudeCount = grid * 5 / 2;
            platform.reformOffsets = new int[platform.latitudeCount + 1];
            platform.ComputeMaxReformCount(grid);
            platform.reformData = new byte[platform.maxReformCount];
            platform.reformState = new byte[platform.maxReformCount];
            return platform;
        }

        private static IList ApplyBrush(IList code, ILGenerator il, MethodInfo original)
        {
            if (original.Name != nameof(PlanetFactory.RestoreTerrainReform))
                code = (IList)typeof(FoundationSurfacePatches).GetMethod("UseRawHeightUnits", All)
                    .Invoke(null, new object[] { code, original });
            return (IList)typeof(FoundationBrushPatches).GetMethod("UseWorldBrushDistances", All)
                .Invoke(null, new object[] { code, original, il });
        }

        private static QuoteBrush CompileBrushQuote() =>
            CompatInstructionStream.Compile<QuoteBrush>(
                typeof(PlanetFactory).GetMethod(nameof(PlanetFactory.ComputeFlattenTerrainReform)), ApplyBrush, m =>
                m.DeclaringType == typeof(Maths) && m.Name == nameof(Maths.SphericalRotation)
                    ? typeof(FoundationReformTests).GetMethod(nameof(SphericalRotation), All) : null);

        private static void LocalBrush()
        {
            var quote = CompileBrushQuote();
            foreach (string name in new[] { nameof(PlanetFactory.FlattenTerrainReform), nameof(PlanetFactory.ComputeRestoreTerrainReform),
                nameof(PlanetFactory.RestoreTerrainReform) })
            {
                var target = typeof(PlanetFactory).GetMethod(name);
                IList original = CompatInstructionStream.Read(target);
                var patched = ApplyBrush(original, CompatInstructionStream.Generator(original), target);
                CompatInstructionStream.VerifyTargets(patched);
                object ScaleLocal(string method)
                {
                    int call = Enumerable.Range(0, patched.Count).Single(i =>
                        Equals(Operand(patched[i]), typeof(FoundationBrushPatches).GetMethod(method, All)));
                    return Operand(patched[call + 1]);
                }
                int Multiplications(float constant, object scale) => Enumerable.Range(0, patched.Count - 2)
                    .Count(i => Equals(Operand(patched[i]), constant) && ReferenceEquals(Operand(patched[i + 1]), scale) &&
                        (OpCode)patched[i + 2].GetType().GetField("opcode").GetValue(patched[i + 2]) == OpCodes.Mul);
                if (name == nameof(PlanetFactory.ComputeRestoreTerrainReform))
                {
                    object mesh = ScaleLocal("MeshScale");
                    Check(Multiplications(8f, mesh) == 1 && Multiplications(9f, mesh) == 1 &&
                        Multiplications(1.5f, mesh) == 1, "restore mesh support and blend width");
                }
                else Check(Multiplications(0.15f, ScaleLocal("BrushScale")) == 1, name + " vegetation and vein footprint");
            }

            var planet = Terrain();
            var factory = new PlanetFactory();
            for (int step = 2; step <= 10; step++)
            {
                // Register a fresh planet at each settled radius, as in generation.
                planet = new PlanetData { data = planet.data, radius = 200f, scale = step * 0.5f, precision = 200, type = EPlanetType.Ocean };
                typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, planet);
                RockyBuildGridPatches.Register(planet);
                float spacing = RockyBuildGridPatches.CellSpacingScale(planet);
                float mesh = FoundationBrushPatches.MeshScale(factory);
                Check(mesh == planet.scale && FoundationBrushPatches.SquareBrushScale(11.25f, spacing, true) == 1f,
                    "pit circle extent and terrain stencil");
                foreach (int size in new[] { 1, 5, 10 })
                {
                    float radius = 0.990946f * size;
                    Check(FoundationBrushPatches.SquareBrushScale(radius, spacing, true) == spacing &&
                        radius * spacing + 3f * mesh > Mathf.Sqrt(8f) * mesh, "full-height stencil fits native search");
                    float cellAngle = 2f * Mathf.PI / (Math.Min(planet.realRadius, 500f) * 5f);
                    float lat = 0.012f, lng = 0.00031f;
                    var points = new List<Vector3>();
                    for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                        points.Add(Direction(lng + (x - (size - 1) * 0.5f) * cellAngle,
                            lat + (y - (size - 1) * 0.5f) * cellAngle) * (planet.realRadius + 0.2f));
                    int cost = 0, returned = 0;
                    Array.Clear(planet.data.modData);
                    quote(factory, points.ToArray(), Direction(lng, lat) * (planet.realRadius + 0.2f), radius, points.Count,
                        ref cost, ref returned, 3f, 1f);
                    var changes = (Dictionary<int, int>)typeof(PlanetFactory).GetField("tmp_levelChanges", All).GetValue(factory);
                    int expectedCost = 0;
                    foreach (var vertex in changes)
                    {
                        planet.data.SetModLevel(vertex.Key, vertex.Value);
                        expectedCost += Mathf.FloorToInt((20020 - planet.data.heightData[vertex.Key]) * vertex.Value * 0.3333333f);
                    }
                    Check(expectedCost == cost && cost > 0 && returned == 0, "quoted brush soil");
                    foreach (var point in points)
                    {
                        float height = planet.data.QueryModifiedHeight(point) * planet.scale;
                        Check(Math.Abs(height - 200.2f * planet.scale) <= 0.05f,
                            $"size {size}, scale {planet.scale}, cell height {height}");
                    }
                }
            }
        }

        // DSP only needs this rotation for the eight neighboring index searches.
        // Build its local axes directly, since Unity binds LookRotation and AngleAxis natively.
        private static Quaternion SphericalRotation(Vector3 position, float angle)
        {
            var up = position.normalized;
            var right = Vector3.Cross(up, Vector3.up).normalized;
            var forward = Vector3.Cross(right, up).normalized;
            var m = new System.Numerics.Matrix4x4(right.x, right.y, right.z, 0, up.x, up.y, up.z, 0,
                forward.x, forward.y, forward.z, 0, 0, 0, 0, 1);
            var basis = System.Numerics.Quaternion.CreateFromRotationMatrix(m);
            var yaw = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, angle * Mathf.Deg2Rad);
            var result = basis * yaw;
            return new Quaternion(result.X, result.Y, result.Z, result.W);
        }

        private static void BlueprintMesh()
        {
            var type = typeof(BuildTool_BlueprintPaste);
            var hook = typeof(FoundationSurfacePatches).GetMethod("UseBlueprintMeshRadius", All);
            IList Patch(IList instructions, ILGenerator il, MethodInfo original)
            {
                var code = (IList)hook.Invoke(null, new object[] { instructions, original });
                Check(code.Cast<object>().Count(i => Equals(Operand(i), typeof(PlanetData).GetField(nameof(PlanetData.radius)))) == 2 &&
                    code.Cast<object>().Count(i => Equals(Operand(i), 0.0002f)) == 2 &&
                    !code.Cast<object>().Any(i => Equals(Operand(i), typeof(PlanetData).GetProperty(nameof(PlanetData.realRadius)).GetMethod)),
                    original.Name + " angular stencil");
                return code;
            }
            var preview = CompatInstructionStream.Compile<TryBlueprint>(type.GetMethod("TryComputeFlattenTerrainReform", All), Patch);
            var origin = CompatInstructionStream.Compile<TryBlueprint>(type.GetMethod("TryComputeFlattenTerrainReformOnOrigin", All), Patch);
            var commit = CompatInstructionStream.Compile<QuoteBlueprint>(type.GetMethod("ComputeFlattenTerrainReform", All), Patch);
            var vanilla = CompatInstructionStream.Compile<TryBlueprint>(type.GetMethod("TryComputeFlattenTerrainReform", All));
            var planet = Terrain();
            var tool = (BuildTool_BlueprintPaste)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            tool.planet = planet;
            var committed = new Dictionary<int, int>();
            type.GetField("tmpModLevel", All).SetValue(tool, committed);
            for (int step = 2; step <= 10; step++)
            {
                planet.scale = 0.5f * step;
                var levels = new Dictionary<int, int>();
                var originalLevels = new Dictionary<int, int>();
                var originLevels = new Dictionary<int, int>();
                int cost = 0, rem = 0, vanillaCost = 0, vanillaRem = 0, originCost = 0, originRem = 0, commitCost = 0, commitRem = 0;
                var points = new List<Vector3>();
                Array.Clear(planet.data.modData);
                committed.Clear();
                for (int y = -2; y <= 2; y++)
                for (int x = -2; x <= 2; x++)
                {
                    float tileAngle = 2f * Mathf.PI / (Math.Min(planet.realRadius, 500f) * 5f);
                    float lng = 0.0004f + x * tileAngle, lat = 0.0012f + y * tileAngle;
                    points.Add(Direction(lng, lat));
                    preview(tool, lng, lat, ref cost, ref rem, levels, out bool depression, 1f);
                    origin(tool, lng, lat, ref originCost, ref originRem, originLevels, out bool originDepression, 1f);
                    float scale = planet.scale;
                    planet.scale = 1;
                    vanilla(tool, lng, lat, ref vanillaCost, ref vanillaRem, originalLevels, out bool nativeDepression, 1f);
                    planet.scale = scale;
                    Check(depression == nativeDepression && originDepression, "blueprint depression flag");
                }
                foreach (var point in points)
                    commit(tool, Mathf.Atan2(point.x, -point.z), Mathf.Asin(point.y), ref commitCost, ref commitRem, 1f);
                Check(cost == vanillaCost && cost == originCost && cost == commitCost && cost > 0 &&
                    rem == 0 && vanillaRem == 0 && originRem == 0 && commitRem == 0, "blueprint soil quote");
                Check(levels.Count == originalLevels.Count && levels.Count == originLevels.Count && levels.Count == committed.Count &&
                    levels.All(v => originalLevels[v.Key] == v.Value && originLevels[v.Key] == v.Value && committed[v.Key] == v.Value),
                    "native, preview and commit vertex levels");
                foreach (var v in committed) planet.data.SetModLevel(v.Key, v.Value);
                foreach (var point in points)
                    Check(Math.Abs(planet.data.QueryModifiedHeight(point) - 200.2f) * planet.scale <= 0.05f,
                        "embedded tile height at " + planet.scale);
            }
        }

        private static void BlueprintRetention()
        {
            var patches = typeof(FoundationSurfacePatches);
            var hook = patches.GetMethod("UseRawHeightUnits", All);
            var native = typeof(BuildTool_BlueprintPaste).GetMethod("DetermineReforms", All);
            var code = (IList)hook.Invoke(null, new object[] { CompatInstructionStream.Read(native), native });
            CompatInstructionStream.VerifyTargets(code);
            bool supportsKeep = native.Module.ModuleVersionId == AuditedDspBuild.Build29659.Mvid;
            var keep = typeof(BuildTool_Reform).GetField("keepVeges", All);
            Check((keep != null) == supportsKeep, "native vegetation option");
            var vegetation = patches.GetMethod("BlueprintVegetationIndex", All);
            var objects = patches.GetMethod("BlueprintObjectIndex", All);
            var queries = Enumerable.Range(0, code.Count).Where(i =>
                Equals(Operand(code[i]), vegetation) || Equals(Operand(code[i]), objects)).ToArray();
            Check(queries.Length == 2 && Equals(Operand(code[queries[0]]), supportsKeep ? vegetation : objects) &&
                Equals(Operand(code[queries[1]]), objects), "vegetation and vein lookups");
            RuntimeHelpers.PrepareDelegate(CompatInstructionStream.Compile<Func<BuildTool_BlueprintPaste, bool>>(native,
                (body, _, method) => (IList)hook.Invoke(null, new object[] { body, method })));
            if (!supportsKeep) return;

            int snapshot = Enumerable.Range(0, code.Count).Single(i => Equals(Operand(code[i]), keep)) + 1;
            int load = queries[0] - 1;
            int originalLoad = queries[0] + 8;
            OpCode Op(object instruction) => (OpCode)instruction.GetType().GetField("opcode").GetValue(instruction);
            Check(Op(code[snapshot]) == OpCodes.Stloc_S && Op(code[load]) == OpCodes.Ldloc_S &&
                Equals(Operand(code[snapshot]), Operand(code[load])) && Op(code[originalLoad]) == Op(code[load]) &&
                Equals(Operand(code[originalLoad]), Operand(code[load])), "keepVeges must use the native bool local");
            var changed = CompatInstructionStream.Read(native);
            int field = Enumerable.Range(0, changed.Count).Single(i => Equals(Operand(changed[i]), keep));
            changed[field].GetType().GetField("opcode").SetValue(changed[field], OpCodes.Nop);
            try { hook.Invoke(null, new object[] { changed, native }); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { return; }
            throw new InvalidOperationException("accepted missing keepVeges snapshot");
        }

        private static void BlueprintObjects()
        {
            var paste = typeof(BuildTool_BlueprintPaste);
            var patches = typeof(FoundationSurfacePatches);
            var mesh = patches.GetMethod("UseBlueprintMeshRadius", All);
            var commit = CompatInstructionStream.Compile<QuoteBlueprint>(paste.GetMethod("ComputeFlattenTerrainReform", All),
                (il, _, method) => (IList)mesh.Invoke(null, new object[] { il, method }));
            var previous = P2Runtime.CurrentContract;
            try
            {
                P2Runtime.CurrentContract = new P2Contract();
                var tool = (BuildTool_BlueprintPaste)RuntimeHelpers.GetUninitializedObject(paste);
                var planet = tool.planet = Terrain();
                planet.scale = 5;
                var factory = tool.factory = new PlanetFactory();
                typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, planet);
                var platform = factory.platformSystem = Platform(factory, 500);
                var levels = new Dictionary<int, int>();
                paste.GetField("tmpModLevel", All).SetValue(tool, levels);
                var automatic = new HashSet<int>();
                var preview = tool.previewReform = new byte[platform.maxReformCount];
                tool.result = EBlueprintPasteResult.HasReform;
                float step = 2f * Mathf.PI / 2500;
                Vector3 target = Direction(0.5f * step, 0.5f * step);
                Vector3 other = Direction(4.5f * step, 0.5f * step);
                int cost = 0, returned = 0;
                commit(tool, 0.5f * step, 0.5f * step, ref cost, ref returned, 1f);
                int otherVertex = planet.data.QueryIndex(other);
                Check(levels[otherVertex] == 3, "regression needs a support vertex four tiles away");
                int Query(Vector3 at) => FoundationSurfacePatches.BlueprintObjectIndex(planet.data, at, tool, levels, automatic);
                int tile = platform.GetReformIndexForPosition(target);
                preview[tile] = 33;
                FoundationSurfacePatches.ClearBlueprintPreview(preview, 0, preview.Length, tool);
                Check(Query(target * 950f) == planet.data.QueryIndex(target) && Query(target * 1001f) >= 0,
                    "buried and exposed objects inside the committed tile");
                Check(Query(other * 950f) == -1 && Query(other * 1001f) == -1, "nearby unpainted objects");
                int Plant(Vector3 at, bool keep) =>
                    FoundationSurfacePatches.BlueprintVegetationIndex(planet.data, at, tool, levels, automatic, keep);
                Check(Plant(target, true) == planet.data.QueryIndex(target) && Plant(target, false) >= 0,
                    "painted vegetation can follow the surface or be removed");
                Check(Plant(other, true) == otherVertex && Plant(other, false) == -1 && Query(other) == -1,
                    "adjacent vegetation follows terrain only when kept, adjacent veins stay excluded");
                preview[tile] = 254;
                Check(Query(target) == -1, "partial paste rejection");
                preview[tile] = 255;
                Check(Query(target) == -1, "excluded circle");
                tool.result = EBlueprintPasteResult.BuildingNeedReform;
                automatic.Add(0);
                Check(Query(target) >= 0 && Query(other) == -1, "automatic fill");
                paste.GetMethod("ClearReformData", All).Invoke(tool, null);
                Check(preview[tile] == 0, "native cleanup clears the retained preview");
                planet.scale = 1;
                preview[tile] = 33;
                FoundationSurfacePatches.ClearBlueprintPreview(preview, 0, preview.Length, tool);
                Check(preview[tile] == 0 && Query(other) == otherVertex, "native clear and lookup at 1x");
            }
            finally { P2Runtime.CurrentContract = previous; }
        }

        private static Vector3 Direction(float lng, float lat) =>
            new Vector3(Mathf.Cos(lat) * Mathf.Sin(lng), Mathf.Sin(lat), -Mathf.Cos(lat) * Mathf.Cos(lng));

        private static object Operand(object instruction) => instruction.GetType().GetField("operand").GetValue(instruction);

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
