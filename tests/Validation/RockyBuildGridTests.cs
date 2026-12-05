using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class RockyBuildGridTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("refined rock building grid preserves old formations and selects shader-supported cell spacing",
                P5DysonUiTests.WithReferences(VersionedRadius));
            run("native snaps and belt bend widths use the same physical cells across refined sizes",
                P5DysonUiTests.WithReferences(NativeSpacing));
            run("refined high-latitude blueprint widths follow the native chosen construction lattice",
                P5DysonUiTests.WithReferences(LatitudeWidths));
            run("all native rocky-grid constructor rewrites and local blueprint width anchor match exact IL",
                P5DysonUiTests.WithReferences(NativePatchShapes));
            run("native foundation wire fixture refuses legacy grid or corrupt refined offsets without consuming input",
                P5DysonUiTests.WithReferences(FoundationPayloads));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VersionedRadius()
        {
            PlanetData legacy = Planet(5f);
            Check(!RockyBuildGridPatches.UsesRefinedGrid(legacy) &&
                  RockyBuildGridPatches.SegmentRadius(legacy) == 200 &&
                  RockyBuildGridPatches.CellSpacingScale(legacy) == 5f, "legacy layout remains coarse");
            foreach (float scale in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 3.5f, 4f, 4.5f, 5f })
            {
                PlanetData rock = Planet(scale);
                RockyBuildGridPatches.Register(rock);
                float segment = Math.Min(200f * scale, 500f);
                Check(RockyBuildGridPatches.SegmentRadius(rock) == segment &&
                      RockyBuildGridPatches.CellSpacingScale(rock) == rock.realRadius / segment &&
                      rock.radius == 200f && rock.precision == 200 && rock.segment == 5 &&
                      RockyBuildGridPatches.UsesRefinedGrid(rock) == (scale > 1f), "retains the raw terrain representation");
            }
            PlanetData moon = Planet(5f);
            moon.orbitAround = 1;
            RockyBuildGridPatches.Register(moon);
            PlanetData giant = Planet(50f);
            giant.type = EPlanetType.Gas;
            giant.radius = 80;
            RockyBuildGridPatches.Register(giant);
            Check(RockyBuildGridPatches.SegmentRadius(moon) == 200 &&
                  RockyBuildGridPatches.SegmentRadius(giant) == 80, "excludes satellites and gas grids");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NativeSpacing()
        {
            foreach (float scale in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 5f })
            {
                PlanetData rock = Planet(scale);
                RockyBuildGridPatches.Register(rock);
                int segment = (int)RockyBuildGridPatches.SegmentRadius(rock);
                var grid = new PlanetGrid(EGridType.LatitudeLongitude, segment, Quaternion.identity);
                Vector3 start = Vector3.back;
                double tick = 2 * Math.PI / (segment * 5);
                var cast = new Vector3((float)Math.Sin(tick * 0.8), 0, (float)-Math.Cos(tick * 0.8));
                float spacing = (grid.SnapTo(cast) - grid.SnapTo(start)).magnitude * rock.realRadius;
                double expected = 2 * rock.realRadius * Math.Sin(tick / 2);
                Check(Math.Abs(spacing - expected) < 0.0001 && spacing <= 2.514f,
                    "the native grid snaps to the adjacent cell instead of a legacy 6.28-unit gap");
                float east = RockyBuildGridPatches.RefinedPathWidth(rock.realRadius, segment, start, Vector3.right);
                float north = RockyBuildGridPatches.RefinedPathWidth(rock.realRadius, segment, start, Vector3.up);
                Check(Math.Abs(east - expected) < 0.0001 && Math.Abs(north - expected) < 0.0001,
                    "station belt bends use the same local width");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LatitudeWidths()
        {
            const int Segment = 500;
            const float Radius = 1000f;
            const float Latitude = 0.978f;
            float horizontal = Mathf.Cos(Latitude);
            var point = new Vector3(0, Mathf.Sin(Latitude), -horizontal);
            int count = PlanetGrid.DetermineLngSegmentCountFromRad(Latitude, Segment);
            Check(BlueprintUtils.GetLongitudeSegmentCount(point, Segment) != count,
                "stock BlueprintUtils combines a vanilla latitude index with the refined longitude table");
            Check(count == PlatformSystem.DetermineLongitudeSegmentCount((int)(Latitude / (Math.PI * 2) * Segment - 0.1), Segment),
                "blueprint, placement and foundation rows share a longitude count");
            float width = RockyBuildGridPatches.RefinedPathWidth(Radius, Segment, point, Vector3.right);
            Check(Math.Abs(width - Radius * horizontal * (2 * Math.PI) / (count * 5)) < 0.001,
                "station bends use that longitude width instead of the equatorial size");
        }

        private static void NativePatchShapes()
        {
            const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
            Type patches = typeof(RockyBuildGridPatches);
            MethodInfo radius = patches.GetMethod("UseVersionedGridRadius", Hidden);
            foreach (ConstructorInfo target in new[]
            {
                typeof(PlanetAuxData).GetConstructor(new[] { typeof(PlanetData) }),
                typeof(PlatformSystem).GetConstructor(new[] { typeof(PlanetData) }),
                typeof(PlatformSystem).GetConstructor(new[] { typeof(PlanetData), typeof(bool) })
            })
                CheckTransform(target, radius, nameof(RockyBuildGridPatches.SegmentRadius));
            CheckTransform(typeof(PlanetGrid).GetMethod(nameof(PlanetGrid.CalcLocalGridSize)),
                patches.GetMethod("UseVersionedAngularMinimum", Hidden), "LocalAngularMinimum");

            IList altered = P5DysonUiTests.OriginalInstructions(typeof(PlanetAuxData).GetConstructor(new[] { typeof(PlanetData) }));
            FieldInfo operand = altered[0].GetType().GetField("operand");
            int radiusIndex = Enumerable.Range(0, altered.Count).First(i => operand.GetValue(altered[i]) is FieldInfo field &&
                field.DeclaringType == typeof(PlanetData) && field.Name == nameof(PlanetData.radius));
            altered.RemoveAt(radiusIndex+1);
            try { radius.Invoke(null, new object[] { altered }); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { return; }
            throw new InvalidOperationException("unexpected constructor IL must fail closed");
        }

        private static void CheckTransform(MethodBase target, MethodInfo transform, string expected)
        {
            IList original = P5DysonUiTests.OriginalInstructions(target);
            FieldInfo operand = original[0].GetType().GetField("operand");
            var changed = (IEnumerable)transform.Invoke(null, new object[] { original });
            Check(changed.Cast<object>().Select(i => operand.GetValue(i)).OfType<MethodInfo>()
                .Count(method => method.DeclaringType == typeof(RockyBuildGridPatches) && method.Name == expected) == 1,
                target.DeclaringType.Name + "." + target.Name);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FoundationPayloads()
        {
            PlatformSystem refined = Platform(500);
            PlatformSystem legacy = Platform(200);
            Check(refined.reformOffsets.Length == 1251 && refined.maxReformCount > legacy.maxReformCount &&
                  refined.maxReformCount % 4 == 0, "refined map uses one matching native GPU/byte layout");

            byte[] empty = Export(refined);
            Verify(empty, refined);
            byte[] coarse = Export(legacy);
            Reject(coarse, refined);
            byte[] wrongOffset = (byte[])empty.Clone();
            // Native version, tile bytes (zero), offset count, offsets.
            wrongOffset[16] ^= 1;
            Reject(wrongOffset, refined);

            refined.reformData = new byte[refined.maxReformCount];
            refined.reformData[1000] = 37;
            Verify(Export(refined), refined);
            Reject(empty.Take(empty.Length - 1).ToArray(), refined);
        }

        private static PlatformSystem Platform(int segment)
        {
            var result = (PlatformSystem)RuntimeHelpers.GetUninitializedObject(typeof(PlatformSystem));
            result.segment = segment;
            result.latitudeCount = PlatformSystem.DetermineLongitudeSegmentCount(0, segment) * 5 / 2;
            result.reformOffsets = new int[result.latitudeCount + 1];
            result.reformCustomColors = new Color[16];
            result.ComputeMaxReformCount(segment);
            return result;
        }

        private static byte[] Export(PlatformSystem platform)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((byte)0x2A);
            platform.Export(writer);
            return stream.ToArray();
        }

        private static void Verify(byte[] payload, PlatformSystem platform)
        {
            using var reader = new BinaryReader(new MemoryStream(payload));
            Check(reader.ReadByte() == 0x2A, "test sets a nonzero import offset");
            RockyBuildGridPatches.VerifyPlatformPayload(reader, platform.maxReformCount, platform.reformOffsets);
            Check(reader.BaseStream.Position == 1 && reader.ReadInt32() == 1, "preflight leaves bytes to the native reader");
        }

        private static void Reject(byte[] payload, PlatformSystem platform)
        {
            try { Verify(payload, platform); }
            catch (Exception error) when (error is InvalidDataException || error is EndOfStreamException) { return; }
            throw new InvalidOperationException("mismatched native foundation geometry reached the preflight");
        }

        private static PlanetData Planet(float scale)
        {
            var planet = (PlanetData)RuntimeHelpers.GetUninitializedObject(typeof(PlanetData));
            planet.type = EPlanetType.Desert;
            planet.radius = 200;
            planet.scale = scale;
            planet.precision = 200;
            planet.segment = 5;
            return planet;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
