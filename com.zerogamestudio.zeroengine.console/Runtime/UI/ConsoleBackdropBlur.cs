using System;
using UnityEngine;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Zero-idle-cost, render-pipeline-agnostic (URP / Built-in / HDRP) frosted glass backdrop blur.
    /// Captures the active scene camera once into a 1/6-res RenderTexture and runs 3 Kawase blur passes (~100 KB VRAM).
    /// Releases all GPU resources immediately when the console closes.
    /// </summary>
    internal sealed class ConsoleBackdropBlur : IDisposable
    {
        private const string ShaderResourcePath = "ZeroEngine/ConsoleBackdropBlur";
        private static readonly int BlurOffsetId = Shader.PropertyToID("_BlurOffset");
        private static readonly int HighlightCapId = Shader.PropertyToID("_HighlightCap");
        private static readonly float[] KawaseOffsets = { 0.85f, 1.75f, 2.85f };

        private Material blurMaterial;
        private RenderTexture captureRt;
        private RenderTexture blurRt;
        private bool shaderLookupDone;

        public Texture Texture => blurRt;

        public bool TryCapture(Camera preferredCamera = null, float preferredAspect = 0f)
        {
            var cam = ResolveSceneCamera(preferredCamera);
            if (!cam || !EnsureMaterial()) return false;

            int srcW = cam.pixelWidth > 0 ? cam.pixelWidth : Screen.width;
            int srcH = cam.pixelHeight > 0 ? cam.pixelHeight : Screen.height;
            int w = Mathf.Clamp(srcW / 6, 160, 320);
            int h = preferredAspect > 0.25f
                ? Mathf.Clamp(Mathf.RoundToInt(w / preferredAspect), 90, 240)
                : Mathf.Clamp(srcH / 6, 90, 180);
            EnsureRenderTextures(w, h);

            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                cam.targetTexture = captureRt;
                cam.Render();
                cam.targetTexture = prevTarget;

                var src = captureRt;
                var dst = blurRt;
                for (int i = 0; i < KawaseOffsets.Length; i++)
                {
                    blurMaterial.SetFloat(BlurOffsetId, KawaseOffsets[i]);
                    blurMaterial.SetFloat(HighlightCapId, i == KawaseOffsets.Length - 1 ? 1f : 0f);
                    Graphics.Blit(src, dst, blurMaterial);
                    var tmp = src; src = dst; dst = tmp;
                }
                if (src != blurRt) Graphics.Blit(src, blurRt);
                ReleaseCaptureTexture();
                return true;
            }
            catch (Exception)
            {
                ReleaseTextures();
                return false;
            }
            finally
            {
                if (cam) cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
            }
        }

        private void ReleaseCaptureTexture()
        {
            if (captureRt) { captureRt.Release(); DestroySafe(captureRt); captureRt = null; }
        }

        public void ReleaseTextures()
        {
            ReleaseCaptureTexture();
            if (blurRt) { blurRt.Release(); DestroySafe(blurRt); blurRt = null; }
        }

        public void Dispose()
        {
            ReleaseTextures();
            if (blurMaterial) { DestroySafe(blurMaterial); blurMaterial = null; }
            shaderLookupDone = false;
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        private bool EnsureMaterial()
        {
            if (blurMaterial) return true;
            if (shaderLookupDone) return false;
            shaderLookupDone = true;
            var shader = Resources.Load<Shader>(ShaderResourcePath) ?? Shader.Find("Hidden/ZeroEngine/ConsoleBackdropBlur");
            if (!shader || !shader.isSupported) return false;
            blurMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return true;
        }

        private void EnsureRenderTextures(int w, int h)
        {
            if (!blurRt || blurRt.width != w || blurRt.height != h)
            {
                ReleaseTextures();
                blurRt = CreateRt("ZEConsoleBackdropBlur", w, h, 0);
            }
            if (!captureRt || captureRt.width != w || captureRt.height != h)
            {
                ReleaseCaptureTexture();
                captureRt = CreateRt("ZEConsoleBackdropCapture", w, h, 16);
            }
        }

        private static RenderTexture CreateRt(string name, int w, int h, int depth) =>
            new RenderTexture(w, h, depth, RenderTextureFormat.ARGB32)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                antiAliasing = 1,
                hideFlags = HideFlags.HideAndDontSave
            };

        private static Camera ResolveSceneCamera(Camera preferred)
        {
            if (IsRenderableSceneCamera(preferred)) return preferred;
            var main = Camera.main;
            if (IsRenderableSceneCamera(main)) return main;
            Camera best = null;
            var all = Camera.allCameras;
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (!IsRenderableSceneCamera(c) || c.cameraType != CameraType.Game) continue;
                if (!best || c.depth > best.depth) best = c;
            }
            return best;
        }

        private static bool IsRenderableSceneCamera(Camera c) =>
            c && c.isActiveAndEnabled && !c.targetTexture && c.cullingMask != 0 && c.clearFlags != CameraClearFlags.Nothing;
    }
}
