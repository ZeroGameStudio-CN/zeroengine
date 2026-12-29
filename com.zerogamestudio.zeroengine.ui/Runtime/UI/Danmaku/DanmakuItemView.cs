using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Danmaku
{
    /// <summary>
    /// Pooled danmaku item view backed by TextMeshPro.
    /// Defaults to <c>richText = false</c> and <c>raycastTarget = false</c> for untrusted messages, renders optional
    /// styled <see cref="DanmakuMessage.SenderPrefix"/> beside <see cref="BodyText"/> without overlap, measures real
    /// TMP layout width (including font fallback), and cleans up dynamic <see cref="TMP_SubMeshUI"/> children on pool return.
    /// </summary>
    public sealed class DanmakuItemView : MonoBehaviour
    {
        private static readonly List<TMP_SubMeshUI> SubMeshScratch = new List<TMP_SubMeshUI>(8);

        [SerializeField] private TMP_Text bodyText;
        [SerializeField] private TMP_Text prefixText;
        [SerializeField] private CanvasGroup canvasGroup;
        [SerializeField] private float prefixSpacing = 4f;

        private RectTransform cachedRectTransform;
        private LayoutGroup cachedLayoutGroup;
        private bool checkedLayoutGroup;

        public RectTransform RectTransform => cachedRectTransform != null
            ? cachedRectTransform
            : (cachedRectTransform = (RectTransform)transform);

        public TMP_Text BodyText => bodyText;
        public TMP_Text PrefixText => prefixText;
        public CanvasGroup CanvasGroup => canvasGroup;
        public float PrefixSpacing
        {
            get => Mathf.Max(0f, prefixSpacing);
            set => prefixSpacing = Mathf.Max(0f, value);
        }

        /// <summary>Creates a zero-prefab procedural danmaku item with dedicated PrefixText and BodyText children.</summary>
        public static DanmakuItemView CreateDefault(Transform parent, TMP_FontAsset fontAsset = null)
        {
            var go = new GameObject("DanmakuItem", typeof(RectTransform), typeof(CanvasGroup));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = new Vector2(0f, 40f);

            var cg = go.GetComponent<CanvasGroup>();
            cg.alpha = 1f;
            cg.blocksRaycasts = false;
            cg.interactable = false;

            var prefixGo = new GameObject("PrefixText", typeof(RectTransform), typeof(TextMeshProUGUI));
            var prefixRt = (RectTransform)prefixGo.transform;
            prefixRt.SetParent(rt, false);
            prefixRt.anchorMin = new Vector2(0f, 0.5f);
            prefixRt.anchorMax = new Vector2(0f, 0.5f);
            prefixRt.pivot = new Vector2(0f, 0.5f);
            prefixRt.anchoredPosition = Vector2.zero;

            var prefixTmp = prefixGo.GetComponent<TextMeshProUGUI>();
            prefixTmp.raycastTarget = false;
            prefixTmp.richText = false;
            prefixTmp.textWrappingMode = TextWrappingModes.NoWrap;
            prefixTmp.overflowMode = TextOverflowModes.Overflow;
            prefixTmp.alignment = TextAlignmentOptions.MidlineLeft;
            if (fontAsset != null)
                prefixTmp.font = fontAsset;
            prefixGo.SetActive(false);

            var bodyGo = new GameObject("BodyText", typeof(RectTransform), typeof(TextMeshProUGUI));
            var bodyRt = (RectTransform)bodyGo.transform;
            bodyRt.SetParent(rt, false);
            bodyRt.anchorMin = new Vector2(0f, 0.5f);
            bodyRt.anchorMax = new Vector2(0f, 0.5f);
            bodyRt.pivot = new Vector2(0f, 0.5f);
            bodyRt.anchoredPosition = Vector2.zero;

            var bodyTmp = bodyGo.GetComponent<TextMeshProUGUI>();
            bodyTmp.raycastTarget = false;
            bodyTmp.richText = false;
            bodyTmp.textWrappingMode = TextWrappingModes.NoWrap;
            bodyTmp.overflowMode = TextOverflowModes.Overflow;
            bodyTmp.alignment = TextAlignmentOptions.MidlineLeft;
            if (fontAsset != null)
                bodyTmp.font = fontAsset;

            var view = go.AddComponent<DanmakuItemView>();
            view.Configure(bodyTmp, prefixTmp, cg);
            return view;
        }

        public void Configure(TMP_Text targetBodyText, TMP_Text targetPrefixText, CanvasGroup targetCanvasGroup)
        {
            bodyText = targetBodyText;
            prefixText = targetPrefixText;
            canvasGroup = targetCanvasGroup;
            checkedLayoutGroup = false;
            EnsureComponents();
        }

        private void Awake()
        {
            EnsureComponents();
        }

        private void EnsureComponents()
        {
            if (bodyText == null)
                bodyText = GetComponent<TMP_Text>() ?? GetComponentInChildren<TMP_Text>(true);

            if (canvasGroup == null)
                canvasGroup = GetComponent<CanvasGroup>() ?? gameObject.AddComponent<CanvasGroup>();

            if (!checkedLayoutGroup)
            {
                cachedLayoutGroup = GetComponent<LayoutGroup>();
                checkedLayoutGroup = true;
            }

            canvasGroup.blocksRaycasts = false;
            canvasGroup.interactable = false;

            if (bodyText != null)
            {
                bodyText.raycastTarget = false;
                bodyText.textWrappingMode = TextWrappingModes.NoWrap;
                bodyText.overflowMode = TextOverflowModes.Overflow;
            }

            if (prefixText != null)
            {
                prefixText.raycastTarget = false;
                prefixText.richText = false;
                prefixText.textWrappingMode = TextWrappingModes.NoWrap;
                prefixText.overflowMode = TextOverflowModes.Overflow;
            }
        }

        /// <summary>
        /// Measures the real TMP preferred width for <paramref name="message"/> (including optional
        /// <see cref="DanmakuMessage.SenderPrefix"/> and spacing) at <paramref name="defaultFontSize"/>.
        /// </summary>
        public float MeasurePreferredWidth(in DanmakuMessage message, float defaultFontSize)
        {
            EnsureComponents();
            if (bodyText == null)
                return 0f;

            float fontSize = DanmakuSettings.IsFinitePositive(message.FontSizeOverride)
                ? message.FontSizeOverride
                : defaultFontSize;

            float prefixWidth = MeasurePrefixWidth(in message, fontSize);
            float bodyWidth = MeasureBodyWidth(in message, fontSize);

            if (prefixWidth > 0f)
                return prefixWidth + PrefixSpacing + bodyWidth;

            return bodyWidth;
        }

        /// <summary>Applies the scheduled placement and activates the view for display.</summary>
        public void ApplyPlacement(in DanmakuPlacement placement, float defaultFontSize, float trackHeight)
        {
            EnsureComponents();
            DanmakuMessage message = placement.Message;

            float fontSize = DanmakuSettings.IsFinitePositive(message.FontSizeOverride)
                ? message.FontSizeOverride
                : defaultFontSize;

            float totalWidth = Mathf.Ceil(placement.MeasuredWidth);
            var rt = RectTransform;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = placement.TrackMode == DanmakuTrackMode.ScrollRightToLeft
                ? new Vector2(0f, 0.5f)
                : new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(totalWidth, trackHeight);
            rt.localScale = Vector3.one;
            rt.anchoredPosition = new Vector2(placement.CurrentX, placement.Y);

            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
                canvasGroup.blocksRaycasts = false;
                canvasGroup.interactable = false;
            }

            float prefixOffset = 0f;
            if (prefixText != null)
            {
                if (message.HasSenderPrefix)
                {
                    if (!prefixText.gameObject.activeSelf)
                        prefixText.gameObject.SetActive(true);
                    prefixText.richText = false;
                    prefixText.raycastTarget = false;
                    prefixText.fontSize = fontSize;
                    prefixText.color = message.SenderPrefixColor;
                    prefixText.alignment = TextAlignmentOptions.MidlineLeft;
                    prefixText.SetText(message.SenderPrefix);

                    float measuredPrefix = Mathf.Ceil(MeasurePrefixWidth(in message, fontSize));
                    if (cachedLayoutGroup == null && prefixText.gameObject != gameObject)
                    {
                        var prefixRt = prefixText.rectTransform;
                        prefixRt.anchorMin = new Vector2(0f, 0.5f);
                        prefixRt.anchorMax = new Vector2(0f, 0.5f);
                        prefixRt.pivot = new Vector2(0f, 0.5f);
                        prefixRt.anchoredPosition = Vector2.zero;
                        prefixRt.sizeDelta = new Vector2(measuredPrefix, trackHeight);
                    }
                    prefixOffset = measuredPrefix + PrefixSpacing;
                }
                else
                {
                    prefixText.SetText(string.Empty);
                    if (prefixText.gameObject.activeSelf)
                        prefixText.gameObject.SetActive(false);
                }
            }

            if (bodyText != null)
            {
                bodyText.richText = message.AllowRichText;
                bodyText.raycastTarget = false;
                bodyText.fontSize = fontSize;
                bodyText.color = message.Color;
                bodyText.alignment = (prefixOffset > 0f || placement.TrackMode == DanmakuTrackMode.ScrollRightToLeft)
                    ? TextAlignmentOptions.MidlineLeft
                    : TextAlignmentOptions.Midline;
                bodyText.SetText(message.Text);

                if (cachedLayoutGroup == null && bodyText.gameObject != gameObject)
                {
                    var bodyRt = bodyText.rectTransform;
                    bodyRt.anchorMin = new Vector2(0f, 0.5f);
                    bodyRt.anchorMax = new Vector2(0f, 0.5f);
                    bodyRt.pivot = new Vector2(0f, 0.5f);
                    bodyRt.anchoredPosition = new Vector2(prefixOffset, 0f);
                    bodyRt.sizeDelta = new Vector2(Mathf.Max(0f, totalWidth - prefixOffset), trackHeight);
                }
            }

            if (!gameObject.activeSelf)
                gameObject.SetActive(true);
        }

        /// <summary>Updates anchored position during the batch update loop with zero allocation.</summary>
        public void SetPosition(float x, float y)
        {
            RectTransform.anchoredPosition = new Vector2(x, y);
        }

        /// <summary>
        /// Resets TMP richText, alpha, scale, text, and destroys orphaned dynamic <see cref="TMP_SubMeshUI"/>
        /// children created by CJK/emoji font fallbacks before returning the item to the pool.
        /// </summary>
        public void ResetForPool()
        {
            if (bodyText != null)
            {
                bodyText.richText = false;
                bodyText.SetText(string.Empty);
                CleanupFallbackSubMeshes(bodyText);
            }

            if (prefixText != null)
            {
                prefixText.richText = false;
                prefixText.SetText(string.Empty);
                CleanupFallbackSubMeshes(prefixText);
                if (prefixText.gameObject != gameObject && prefixText.gameObject.activeSelf)
                    prefixText.gameObject.SetActive(false);
            }

            if (canvasGroup != null)
            {
                canvasGroup.alpha = 1f;
                canvasGroup.blocksRaycasts = false;
                canvasGroup.interactable = false;
            }

            RectTransform.localScale = Vector3.one;

            if (gameObject.activeSelf)
                gameObject.SetActive(false);
        }

        private float MeasurePrefixWidth(in DanmakuMessage message, float fontSize)
        {
            if (prefixText == null || !message.HasSenderPrefix)
                return 0f;

            prefixText.fontSize = fontSize;
            prefixText.richText = false;
            Vector2 size = prefixText.GetPreferredValues(message.SenderPrefix);
            if (DanmakuSettings.IsFinitePositive(size.x))
                return size.x;

            return Mathf.Max(1f, message.SenderPrefix.Length * fontSize * 0.55f);
        }

        private float MeasureBodyWidth(in DanmakuMessage message, float fontSize)
        {
            if (bodyText == null || !message.HasText)
                return 0f;

            bodyText.fontSize = fontSize;
            bodyText.richText = message.AllowRichText;
            Vector2 size = bodyText.GetPreferredValues(message.Text);
            if (DanmakuSettings.IsFinitePositive(size.x))
                return size.x;

            return Mathf.Max(1f, message.Text.Length * fontSize * 0.55f);
        }

        private static void CleanupFallbackSubMeshes(TMP_Text text)
        {
            SubMeshScratch.Clear();
            text.GetComponentsInChildren(true, SubMeshScratch);
            for (int i = 0; i < SubMeshScratch.Count; i++)
            {
                var subMesh = SubMeshScratch[i];
                if (subMesh != null && subMesh.gameObject != text.gameObject)
                {
                    if (Application.isPlaying)
                        Destroy(subMesh.gameObject);
                    else
                        DestroyImmediate(subMesh.gameObject);
                }
            }
            SubMeshScratch.Clear();
        }
    }
}
