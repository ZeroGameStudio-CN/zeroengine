using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// Reusable rounded frosted-glass zoom and fit telemetry dock (<c>−</c> | <c>100%</c> | <c>+</c>)
    /// built on <see cref="NodeGraphSdfSprites"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NodeGraphZoomDock : MonoBehaviour
    {
        private static readonly Color DefaultInterior = new(0.030f, 0.064f, 0.090f, 0.86f);
        private static readonly Color DefaultRim = new(0.44f, 0.80f, 0.86f, 0.55f);
        private static readonly Color DefaultTopGlint = new(0.74f, 0.98f, 0.96f, 0.82f);
        private static readonly Color DefaultSeparator = new(0.42f, 0.76f, 0.80f, 0.34f);
        private static readonly Color DefaultLabelColor = new(0.86f, 0.96f, 0.98f, 1f);
        private static readonly Color DefaultHoverTint = new(0.44f, 0.86f, 0.90f, 1f);

        private NodeGraphSdfSprites ownedSprites;
        private NodeGraphViewportController boundViewport;
        private Action onZoomOut;
        private Action onFit;
        private Action onZoomIn;

        public Button ZoomOutButton { get; private set; }
        public Button FitButton { get; private set; }
        public Button ZoomInButton { get; private set; }
        public TMP_Text ReadoutLabel { get; private set; }
        public Image BackgroundImage { get; private set; }

        public static NodeGraphZoomDock Create(
            Transform parent,
            NodeGraphSdfSprites sharedSprites = null,
            Action onZoomOut = null,
            Action onFit = null,
            Action onZoomIn = null,
            TMP_FontAsset font = null,
            string objectName = "NodeGraphZoomDock")
        {
            var go = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer),
                typeof(Image), typeof(NodeGraphZoomDock))
            {
                layer = parent ? parent.gameObject.layer : 0
            };

            var dock = go.GetComponent<NodeGraphZoomDock>();
            var rect = (RectTransform)go.transform;
            if (parent) rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(0.775f, 0f);
            rect.anchorMax = new Vector2(0.968f, 0f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0f, 49f);
            rect.sizeDelta = new Vector2(0f, 36f);

            var sprites = sharedSprites;
            if (sprites == null)
            {
                sprites = new NodeGraphSdfSprites();
                dock.ownedSprites = sprites;
            }

            Sprite capsuleSprite = sprites.GetOrCreateWhiteCapsule(32, 14f);
            Sprite glassSprite = sprites.CreateGlassPill(48, 18f, 1.5f, DefaultInterior, DefaultRim, DefaultTopGlint, "NodeGraphZoomDockGlass");

            dock.BackgroundImage = go.GetComponent<Image>();
            dock.BackgroundImage.sprite = glassSprite;
            dock.BackgroundImage.type = Image.Type.Sliced;
            dock.BackgroundImage.color = Color.white;
            dock.BackgroundImage.raycastTarget = false;

            dock.onZoomOut = onZoomOut;
            dock.onFit = onFit;
            dock.onZoomIn = onZoomIn;

            (dock.ZoomOutButton, _) = BuildDockButton(rect, "ZoomOut", 0.02f, 0.29f, "\u2212", 20f,
                () => dock.onZoomOut?.Invoke(), capsuleSprite, font);
            (dock.FitButton, dock.ReadoutLabel) = BuildDockButton(rect, "ZoomFit", 0.29f, 0.71f, "100%", 15f,
                () => dock.onFit?.Invoke(), capsuleSprite, font);
            (dock.ZoomInButton, _) = BuildDockButton(rect, "ZoomIn", 0.71f, 0.98f, "+", 20f,
                () => dock.onZoomIn?.Invoke(), capsuleSprite, font);

            BuildDivider(rect, "SepL", 0.29f);
            BuildDivider(rect, "SepR", 0.71f);
            return dock;
        }

        public void SetCallbacks(Action zoomOut, Action fit, Action zoomIn)
        {
            UnbindViewport();
            onZoomOut = zoomOut;
            onFit = fit;
            onZoomIn = zoomIn;
        }

        public void Bind(NodeGraphViewportController viewport, float zoomStepFactor = 1.28f)
        {
            UnbindViewport();
            if (!viewport) return;
            float step = Mathf.Max(1.05f, zoomStepFactor);
            boundViewport = viewport;
            onZoomOut = () => boundViewport.StepZoom(1f / step);
            onFit = () => boundViewport.FitAnimated();
            onZoomIn = () => boundViewport.StepZoom(step);
            boundViewport.ViewChanged += HandleViewChanged;
            SetZoomReadout(boundViewport.RelativeZoom);
        }

        public void SetZoomReadout(float relativeZoom)
        {
            if (!ReadoutLabel) return;
            float safe = float.IsFinite(relativeZoom) ? relativeZoom : 1f;
            int pct = Mathf.Clamp(Mathf.RoundToInt(safe * 100f), 10, 999);
            ReadoutLabel.text = $"{pct}%";
        }

        private void HandleViewChanged(Vector2 pan, float effectiveZoom, float relativeZoom) => SetZoomReadout(relativeZoom);

        private void UnbindViewport()
        {
            if (!boundViewport) return;
            boundViewport.ViewChanged -= HandleViewChanged;
            boundViewport = null;
        }

        private void OnDestroy()
        {
            UnbindViewport();
            ownedSprites?.Dispose();
            ownedSprites = null;
        }

        private static (Button button, TMP_Text label) BuildDockButton(
            Transform parent,
            string name,
            float minX,
            float maxX,
            string caption,
            float fontSize,
            Action onClick,
            Sprite pillSprite,
            TMP_FontAsset font)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button))
            {
                layer = parent.gameObject.layer
            };
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(minX, 0f);
            rect.anchorMax = new Vector2(maxX, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(2f, 3f);
            rect.offsetMax = new Vector2(-2f, -3f);

            var hit = go.GetComponent<Image>();
            hit.sprite = pillSprite;
            hit.type = Image.Type.Sliced;
            hit.color = new Color(DefaultHoverTint.r, DefaultHoverTint.g, DefaultHoverTint.b, 0f);

            var button = go.GetComponent<Button>();
            var colors = button.colors;
            colors.normalColor = new Color(DefaultHoverTint.r, DefaultHoverTint.g, DefaultHoverTint.b, 0f);
            colors.highlightedColor = new Color(DefaultHoverTint.r, DefaultHoverTint.g, DefaultHoverTint.b, 0.20f);
            colors.pressedColor = new Color(DefaultHoverTint.r, DefaultHoverTint.g, DefaultHoverTint.b, 0.34f);
            colors.selectedColor = new Color(DefaultHoverTint.r, DefaultHoverTint.g, DefaultHoverTint.b, 0.16f);
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            button.targetGraphic = hit;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onClick != null) button.onClick.AddListener(() => onClick());

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI))
            {
                layer = parent.gameObject.layer
            };
            var labelRect = (RectTransform)labelGo.transform;
            labelRect.SetParent(rect, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;

            var label = labelGo.GetComponent<TextMeshProUGUI>();
            if (font) label.font = font;
            label.fontSize = label.fontSizeMax = fontSize;
            label.fontSizeMin = Mathf.Max(11f, fontSize * 0.66f);
            label.fontStyle = FontStyles.Bold;
            label.enableAutoSizing = true;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Truncate;
            label.alignment = TextAlignmentOptions.Center;
            label.color = DefaultLabelColor;
            label.raycastTarget = false;
            label.text = caption;
            return (button, label);
        }

        private static void BuildDivider(Transform parent, string name, float anchorX)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image))
            {
                layer = parent.gameObject.layer
            };
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(anchorX, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(1f, 15f);
            var image = go.GetComponent<Image>();
            image.color = DefaultSeparator;
            image.raycastTarget = false;
        }
    }
}
