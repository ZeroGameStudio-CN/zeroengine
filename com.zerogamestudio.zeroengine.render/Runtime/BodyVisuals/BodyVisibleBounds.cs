using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>Reduces a posed body silhouette RenderTexture to its 1x1 visible UV rectangle on the GPU.</summary>
    public sealed class BodyVisibleBounds : IDisposable
    {
        private const int TileSize = 16;
        private static readonly int Mask = Shader.PropertyToID("_BodyMask");
        private static readonly int Extent = Shader.PropertyToID("_BodyVisibleBoundsTex");

        private readonly Transform origin;
        private readonly Material reducer;
        private readonly bool ownsReducer;
        private readonly List<Layout> layouts = new();
        private uint pass;
        private bool disposed;

        private sealed class Layout
        {
            public readonly RenderTexture Mask;
            public readonly RenderTexture Extent;
            public uint Seen;
            public bool Rendered;

            public Layout(RenderTexture mask)
            {
                Mask = mask;
                Extent = new RenderTexture(1, 1, 0, LayoutFormat, RenderTextureReadWrite.Linear)
                {
                    name = "ZeroEngine Body Visible Bounds",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
            }
        }

        private static RenderTextureFormat LayoutFormat => SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
            ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;

        public BodyVisibleBounds(Transform origin, Shader reducerShader)
        {
            this.origin = origin ? origin : throw new ArgumentNullException(nameof(origin));
            if (reducerShader && reducerShader.isSupported)
            {
                reducer = new Material(reducerShader)
                {
                    name = "ZeroEngineBodyMaskReductionRuntime",
                    hideFlags = HideFlags.HideAndDontSave
                };
                ownsReducer = true;
            }
        }

        public BodyVisibleBounds(Transform origin, Material reducerMaterial)
        {
            this.origin = origin ? origin : throw new ArgumentNullException(nameof(origin));
            reducer = reducerMaterial;
            ownsReducer = false;
        }

        public bool IsSupported => reducer && reducer.shader && reducer.shader.isSupported;
        public bool HasTextures => layouts.Count > 0;

        public static bool UsesVisibleBounds(Material material) => material && material.HasProperty(Extent);

        public void Advance()
        {
            if (disposed || !origin) return;
            ++pass;
            for (int i = 0; i < origin.childCount; ++i)
            {
                // The host's pose style and exterior quad share the silhouette.
                if (!origin.GetChild(i).TryGetComponent<Renderer>(out var renderer)) continue;
                var material = renderer.sharedMaterial;
                if (!UsesVisibleBounds(material) ||
                    material.GetTexture(Mask) is not RenderTexture mask || !mask.IsCreated())
                    continue;

                var layout = ForMask(mask);
                if (layout.Seen != pass)
                {
                    layout.Seen = pass;
                    layout.Rendered = Render(mask, layout.Extent, reducer);
                }
                material.SetTexture(Extent, layout.Rendered ? layout.Extent : Texture2D.blackTexture);
            }

            for (int i = layouts.Count - 1; i >= 0; --i)
            {
                if (layouts[i].Seen == pass) continue;
                DestroyTexture(layouts[i].Extent);
                layouts.RemoveAt(i);
            }
        }

        public void Clear()
        {
            foreach (var layout in layouts) DestroyTexture(layout.Extent);
            layouts.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Clear();
            if (ownsReducer) BodyVisual.DestroyOwned(reducer);
        }

        private Layout ForMask(RenderTexture mask)
        {
            foreach (var entry in layouts)
                if (entry.Mask == mask) return entry;
            var created = new Layout(mask);
            layouts.Add(created);
            return created;
        }

        public static bool Render(RenderTexture mask, RenderTexture extent, Material reducerMaterial)
        {
            if (!mask || !mask.IsCreated() || !extent || extent.width != 1 || extent.height != 1)
                return false;
            if (!reducerMaterial || !reducerMaterial.shader || !reducerMaterial.shader.isSupported)
                return false;
            if (!extent.IsCreated() && !extent.Create())
                return false;

            int width = Mathf.CeilToInt((float)mask.width / TileSize);
            int height = Mathf.CeilToInt((float)mask.height / TileSize);
            var tiles = RenderTexture.GetTemporary(width, height, 0, LayoutFormat, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            try
            {
                tiles.filterMode = FilterMode.Point;
                GL.sRGBWrite = false;
                // Each pass only samples the target of the preceding pass. The final lookup stays on GPU.
                Graphics.Blit(mask, tiles, reducerMaterial, 0);
                Graphics.Blit(tiles, extent, reducerMaterial, 1);
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = previousSrgb;
                RenderTexture.ReleaseTemporary(tiles);
            }
            return true;
        }

        private static void DestroyTexture(RenderTexture texture)
        {
            if (!texture) return;
            texture.Release();
            BodyVisual.DestroyOwned(texture);
        }
    }
}
