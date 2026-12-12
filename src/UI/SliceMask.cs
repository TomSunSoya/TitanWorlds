using System;

namespace TitanWorlds.UI
{
    internal static class SliceMask
    {
        internal enum Shape { Square, Chamfer, Capsule }

        internal const int SuperSample = 4;
        internal const int StretchPixels = SuperSample;
        internal const float PixelsPerUnit = 100f * SuperSample;
        private const int CapsuleRadius = 11;
        private const float ChamferCut = 3f;
        private const float AaWidth = 1f / SuperSample;

        internal static byte[] GenerateRgba(Shape shape, bool rimOnly, out int borderPx, out int size)
        {
            int logicalBorder = shape switch
            {
                Shape.Capsule => CapsuleRadius,
                Shape.Chamfer => 4,
                Shape.Square => 2,
                _ => throw new ArgumentOutOfRangeException(nameof(shape))
            };
            borderPx = logicalBorder * SuperSample;
            size = 2 * borderPx + StretchPixels;
            float totalLogical = (float)size / SuperSample;
            var pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / SuperSample;
                float ey = Math.Min(v, totalLogical - v);
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / SuperSample;
                    float ex = Math.Min(u, totalLogical - u);
                    float sd = SignedDistance(shape, ex, ey);
                    float alpha = Coverage(sd);
                    if (rimOnly) alpha = Clamp01(alpha - Coverage(sd + 1f));

                    int index = (y * size + x) * 4;
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = 255;
                    pixels[index + 3] = (byte)(alpha * 255f + 0.5f);
                }
            }
            return pixels;
        }

        // ex and ey are distances to the nearest vertical and horizontal texture edges, in UI units.
        internal static float SignedDistance(Shape shape, float ex, float ey)
        {
            if (shape == Shape.Capsule && ex < CapsuleRadius && ey < CapsuleRadius)
            {
                float dx = CapsuleRadius - ex;
                float dy = CapsuleRadius - ey;
                return (float)Math.Sqrt(dx * dx + dy * dy) - CapsuleRadius;
            }
            float straight = -Math.Min(ex, ey);
            if (shape == Shape.Chamfer)
                return Math.Max(straight, (ChamferCut - (ex + ey)) * 0.70710678f);
            return straight;
        }

        private static float Coverage(float sd) => Clamp01(0.5f - sd / AaWidth);
        private static float Clamp01(float value) => Math.Max(0f, Math.Min(1f, value));
    }
}
