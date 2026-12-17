using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>
    /// General UI card tilt effect driven by EventSystem pointer events and optional unscaled idle breathing.
    /// Zero Odin or InputSystem dependency; works cleanly in ScreenSpaceOverlay and Camera canvases.
    /// </summary>
    public class UITiltEffect : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerMoveHandler
    {
        public enum TiltMode
        {
            Full,
            VerticalOnly,
            VerticalOneWay
        }

        [Header("Target")]
        [SerializeField] private RectTransform target;
        [SerializeField] private Camera uiCamera;

        [Header("Mode")]
        [SerializeField] private TiltMode mode = TiltMode.Full;

        [Header("Tilt")]
        [SerializeField] private float maxTilt = 10f;
        [SerializeField] private float manualTiltAmount = 10f;
        [SerializeField] private float autoTiltAmount = 5f;
        [SerializeField] private float tiltSpeed = 5f;

        [Header("Auto Wave")]
        [SerializeField] private bool enableAutoWave = true;

        private int currentIndex;
        private bool isHovering;
        private bool hasPointerPosition;
        private Vector2 pointerPosition;
        private Quaternion baseLocalRotation = Quaternion.identity;
        private bool hasBaseRotation;
        private Camera serializedCamera;

        private void Awake()
        {
            serializedCamera = uiCamera;
            RefreshContext();
            if (target != null)
            {
                baseLocalRotation = target.localRotation;
                hasBaseRotation = true;
            }
        }

        private void OnEnable()
        {
            RefreshContext();
            if (target != null && !hasBaseRotation)
            {
                baseLocalRotation = target.localRotation;
                hasBaseRotation = true;
            }
        }

        private void OnDisable()
        {
            isHovering = false;
            hasPointerPosition = false;
            if (target != null && hasBaseRotation)
                target.localRotation = baseLocalRotation;
        }

        private void RefreshContext()
        {
            if (target == null)
                target = transform as RectTransform;

            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                uiCamera = null;
            }
            else if (serializedCamera != null)
            {
                uiCamera = serializedCamera;
            }
            else
            {
                uiCamera = canvas != null && canvas.worldCamera != null
                    ? canvas.worldCamera
                    : Camera.main;
            }

            currentIndex = transform.GetSiblingIndex();
        }

        private void Update()
        {
            ApplyTilt();
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            isHovering = true;
            CapturePointer(eventData);
        }

        public void OnPointerMove(PointerEventData eventData)
        {
            CapturePointer(eventData);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            isHovering = false;
        }

        public void SetHover(bool hovering)
        {
            isHovering = hovering;
        }

        public void SetPointerPosition(Vector2 screenPosition)
        {
            pointerPosition = screenPosition;
            hasPointerPosition = true;
        }

        private void CapturePointer(PointerEventData eventData)
        {
            if (eventData == null)
                return;

            pointerPosition = eventData.position;
            hasPointerPosition = true;
            if (eventData.enterEventCamera != null)
                uiCamera = eventData.enterEventCamera;
        }

        private void ApplyTilt()
        {
            if (target == null)
                return;

            float waveOffset = currentIndex * 0.5f;
            float targetTiltX;
            float targetTiltY;

            if (isHovering && hasPointerPosition)
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    target,
                    pointerPosition,
                    uiCamera,
                    out var localPointer);

                var offset = new Vector2(localPointer.x, localPointer.y);
                float maxDistance = target.rect.size.magnitude * 0.5f;
                float currentDistance = offset.magnitude;
                float distanceRatio = maxDistance > 0f
                    ? Mathf.Clamp01(currentDistance / maxDistance)
                    : 0f;

                var baseX = Mathf.Clamp(offset.y * manualTiltAmount * distanceRatio, -maxTilt, maxTilt);
                var baseY = Mathf.Clamp(-offset.x * manualTiltAmount * distanceRatio, -maxTilt, maxTilt);

                switch (mode)
                {
                    case TiltMode.Full:
                        targetTiltX = baseX;
                        targetTiltY = baseY;
                        break;

                    case TiltMode.VerticalOnly:
                        targetTiltX = baseX;
                        targetTiltY = 0f;
                        break;

                    case TiltMode.VerticalOneWay:
                    {
                        float halfH = target.rect.height * 0.5f;
                        float tY = halfH > 0f ? Mathf.InverseLerp(-halfH, halfH, localPointer.y) : 0f;
                        float pressTilt = manualTiltAmount * tY * distanceRatio;
                        targetTiltX = Mathf.Clamp(pressTilt, 0f, maxTilt);
                        targetTiltY = 0f;
                        break;
                    }

                    default:
                        targetTiltX = baseX;
                        targetTiltY = baseY;
                        break;
                }
            }
            else if (enableAutoWave)
            {
                float t = Time.unscaledTime + waveOffset;
                var waveX = Mathf.Sin(t) * autoTiltAmount;
                var waveY = Mathf.Cos(t) * autoTiltAmount;

                switch (mode)
                {
                    case TiltMode.Full:
                        targetTiltX = waveX;
                        targetTiltY = waveY;
                        break;

                    case TiltMode.VerticalOnly:
                        targetTiltX = waveX;
                        targetTiltY = 0f;
                        break;

                    case TiltMode.VerticalOneWay:
                    {
                        float sin01 = Mathf.Sin(t) * 0.5f + 0.5f;
                        float pressTilt = autoTiltAmount * sin01;
                        targetTiltX = Mathf.Clamp(pressTilt, 0f, maxTilt);
                        targetTiltY = 0f;
                        break;
                    }

                    default:
                        targetTiltX = waveX;
                        targetTiltY = waveY;
                        break;
                }
            }
            else
            {
                targetTiltX = 0f;
                targetTiltY = 0f;
            }

            var targetRot = baseLocalRotation * Quaternion.Euler(targetTiltX, targetTiltY, 0f);
            target.localRotation = Quaternion.Lerp(
                target.localRotation,
                targetRot,
                tiltSpeed * Time.unscaledDeltaTime);
        }
    }
}
