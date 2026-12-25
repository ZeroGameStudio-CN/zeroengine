using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Wallpaper
{
    /// <summary>
    /// Generic UI Canvas visibility helpers for idle/wallpaper camera suspension.
    /// Zero dependency on any game-specific PanelManager or third-party blur package.
    /// </summary>
    public static class WallpaperCanvasVisibility
    {
        private static readonly List<Graphic> GraphicScratch = new(32);

        public static bool HasVisibleScreenSpaceCameraCanvas(Transform uiRoot, Camera targetCamera)
        {
            if (!uiRoot || !targetCamera)
                return false;

            Canvas[] canvases = uiRoot.GetComponentsInChildren<Canvas>(includeInactive: false);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas c = canvases[i];
                if (!c || !c.isActiveAndEnabled || c.renderMode != RenderMode.ScreenSpaceCamera)
                    continue;
                if (c.worldCamera != null && c.worldCamera != targetCamera)
                    continue;

                GraphicScratch.Clear();
                c.GetComponentsInChildren(includeInactive: false, GraphicScratch);
                for (int g = 0; g < GraphicScratch.Count; g++)
                {
                    Graphic gr = GraphicScratch[g];
                    if (gr && gr.isActiveAndEnabled && gr.color.a > 0.001f && AreAllAncestorCanvasGroupsVisible(gr.transform))
                    {
                        GraphicScratch.Clear();
                        return true;
                    }
                }
            }

            GraphicScratch.Clear();
            return false;
        }

        public static void CollectActiveCanvases(Transform uiRoot, List<Canvas> output)
        {
            if (output == null)
                return;
            output.Clear();
            if (!uiRoot)
                return;

            Canvas[] canvases = uiRoot.GetComponentsInChildren<Canvas>(includeInactive: false);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas c = canvases[i];
                if (c && c.isActiveAndEnabled)
                    output.Add(c);
            }
        }

        public static bool HasVisibleGraphicTypeContaining(Transform uiRoot, string typeNameToken)
        {
            if (!uiRoot || string.IsNullOrEmpty(typeNameToken))
                return false;

            Graphic[] graphics = uiRoot.GetComponentsInChildren<Graphic>(includeInactive: false);
            for (int i = 0; i < graphics.Length; i++)
            {
                Graphic g = graphics[i];
                if (g && g.isActiveAndEnabled && g.color.a > 0.001f
                    && AreAllAncestorCanvasGroupsVisible(g.transform)
                    && g.GetType().Name.IndexOf(typeNameToken, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool AreAllAncestorCanvasGroupsVisible(Transform leaf)
        {
            Transform cur = leaf;
            while (cur != null)
            {
                if (cur.TryGetComponent(out CanvasGroup cg) && cg.alpha <= 0.001f)
                    return false;
                cur = cur.parent;
            }
            return true;
        }
    }
}
