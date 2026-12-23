using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.CI
{
    /// <summary>
    /// In-process hardware graphics capability probe for CI GPU test lanes.
    /// Verifies non-Null graphicsDeviceType, RenderTexture + ReadPixels, and PreviewRenderUtility.
    /// </summary>
    public static class CiGraphicsCapabilityProbe
    {
#if UNITY_EDITOR_WIN
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);
#endif

        /// <summary>
        /// Resolves the true OS session ID. Unity's Mono runtime stubs Process.SessionId to 0 on Windows,
        /// so query kernel32 ProcessIdToSessionId directly on Windows hosts.
        /// </summary>
        public static int ResolveCurrentSessionId()
        {
#if UNITY_EDITOR_WIN
            try
            {
                if (ProcessIdToSessionId(GetCurrentProcessId(), out uint winSessionId))
                    return unchecked((int)winSessionId);
            }
            catch
            {
            }
#endif
            try { return Process.GetCurrentProcess().SessionId; }
            catch { return -1; }
        }

        public static Dictionary<string, object> Run()
        {
            GraphicsDeviceType devType = SystemInfo.graphicsDeviceType;
            bool rtOk = false;
            bool pruOk = false;
            string err = string.Empty;
            int sessionId = ResolveCurrentSessionId();

            if (devType == GraphicsDeviceType.Null)
            {
                err = "GraphicsDeviceType is Null (launched with -nographics or no GPU device available).";
            }
            else
            {
                try
                {
                    var rt = new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
                    bool created = rt.Create();
                    RenderTexture prev = RenderTexture.active;
                    Texture2D tex = null;
                    try
                    {
                        RenderTexture.active = rt;
                        GL.Clear(true, true, new Color(0.25f, 0.5f, 0.75f, 1f));
                        tex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                        tex.ReadPixels(new Rect(0, 0, 32, 32), 0, 0);
                        tex.Apply();
                        Color px = tex.GetPixel(16, 16);
                        rtOk = created && px.r > 0.15f && px.g > 0.35f && px.b > 0.6f;
                        if (!rtOk)
                            err = $"RenderTexture pixel probe failed (created={created}, px={px}).";
                    }
                    finally
                    {
                        RenderTexture.active = prev ? prev : null;
                        if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }
                }
                catch (Exception ex)
                {
                    err = $"RenderTexture probe threw {ex.GetType().Name}: {ex.Message}";
                }

                if (rtOk)
                {
                    PreviewRenderUtility pru = null;
                    Texture2D ptex = null;
                    try
                    {
                        pru = new PreviewRenderUtility();
                        pru.BeginStaticPreview(new Rect(0, 0, 32, 32));
                        pru.camera.backgroundColor = new Color(0.8f, 0.2f, 0.1f, 1f);
                        pru.camera.clearFlags = CameraClearFlags.SolidColor;
                        pru.camera.Render();
                        ptex = pru.EndStaticPreview();
                        Color ppx = ptex != null ? ptex.GetPixel(16, 16) : Color.clear;
                        pruOk = ptex != null && ppx.r > 0.5f;
                        if (!pruOk)
                            err = $"PreviewRenderUtility probe failed (px={ppx}).";
                    }
                    catch (Exception ex)
                    {
                        err = $"PreviewRenderUtility probe threw {ex.GetType().Name}: {ex.Message}";
                    }
                    finally
                    {
                        if (ptex != null) UnityEngine.Object.DestroyImmediate(ptex);
                        pru?.Cleanup();
                    }
                }
            }

            bool verified = devType != GraphicsDeviceType.Null && rtOk && pruOk;
            return new Dictionary<string, object>
            {
                ["verified"] = verified,
                ["graphicsDeviceType"] = devType.ToString(),
                ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName ?? string.Empty,
                ["graphicsDeviceVersion"] = SystemInfo.graphicsDeviceVersion ?? string.Empty,
                ["sessionId"] = sessionId,
                ["isBatchMode"] = Application.isBatchMode,
                ["renderTextureVerified"] = rtOk,
                ["previewRenderVerified"] = pruOk,
                ["error"] = err,
            };
        }
    }
}
