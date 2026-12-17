using UnityEngine;
using UnityEngine.InputSystem;

namespace ZeroEngine.Input
{
    /// <summary>
    /// Smoothly rotates and optionally shifts a transform based on normalized screen-space mouse coordinates.
    /// Uses unscaledDeltaTime so menu/background parallax continues smoothly when gameplay is paused.
    /// </summary>
    public class PointerParallaxFollow : MonoBehaviour
    {
        [Header("Rotation Range (deg)")]
        [SerializeField] private float yawRange = 1f;
        [SerializeField] private float pitchRange = 1f;

        [Header("Position Parallax (optional)")]
        [SerializeField] private Vector2 positionOffset = new(0.15f, 0.1f);
        [SerializeField] private bool usePositionParallax;

        [Header("Smoothing")]
        [SerializeField] private float followSpeed = 2f;

        private Vector2 _percent;
        private Quaternion _defaultRot;
        private Vector3 _defaultPos;
        private bool _baselineCaptured;

        private void Awake()
        {
            CaptureBaseline();
        }

        private void OnEnable()
        {
            if (!_baselineCaptured)
                CaptureBaseline();
        }

        private void OnDisable()
        {
            _percent = Vector2.zero;
        }

        public void CaptureBaseline()
        {
            _defaultRot = transform.localRotation;
            _defaultPos = transform.localPosition;
            _baselineCaptured = true;
        }

        private void Update()
        {
            var mouse = Mouse.current is { added: true, enabled: true } activeMouse ? activeMouse : null;
            if (mouse != null)
            {
                Vector2 mousePos = mouse.position.ReadValue();
                var screenSize = new Vector2(Mathf.Max(1, Screen.width), Mathf.Max(1, Screen.height));

                bool inWindow = Application.isFocused &&
                                mousePos.x >= 0f && mousePos.x <= screenSize.x &&
                                mousePos.y >= 0f && mousePos.y <= screenSize.y;

                _percent = inWindow
                    ? new Vector2((mousePos.x / screenSize.x - 0.5f) * 2f, (mousePos.y / screenSize.y - 0.5f) * 2f)
                    : Vector2.zero;
            }
            else
            {
                _percent = Vector2.zero;
            }

            float targetYaw = -_percent.x * yawRange;
            float targetPitch = _percent.y * pitchRange;

            Quaternion targetRot = _defaultRot * Quaternion.Euler(targetPitch, targetYaw, 0f);

            float dt = Time.unscaledDeltaTime;
            transform.localRotation = Quaternion.Slerp(transform.localRotation, targetRot, dt * followSpeed);
            if (usePositionParallax)
            {
                Vector3 targetPos = _defaultPos + new Vector3(-_percent.x * positionOffset.x, _percent.y * positionOffset.y, 0f);
                transform.localPosition = Vector3.Lerp(transform.localPosition, targetPos, dt * followSpeed);
            }
        }
    }
}
