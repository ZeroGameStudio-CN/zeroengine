using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Tweening;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace ZeroEngine.Utils
{
    public static class UIUtils
    {
        #region CanvasGroup & Layout

        public static void ShowCanvasGroup(CanvasGroup canvasGroup, float duration = 0.3f, ZeroEase ease = ZeroEase.OutQuad, bool interactable = true)
        {
            if (canvasGroup == null) return;
            canvasGroup.ZeroKillTweens();
            canvasGroup.gameObject.SetActive(true);
            canvasGroup.interactable = interactable;
            canvasGroup.blocksRaycasts = interactable;

            if (duration > 0f)
            {
                canvasGroup.ZeroFade(1f, duration).SetEase(ease).SetUpdate(true);
            }
            else
            {
                canvasGroup.alpha = 1f;
            }
        }

        public static void HideCanvasGroup(CanvasGroup canvasGroup, float duration = 0.3f, ZeroEase ease = ZeroEase.InQuad)
        {
            if (canvasGroup == null) return;
            canvasGroup.ZeroKillTweens();
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;

            if (duration > 0f)
            {
                canvasGroup.ZeroFade(0f, duration)
                    .SetEase(ease)
                    .SetUpdate(true)
                    .OnComplete(() =>
                    {
                        if (canvasGroup != null)
                            canvasGroup.gameObject.SetActive(false);
                    });
            }
            else
            {
                canvasGroup.alpha = 0f;
                canvasGroup.gameObject.SetActive(false);
            }
        }

        public static void InitCanvasGroup(CanvasGroup canvasGroup)
        {
            if (canvasGroup == null) return;
            canvasGroup.ZeroKillTweens();
            canvasGroup.alpha = 0f;
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;
            canvasGroup.gameObject.SetActive(false);
        }

        public static void ClearChild(Transform parent)
        {
            if (parent == null) return;
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                Object.Destroy(parent.GetChild(i).gameObject);
            }
        }

        #endregion

        #region Raycast & Input

        public static bool IsPointerOverUI()
        {
            if (EventSystem.current == null) return false;
            
#if ENABLE_INPUT_SYSTEM
             var pos = Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
             var pos = (Vector2)Input.mousePosition;
#endif
            var eventData = new PointerEventData(EventSystem.current) { position = pos };
            var results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(eventData, results);
            return results.Count > 0;
        }

        #endregion

        #region Positioning & Tooltip

        // Align tooltip to UI Element
        public static void SetTooltipPosition(Canvas canvas, RectTransform tooltipContent, RectTransform canvasRect, RectTransform targetUI)
        {
            var local = UIRectToCanvasLocal(canvas, canvasRect, targetUI);
            PlaceConfined(tooltipContent, canvasRect, local);
        }

        // Align tooltip to Mouse Position
        public static void SetTooltipPositionToMouse(Canvas canvas, RectTransform tooltipContent, RectTransform canvasRect)
        {
            var uiCam = UICamOf(canvas);
#if ENABLE_INPUT_SYSTEM
             var pos = Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
             var pos = (Vector2)Input.mousePosition;
#endif
            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, pos, uiCam, out var local);
            PlaceConfined(tooltipContent, canvasRect, local);
        }

        private static Vector2 UIRectToCanvasLocal(Canvas dstCanvas, RectTransform dstCanvasRect, RectTransform srcUI)
        {
            var srcCanvas = srcUI ? srcUI.GetComponentInParent<Canvas>() : null;
            var srcCam = UICamOf(srcCanvas ? srcCanvas : dstCanvas);
            var dstCam = UICamOf(dstCanvas);

            var p = new Vector2(0.5f, 0.5f);
            var localOfSrc = new Vector3((p.x - srcUI.pivot.x) * srcUI.rect.width, (p.y - srcUI.pivot.y) * srcUI.rect.height, 0f);

            var world = srcUI.TransformPoint(localOfSrc);
            var screen = RectTransformUtility.WorldToScreenPoint(srcCam, world);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(dstCanvasRect, screen, dstCam, out var local);
            return local;
        }

        private static void PlaceConfined(RectTransform content, RectTransform canvasRect, Vector2 localCanvasPos)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            Canvas.ForceUpdateCanvases();

            var clamped = ClampInsideParent(localCanvasPos, content, canvasRect);

            if (content.parent is RectTransform container)
                container.anchoredPosition = clamped; // Assuming container is the one moving, or content itself
            else
                content.anchoredPosition = clamped;
        }

        private static Vector3 ClampInsideParent(Vector3 desired, RectTransform win, RectTransform parent)
        {
            Vector2 pivot = win.pivot;
            Vector2 size = win.rect.size;
            Rect parentRect = parent.rect;
            Vector2 parentHalf = parentRect.size * 0.5f;

            float toLeft = size.x * pivot.x;
            float toRight = size.x * (1f - pivot.x);
            float toBottom = size.y * pivot.y;
            float toTop = size.y * (1f - pivot.y);

            float minX = -parentHalf.x + toLeft;
            float maxX = parentHalf.x - toRight;
            float minY = -parentHalf.y + toBottom;
            float maxY = parentHalf.y - toTop;

            float x = Mathf.Clamp(desired.x, minX, maxX);
            float y = Mathf.Clamp(desired.y, minY, maxY);

            return new Vector3(x, y, desired.z);
        }

        private static Camera UICamOf(Canvas c)
        {
            return c && c.renderMode == RenderMode.ScreenSpaceOverlay ? null : c ? c.worldCamera : null;
        }

        #endregion
    }
}
