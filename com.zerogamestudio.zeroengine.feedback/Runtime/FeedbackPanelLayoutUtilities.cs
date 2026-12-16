using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Shared responsive safe-area sizing and submission-history list controller used by both
    /// <see cref="DefaultFeedbackPanelView"/> and <see cref="FeedbackSubmissionHistoryView"/>.
    /// </summary>
    internal static class FeedbackPanelLayoutUtilities
    {
        internal static bool ApplyResponsiveSafeArea(
            Component owner,
            RectTransform safeAreaRoot,
            RectTransform panelRect,
            RectTransform shadowRect,
            float defaultWidth,
            float defaultHeight,
            ref Rect lastSafeArea,
            ref Vector2 lastParentSize,
            out float previousPanelWidth,
            out float newPanelWidth)
        {
            previousPanelWidth = panelRect != null ? panelRect.sizeDelta.x : defaultWidth;
            newPanelWidth = previousPanelWidth;

            if (safeAreaRoot == null || Screen.width <= 0 || Screen.height <= 0)
                return false;

            lastSafeArea = Screen.safeArea;
            safeAreaRoot.anchorMin = new Vector2(
                lastSafeArea.xMin / Screen.width,
                lastSafeArea.yMin / Screen.height);
            safeAreaRoot.anchorMax = new Vector2(
                lastSafeArea.xMax / Screen.width,
                lastSafeArea.yMax / Screen.height);
            safeAreaRoot.offsetMin = Vector2.zero;
            safeAreaRoot.offsetMax = Vector2.zero;

            var parentRect = safeAreaRoot.parent as RectTransform;
            Vector2 available = safeAreaRoot.rect.size;
            if (available.x <= 1f || available.y <= 1f)
            {
                float safeNormW = lastSafeArea.width / Screen.width;
                float safeNormH = lastSafeArea.height / Screen.height;
                if (parentRect != null && parentRect.rect.width > 1f && parentRect.rect.height > 1f)
                {
                    available = new Vector2(parentRect.rect.width * safeNormW, parentRect.rect.height * safeNormH);
                }
                else
                {
                    CanvasScaler scaler = owner != null ? owner.GetComponentInParent<CanvasScaler>() : null;
                    float refW = scaler != null && scaler.referenceResolution.x > 0f ? scaler.referenceResolution.x : 1920f;
                    float refH = scaler != null && scaler.referenceResolution.y > 0f ? scaler.referenceResolution.y : 1080f;
                    available = new Vector2(refW * safeNormW, refH * safeNormH);
                }
            }

            lastParentSize = available;

            if (panelRect != null && available.x > 64f && available.y > 64f)
            {
                float targetW = Mathf.Min(defaultWidth, available.x - 32f);
                float targetH = Mathf.Min(defaultHeight, available.y - 32f);
                panelRect.sizeDelta = new Vector2(targetW, targetH);
                if (shadowRect != null)
                    shadowRect.sizeDelta = new Vector2(targetW + 44f, targetH + 44f);
                newPanelWidth = targetW;
                return true;
            }

            return false;
        }

        internal static bool NeedsSafeAreaRefresh(RectTransform safeAreaRoot, Rect lastSafeArea, Vector2 lastParentSize)
        {
            return lastSafeArea != Screen.safeArea ||
                   (safeAreaRoot != null && safeAreaRoot.rect.width > 1f &&
                    Vector2.SqrMagnitude(safeAreaRoot.rect.size - lastParentSize) > 4f);
        }
    }

    internal sealed class FeedbackHistoryListController
    {
        private readonly Dictionary<string, Button> _copyButtons = new();
        private readonly Dictionary<string, Button> _retryButtons = new();

        internal void UpdateRetryInteractable()
        {
            bool interactable = !FeedbackUploadQueue.IsProcessing;
            foreach (Button btn in _retryButtons.Values)
            {
                if (btn != null && btn.interactable != interactable)
                    btn.interactable = interactable;
            }
        }

        internal void Refresh(
            MonoBehaviour coroutineHost,
            RectTransform content,
            ScrollRect scroll,
            EventSystem eventSystem,
            FeedbackUiConfiguration configuration,
            FeedbackUiTheme theme,
            string language,
            FeedbackSubmissionResult? localFailure,
            Action onRetryTriggered,
            GameObject fallbackSelection = null)
        {
            if (content == null)
                return;

            GameObject selected = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
            string selectedId = null;
            bool selectedRetry = false;
            foreach (var entry in _copyButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                    selectedId = entry.Key;
            }
            foreach (var entry in _retryButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                {
                    selectedId = entry.Key;
                    selectedRetry = true;
                }
            }

            bool hasExistingRows = content.childCount > 0;
            float scrollPosition = hasExistingRows && scroll != null ? scroll.verticalNormalizedPosition : 1f;
            _copyButtons.Clear();
            _retryButtons.Clear();

            for (int i = content.childCount - 1; i >= 0; i--)
            {
                GameObject child = content.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(child);
                else
                    UnityEngine.Object.DestroyImmediate(child);
            }

            FeedbackHistoryCardBuilder.Populate(
                coroutineHost,
                content,
                configuration,
                theme,
                language,
                localFailure,
                _copyButtons,
                _retryButtons,
                onRetryTriggered);

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            if (scroll != null)
                scroll.verticalNormalizedPosition = scrollPosition;

            if (selectedId != null && eventSystem != null)
            {
                Button target = null;
                if (selectedRetry)
                    _retryButtons.TryGetValue(selectedId, out target);
                if (target == null || !target.IsInteractable())
                    _copyButtons.TryGetValue(selectedId, out target);

                GameObject nextSelected = target != null ? target.gameObject : fallbackSelection;
                if (nextSelected != null)
                    eventSystem.SetSelectedGameObject(nextSelected);
            }
        }
    }
}
