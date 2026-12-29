using System;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace ZeroEngine.UI.Menus
{
    /// <summary>Session-owned dynamic font atlases. The source fonts and locale fallbacks are borrowed.</summary>
    public sealed class MenuTypefaces : IDisposable
    {
        public TMP_FontAsset Heading { get; private set; }
        public TMP_FontAsset Body { get; private set; }

        public MenuTypefaces(Font heading, Font body)
        {
            if (!heading || !body) throw new ArgumentException("Both menu typefaces are required.");
            try
            {
                Heading = Create(heading);
                Body = body == heading ? Heading : Create(body);
            }
            catch { Dispose(); throw; }
        }

        private static TMP_FontAsset Create(Font source)
        {
            var face = TMP_FontAsset.CreateFontAsset(source, 64, 6, GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Dynamic, true);
            if (!face) throw new InvalidOperationException("Cannot create menu font " + source.name);
            face.hideFlags = HideFlags.DontSave;
            face.name = source.name;
            return face;
        }

        public void Dispose()
        {
            var heading = Heading;
            var body = Body;
            Heading = Body = null;
            if (body && body != heading) Release(body);
            if (heading) Release(heading);
        }

        private static void Release(TMP_FontAsset face)
        {
            foreach (var atlas in face.atlasTextures) if (atlas) DestroyOwned(atlas);
            if (face.material) DestroyOwned(face.material);
            DestroyOwned(face);
        }

        private static void DestroyOwned(Object owned)
        {
            if (Application.isPlaying) Object.Destroy(owned);
            else Object.DestroyImmediate(owned);
        }
    }
}
