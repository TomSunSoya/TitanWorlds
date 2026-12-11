using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using TitanWorlds.UI;
using Shape = TitanWorlds.UI.SliceMask.Shape;

namespace TitanWorlds.ValidationTests
{
    internal static class SliceMaskTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("ui nine-slice masks preserve logical borders and have four uniform stretch texels on both axes", StretchBands);
            run("ui fill and one-unit rim have Euclidean coverage at every texel", PixelCoverage);
            run("ui capsule arc and straight sides share position and tangent at both joins", CapsuleTangents);
            run("ui skin uploads RGBA32 masks with bilinear filtering and 400 pixels per unit",
                P5DysonUiTests.WithReferences(SpriteSettings));
        }

        private static int LogicalBorder(Shape shape) => shape switch
        {
            Shape.Capsule => 11,
            Shape.Chamfer => 4,
            Shape.Square => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

        private static void StretchBands()
        {
            Check(SliceMask.SuperSample == 4 && SliceMask.PixelsPerUnit == 400f && SliceMask.StretchPixels == 4,
                "supersampling, sprite PPU and center band width");
            foreach (Shape shape in Enum.GetValues<Shape>())
            foreach (bool rim in new[] { false, true })
            {
                byte[] rgba = SliceMask.GenerateRgba(shape, rim, out int border, out int size);
                Check(border / (SliceMask.PixelsPerUnit / 100f) == LogicalBorder(shape), shape + " logical border");
                Check(size == 2 * border + 4 && rgba.Length == 4 * size * size, shape + " RGBA32 dimensions");
                int Alpha(int x, int y) => rgba[(y * size + x) * 4 + 3];
                for (int i = 0; i < size; i++)
                {
                    for (int j = border; j < size - border; j++)
                    {
                        Check(Alpha(i, j) == Alpha(i, border), shape + " stretched column");
                        Check(Alpha(j, i) == Alpha(border, i), shape + " stretched row");
                    }
                    // Bilinear filtering at a cut can also read the nearest fixed-border texel.
                    foreach (int neighbor in new[] { border - 1, size - border })
                    {
                        Check(Math.Abs(Alpha(i, neighbor) - Alpha(i, border)) <= 1, shape + " horizontal cut");
                        Check(Math.Abs(Alpha(neighbor, i) - Alpha(border, i)) <= 1, shape + " vertical cut");
                    }
                }
                Check(Alpha(border, border) == (rim ? 0 : 255), shape + " stretched interior");
            }
        }

        private static void PixelCoverage()
        {
            foreach (Shape shape in Enum.GetValues<Shape>())
            foreach (bool rim in new[] { false, true })
            {
                byte[] rgba = SliceMask.GenerateRgba(shape, rim, out _, out int size);
                bool hasIntermediate = false;
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double ex = (Math.Min(x, size - x - 1) + 0.5) / 4;
                    double ey = (Math.Min(y, size - y - 1) + 0.5) / 4;
                    double depth = Math.Min(ex, ey);
                    if (shape == Shape.Chamfer)
                        depth = Math.Min(depth, (ex + ey - 3) / Math.Sqrt(2));
                    if (shape == Shape.Capsule)
                    {
                        // Radius-11 disks swept over the center square form the rounded rectangle.
                        double dx = Math.Max(11 - ex, 0), dy = Math.Max(11 - ey, 0);
                        depth = 11 - Math.Sqrt(dx * dx + dy * dy);
                    }
                    double outer = Math.Clamp(0.5 + 4 * depth, 0, 1);
                    double inner = Math.Clamp(0.5 + 4 * (depth - 1), 0, 1);
                    double expected = 255 * (rim ? outer - inner : outer);
                    int i = (y * size + x) * 4;
                    int alpha = rgba[i + 3];
                    Check(rgba[i] == 255 && rgba[i + 1] == 255 && rgba[i + 2] == 255, "tintable white RGB");
                    if (Math.Abs(alpha - expected) > 0.501)
                        throw new Exception($"{shape} rim={rim} texel ({x},{y}) alpha {alpha}, expected {expected:F3}");
                    hasIntermediate |= alpha > 0 && alpha < 255;
                }
                if (shape != Shape.Square)
                    Check(hasIntermediate, shape + " intermediate coverage");
            }
        }

        private static void CapsuleTangents()
        {
            const float h = 1f / 128;
            foreach (bool transpose in new[] { false, true })
            foreach (float edge in new[] { 0f, 0.5f, 1f, 4f, 10f })
            {
                float Distance(float t) => transpose ? SliceMask.SignedDistance(Shape.Capsule, edge, t)
                    : SliceMask.SignedDistance(Shape.Capsule, t, edge);
                float atJoin = Distance(11);
                Check(atJoin == -edge, "capsule distance at the join");
                float leftSlope = (atJoin - Distance(11 - h)) / h;
                float rightSlope = (Distance(11 + h) - atJoin) / h;
                Check(Math.Abs(leftSlope) < 0.005f && rightSlope == 0, "common tangent on arc and straight side");
            }
        }

        private static void SpriteSettings()
        {
            var method = typeof(DspSkin).GetMethod("GetSlice", BindingFlags.NonPublic | BindingFlags.Instance);
            var instructions = P5DysonUiTests.OriginalInstructions(method);
            var type = instructions[0].GetType();
            var opcode = type.GetField("opcode");
            var operand = type.GetField("operand");
            var code = instructions.Cast<object>().Select(i =>
                (Op: (OpCode)opcode.GetValue(i), Arg: operand.GetValue(i))).ToArray();
            int Call(Type owner, string name) => Enumerable.Range(0, code.Length).Single(i =>
                code[i].Arg is MethodBase target && target.DeclaringType == owner && target.Name == name);

            int generated = Call(typeof(SliceMask), nameof(SliceMask.GenerateRgba));
            int allocated = Call(typeof(UnityEngine.Texture2D), ".ctor");
            int filter = Call(typeof(UnityEngine.Texture), "set_filterMode");
            int wrap = Call(typeof(UnityEngine.Texture), "set_wrapMode");
            int upload = Call(typeof(UnityEngine.Texture2D), "LoadRawTextureData");
            int borders = Call(typeof(UnityEngine.Vector4), ".ctor");
            int sprite = Call(typeof(UnityEngine.Sprite), "Create");
            Check(generated < allocated && allocated < upload && upload < sprite, "generated RGBA bytes uploaded before sprite creation");
            Check(code[allocated - 2].Op == OpCodes.Ldc_I4_4 && code[allocated - 1].Op == OpCodes.Ldc_I4_0,
                "RGBA32 texture without mipmaps");
            Check(code[filter - 1].Op == OpCodes.Ldc_I4_1 && code[wrap - 1].Op == OpCodes.Ldc_I4_1,
                "bilinear filtering and clamp wrap mode");
            Check(code[generated - 2].Op == OpCodes.Ldloca_S || code[generated - 2].Op == OpCodes.Ldloca,
                "GenerateRgba returns the scaled border to a local");
            int borderLocal = Convert.ToInt32(code[generated - 2].Arg);
            for (int i = borders - 8; i < borders; i += 2)
            {
                OpCode load = code[i].Op;
                int local = load == OpCodes.Ldloc_S || load == OpCodes.Ldloc ? Convert.ToInt32(code[i].Arg)
                    : load.Value - OpCodes.Ldloc_0.Value;
                Check(local == borderLocal && code[i + 1].Op == OpCodes.Conv_R4,
                    "each of the four sprite borders uses the generated pixel border");
            }
            Check(code[borders - 11].Op == OpCodes.Ldc_R4 && Equals(code[borders - 11].Arg, 400f) &&
                borders + 1 == sprite, "400 pixels per unit and the border vector passed to Sprite.Create");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
    }
}
