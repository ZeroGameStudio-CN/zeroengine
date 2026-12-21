using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>Independent, zero-Instantiate scrollbar indicator and bottom fade overlay for any vertical <see cref="ScrollRect"/>.</summary>
    public sealed class OverflowChrome : IDisposable
    {
        static Texture2D sharedFadeTexture;
        static readonly List<OverflowChrome> activeInstances = new();

        readonly ScrollRect scroll;
        readonly RectTransform track;
        readonly Image trackImage;
        readonly RectTransform thumb;
        readonly Image thumbImage;
        readonly RawImage bottomFade;
        readonly UnityAction<Vector2> onScrollChanged;
        OverflowChromeStyle style;
        bool isFocused = true;
        bool disposed;

        public bool IsDisposed => disposed;
        public bool IsVisible => !disposed && track && track.gameObject.activeSelf;
        public bool IsBottomFadeVisible => !disposed && bottomFade && bottomFade.gameObject.activeSelf;

        internal static bool HasSharedFadeTextureForTests => sharedFadeTexture != null;
        internal static int ActiveInstanceCountForTests => activeInstances.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            activeInstances.Clear();
            InlineChrome.DestroyRuntimeObject(sharedFadeTexture);
            sharedFadeTexture = null;
        }

        /// <summary>Prunes instances whose target <see cref="ScrollRect"/> was destroyed and frees the shared fade texture when idle.</summary>
        public static void ReleaseUnusedResources()
        {
            for (int i = activeInstances.Count - 1; i >= 0; i--)
            {
                var inst = activeInstances[i];
                if (inst == null || inst.disposed || !inst.scroll)
                {
                    if (inst != null && !inst.disposed)
                        inst.Dispose();
                    else
                        activeInstances.RemoveAt(i);
                }
            }
            if (activeInstances.Count == 0 && sharedFadeTexture)
            {
                InlineChrome.DestroyRuntimeObject(sharedFadeTexture);
                sharedFadeTexture = null;
            }
        }

        OverflowChrome(
            ScrollRect target,
            RectTransform trackRect,
            Image trackGraphic,
            RectTransform thumbRect,
            Image thumbGraphic,
            RawImage fade,
            OverflowChromeStyle initialStyle)
        {
            scroll = target;
            track = trackRect;
            trackImage = trackGraphic;
            thumb = thumbRect;
            thumbImage = thumbGraphic;
            bottomFade = fade;
            style = initialStyle;
            onScrollChanged = HandleScrollValueChanged;
            scroll.onValueChanged.AddListener(onScrollChanged);
            activeInstances.Add(this);
        }

        /// <summary>Attaches overflow scrollbar and bottom fade visuals to <paramref name="target"/>'s viewport.</summary>
        public static OverflowChrome Attach(ScrollRect target, OverflowChromeStyle? style = null)
        {
            if (!target || !target.viewport)
                return null;

            var resolvedStyle = style ?? OverflowChromeStyle.Default;
            var vp = target.viewport;
            int layer = vp.gameObject.layer;

            var fadeGo = new GameObject("OverflowBottomFade", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement))
            {
                layer = layer,
                hideFlags = HideFlags.DontSave
            };
            var fadeRect = (RectTransform)fadeGo.transform;
            fadeRect.SetParent(vp, false);
            fadeGo.GetComponent<LayoutElement>().ignoreLayout = true;
            fadeRect.anchorMin = new Vector2(0f, 0f);
            fadeRect.anchorMax = new Vector2(1f, 0f);
            fadeRect.pivot = new Vector2(0.5f, 0f);
            var fadeImg = fadeGo.GetComponent<RawImage>();
            fadeImg.texture = GetFadeTexture();
            fadeImg.raycastTarget = false;
            fadeGo.SetActive(false);

            var trackGo = new GameObject("OverflowScrollbarTrack", typeof(RectTransform), typeof(Image), typeof(LayoutElement))
            {
                layer = layer,
                hideFlags = HideFlags.DontSave
            };
            var trackRect = (RectTransform)trackGo.transform;
            trackRect.SetParent(vp, false);
            trackGo.GetComponent<LayoutElement>().ignoreLayout = true;
            trackRect.anchorMin = new Vector2(1f, 0f);
            trackRect.anchorMax = new Vector2(1f, 1f);
            trackRect.pivot = new Vector2(1f, 0.5f);
            var trackImg = trackGo.GetComponent<Image>();
            trackImg.raycastTarget = false;

            var thumbGo = new GameObject("OverflowScrollbarThumb", typeof(RectTransform), typeof(Image))
            {
                layer = layer,
                hideFlags = HideFlags.DontSave
            };
            var thumbRect = (RectTransform)thumbGo.transform;
            thumbRect.SetParent(trackRect, false);
            thumbRect.anchorMin = new Vector2(0f, 1f);
            thumbRect.anchorMax = new Vector2(1f, 1f);
            thumbRect.pivot = new Vector2(0.5f, 1f);
            thumbRect.anchoredPosition = Vector2.zero;
            thumbRect.sizeDelta = new Vector2(0f, 40f);
            var thumbImg = thumbGo.GetComponent<Image>();
            thumbImg.raycastTarget = false;
            trackGo.SetActive(false);

            var chrome = new OverflowChrome(target, trackRect, trackImg, thumbRect, thumbImg, fadeImg, resolvedStyle);
            chrome.ApplyStyle();
            return chrome;
        }

        public void SetStyle(OverflowChromeStyle nextStyle)
        {
            if (disposed) return;
            style = nextStyle;
            ApplyStyle();
            if (track && track.gameObject.activeSelf)
                SyncGeometry();
        }

        public void SetFocused(bool focused)
        {
            if (disposed) return;
            isFocused = focused;
            if (thumbImage)
                thumbImage.color = focused ? style.FocusedThumbColor : style.DimmedThumbColor;
        }

        public void Sync(bool overflows)
        {
            if (disposed || !track || !bottomFade) return;
            if (!overflows)
            {
                Hide();
                return;
            }
            SyncLayer();
            ApplyStyle();
            bottomFade.rectTransform.SetAsLastSibling();
            track.SetAsLastSibling();
            if (!track.gameObject.activeSelf)
                track.gameObject.SetActive(true);
            SyncGeometry();
        }

        public void Hide()
        {
            if (track && track.gameObject.activeSelf)
                track.gameObject.SetActive(false);
            if (bottomFade && bottomFade.gameObject.activeSelf)
                bottomFade.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (scroll)
                scroll.onValueChanged.RemoveListener(onScrollChanged);
            if (track)
                InlineChrome.DestroyRuntimeObject(track.gameObject);
            if (bottomFade)
                InlineChrome.DestroyRuntimeObject(bottomFade.gameObject);
            activeInstances.Remove(this);
            if (activeInstances.Count == 0 && sharedFadeTexture)
            {
                InlineChrome.DestroyRuntimeObject(sharedFadeTexture);
                sharedFadeTexture = null;
            }
        }

        void HandleScrollValueChanged(Vector2 _) => SyncGeometry();

        void ApplyStyle()
        {
            if (track)
            {
                float rightInset = 1f;
                track.offsetMin = new Vector2(-(rightInset + style.TrackWidth), 4f);
                track.offsetMax = new Vector2(-rightInset, -4f);
            }
            if (trackImage)
                trackImage.color = style.TrackColor;
            if (thumbImage)
                thumbImage.color = isFocused ? style.FocusedThumbColor : style.DimmedThumbColor;
            if (bottomFade)
            {
                float rightMargin = style.TrackWidth + 6f;
                bottomFade.rectTransform.offsetMin = Vector2.zero;
                bottomFade.rectTransform.offsetMax = new Vector2(-rightMargin, style.BottomFadeHeight);
                bottomFade.color = style.BottomFadeColor;
            }
        }

        void SyncLayer()
        {
            if (!scroll || !scroll.viewport) return;
            int layer = scroll.viewport.gameObject.layer;
            if (track && track.gameObject.layer != layer)
                track.gameObject.layer = layer;
            if (thumb && thumb.gameObject.layer != layer)
                thumb.gameObject.layer = layer;
            if (bottomFade && bottomFade.gameObject.layer != layer)
                bottomFade.gameObject.layer = layer;
        }

        void SyncGeometry()
        {
            if (disposed || !scroll || !scroll.viewport || !scroll.content || !track || !track.gameObject.activeSelf)
                return;
            float viewH = scroll.viewport.rect.height;
            float contentH = scroll.content.rect.height;
            if (contentH <= viewH + 1f)
            {
                Hide();
                return;
            }
            float trackH = track.rect.height;
            if (trackH <= 1f) return;
            float ratio = Mathf.Clamp(viewH / contentH, 0.12f, 1f);
            float thumbH = Mathf.Min(trackH, Mathf.Max(style.MinThumbHeight, trackH * ratio));
            float travel = Mathf.Max(0f, trackH - thumbH);
            float norm = Mathf.Clamp01(scroll.verticalNormalizedPosition);
            thumb.sizeDelta = new Vector2(0f, thumbH);
            thumb.anchoredPosition = new Vector2(0f, -(1f - norm) * travel);
            if (bottomFade)
            {
                bool showFade = style.BottomFadeHeight > 0.5f && style.BottomFadeColor.a > 0 && norm > 0.02f;
                if (bottomFade.gameObject.activeSelf != showFade)
                    bottomFade.gameObject.SetActive(showFade);
            }
        }

        static Texture2D GetFadeTexture()
        {
            if (sharedFadeTexture) return sharedFadeTexture;
            const int height = 36;
            var tex = new Texture2D(1, height, TextureFormat.RGBA32, false)
            {
                name = "ZeroEngine_OverflowBottomFade",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            for (int y = 0; y < height; y++)
            {
                float t = 1f - (y / (float)(height - 1));
                byte a = (byte)Mathf.RoundToInt(255f * Mathf.Pow(t, 1.65f));
                tex.SetPixel(0, y, new Color32(255, 255, 255, a));
            }
            tex.Apply();
            sharedFadeTexture = tex;
            return sharedFadeTexture;
        }
    }
}
