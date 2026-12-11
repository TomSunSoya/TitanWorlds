using System;
using UnityEngine;
using UnityEngine.UI;
using Shape = TitanWorlds.UI.SliceMask.Shape;

namespace TitanWorlds.UI
{
    internal static class DspTheme
    {
        internal static readonly Color ModalScrim = new Color(0.010f, 0.025f, 0.040f, 0.86f);
        internal static readonly Color WindowFill = new Color(0.036f, 0.080f, 0.122f, 0.96f);
        internal static readonly Color CardFill = new Color(0.058f, 0.118f, 0.172f, 0.94f);
        internal static readonly Color CardSelectedFill = new Color(0.092f, 0.210f, 0.292f, 0.96f);
        internal static readonly Color TargetRowFill = new Color(0.205f, 0.140f, 0.068f, 0.94f);

        internal static readonly Color Ink = new Color(0.92f, 0.96f, 0.98f);
        internal static readonly Color Muted = new Color(0.67f, 0.80f, 0.87f);
        internal static readonly Color Cyan = new Color(0.380f, 0.847f, 1.000f);
        internal static readonly Color Amber = new Color(0.992f, 0.588f, 0.369f);
        internal static readonly Color Success = new Color(0.34f, 0.88f, 0.72f);
        internal static readonly Color Danger = new Color(0.94f, 0.45f, 0.48f);

        internal static readonly Color WindowBorder = new Color(88f / 255f, 208f / 255f, 1f, 0.38f);
        internal static readonly Color CardBorder = new Color(88f / 255f, 208f / 255f, 1f, 0.22f);
        internal static readonly Color ActiveBorder = new Color(Cyan.r, Cyan.g, Cyan.b, 0.85f);
        internal static readonly Color AmberBorder = new Color(Amber.r, Amber.g, Amber.b, 0.80f);

        internal static void SizeBadgeColors(double? multiplier, out Color fill, out Color border, out Color text)
            => SizeBadgeTierColors(multiplier >= 4d ? 2 : multiplier > 1d ? 1 : 0, out fill, out border, out text);

        internal static void SizeBadgeTierColors(int tier, out Color fill, out Color border, out Color text)
        {
            if (tier == 2)
            {
                fill = new Color32(36, 36, 61, 245);
                border = new Color32(164, 165, 250, 255);
                text = new Color32(221, 220, 255, 255);
            }
            else if (tier == 1)
            {
                fill = new Color(0.042f, 0.180f, 0.238f, 0.96f);
                border = Cyan;
                text = new Color32(136, 228, 255, 255);
            }
            else
            {
                fill = new Color(0.082f, 0.128f, 0.166f, 0.96f);
                border = new Color(0.42f, 0.62f, 0.69f, 0.74f);
                text = new Color(0.82f, 0.90f, 0.94f);
            }
        }
    }

    /// <summary>Owns the procedural masks for one controls lifecycle, not the borrowed DSP text style.</summary>
    internal sealed class DspSkin : IDisposable
    {
        private struct Slice
        {
            internal Texture2D Texture;
            internal Sprite Sprite;

            internal void Release()
            {
                if (Sprite != null) UnityEngine.Object.Destroy(Sprite);
                if (Texture != null) UnityEngine.Object.Destroy(Texture);
                this = default;
            }
        }

        private Slice _frame;
        private Slice _frameFill;
        private Slice _chamfer;
        private Slice _chamferFill;
        private Slice _pill;
        private Slice _pillBorder;
        private bool _disposed;

        internal DspSkin(UIGalaxySelect owner, Text labelStyle)
        {
            LabelStyle = labelStyle != null ? labelStyle : owner != null ? owner.startButtonText : null;
        }

        internal Text LabelStyle { get; }
        internal bool IsChinese => LabelStyle != null && Localization.CurrentLanguageLCID == 2052;

        internal Sprite FrameSprite => GetSlice(ref _frame, Shape.Square, true);
        internal Sprite FrameFillSprite => GetSlice(ref _frameFill, Shape.Square, false);
        internal Sprite ChamferedFrameSprite => GetSlice(ref _chamfer, Shape.Chamfer, true);
        internal Sprite ChamferedFillSprite => GetSlice(ref _chamferFill, Shape.Chamfer, false);
        internal Sprite PillSprite => GetSlice(ref _pill, Shape.Capsule, false);
        internal Sprite PillBorderSprite => GetSlice(ref _pillBorder, Shape.Capsule, true);

        private Sprite GetSlice(ref Slice slice, Shape shape, bool rimOnly)
        {
            if (_disposed) return null;
            if (slice.Sprite != null) return slice.Sprite;

            byte[] pixels = SliceMask.GenerateRgba(shape, rimOnly, out int borderPx, out int size);
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Titan Worlds " + shape + (rimOnly ? " rim" : " fill"),
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            slice.Texture = texture;
            try
            {
                texture.LoadRawTextureData(pixels);
                texture.Apply(false, true);
                slice.Sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
                    SliceMask.PixelsPerUnit, 0, SpriteMeshType.FullRect, new Vector4(borderPx, borderPx, borderPx, borderPx));
                slice.Sprite.name = texture.name;
                return slice.Sprite;
            }
            catch
            {
                slice.Release();
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _frame.Release();
            _frameFill.Release();
            _chamfer.Release();
            _chamferFill.Release();
            _pill.Release();
            _pillBorder.Release();
        }
    }
}
