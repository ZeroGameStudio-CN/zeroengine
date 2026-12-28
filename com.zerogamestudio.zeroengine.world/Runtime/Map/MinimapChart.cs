using System;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    /// <summary>Paint world-space chart rectangles once. The caller owns the resulting texture.</summary>
    public sealed class MinimapChart
    {
        private readonly WorldMapCoordinateMapper _mapper;
        private readonly int _width;
        private readonly int _height;
        private readonly Color32[] _pixels;

        internal static bool Valid(Bounds bounds)
        {
            var size = bounds.size;
            return size.x > 0 && size.z > 0 && !float.IsInfinity(size.x + size.z) &&
                   !float.IsNaN(bounds.center.x + bounds.center.z) && !float.IsInfinity(bounds.center.x + bounds.center.z);
        }

        public MinimapChart(Bounds bounds, int width, int height, Color32 background)
        {
            if (!Valid(bounds)) throw new ArgumentException("Invalid chart bounds.", nameof(bounds));
            if (width <= 0 || height <= 0 || (long)width * height > 16777216)
                throw new ArgumentOutOfRangeException(nameof(width));
            _mapper = new WorldMapCoordinateMapper(bounds);
            _width = width;
            _height = height;
            _pixels = new Color32[width * height];
            Array.Fill(_pixels, background);
        }

        public void Rect(float x, float z, float width, float depth, Color32 color)
        {
            if (!(width > 0 && depth > 0)) return;
            var min = _mapper.WorldToNormalizedClamped(new Vector3(x - width * .5f, 0, z - depth * .5f));
            var max = _mapper.WorldToNormalizedClamped(new Vector3(x + width * .5f, 0, z + depth * .5f));
            int left = Mathf.FloorToInt(min.x * _width);
            int right = Mathf.CeilToInt(max.x * _width);
            int bottom = Mathf.FloorToInt(min.y * _height);
            int top = Mathf.CeilToInt(max.y * _height);
            for (int row = bottom; row < top; row++)
                for (int column = left; column < right; column++)
                    _pixels[row * _width + column] = color;
        }

        public Texture2D CreateTexture(string name, bool readable = false)
        {
            var texture = new Texture2D(_width, _height, TextureFormat.RGBA32, true, false)
            {
                name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            texture.SetPixels32(_pixels);
            texture.Apply(true, !readable);
            return texture;
        }
    }
}
