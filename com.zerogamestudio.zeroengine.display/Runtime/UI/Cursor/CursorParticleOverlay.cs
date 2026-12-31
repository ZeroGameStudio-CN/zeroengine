using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Zero-GC, non-blocking ScreenSpaceOverlay uGUI particle trail &amp; click-burst presenter for custom cursors.
    /// Supports custom pixel sprites, velocity-modulated emission density, gentle idle sparkle, and radial click bursts.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CursorParticleOverlay : MonoBehaviour, ICursorParticlePresenter
    {
        public const int DefaultPoolSize = 64;
        public const int OverlaySortingOrder = 32000;
        public static readonly Vector2 DefaultReferenceResolution = new Vector2(1920f, 1080f);
        private const float MinimumEffectiveSpawnInterval = 0.012f;
        private const float StationaryPixelThreshold = 1.5f;
        private const float ReferenceFastSpeedPxPerSec = 900f;
        private const float VelocityDragPerSecond = 2.2f;
        private const float MaxPointerCarrySpeed = 320f;

        private ParticleView[] _particles;
        private Canvas _overlayCanvas;
        private RectTransform _overlayRect;
        private CursorParticleProfile _profile;
        private Sprite _spriteOverride;
        private int _nextParticleIndex;
        private float _spawnCooldown;
        private bool _hasPreviousPosition;
        private Vector2 _previousScreenPosition;
        private bool _hasPreviousLocalPosition;
        private Vector2 _previousLocalPosition;
        private uint _randomState = 0x9e3779b9u;
        private bool _isPlaying;

        /// <summary>
        /// Host-injected pointer input delegate (for example wrapping Unity InputSystem Mouse.current).
        /// Falls back to legacy Input when ENABLE_LEGACY_INPUT_MANAGER is active.
        /// </summary>
        public Func<CursorPointerSample> PointerSampleProvider { get; set; }

        public bool IsPlaying => _isPlaying;
        public Sprite ActiveSprite => _spriteOverride;
        public int PoolCapacity => _particles?.Length ?? 0;

        public int ActiveParticleCount
        {
            get
            {
                if (_particles == null) return 0;
                int count = 0;
                for (int i = 0; i < _particles.Length; i++)
                {
                    if (_particles[i] != null && _particles[i].Image != null && _particles[i].Image.enabled)
                        count++;
                }
                return count;
            }
        }

        public void Play(CursorParticleProfile profile, Sprite spriteOverride = null)
        {
            if (profile == null || !profile.Enabled)
            {
                Stop();
                return;
            }

            EnsureOverlay(DefaultPoolSize);
            bool sameProfile = _isPlaying && ReferenceEquals(_profile, profile);
            bool spriteChanged = _spriteOverride != spriteOverride;

            _profile = profile;
            _spriteOverride = spriteOverride;
            _isPlaying = true;
            enabled = true;
            _overlayCanvas.gameObject.SetActive(true);

            if (sameProfile)
            {
                if (spriteChanged)
                    ApplySpriteToExistingParticles(spriteOverride);
                return;
            }

            _spawnCooldown = 0f;
            _hasPreviousPosition = false;
            _hasPreviousLocalPosition = false;
            ClearParticles();
        }

        public void Stop()
        {
            _isPlaying = false;
            _profile = null;
            _spriteOverride = null;
            _spawnCooldown = 0f;
            _hasPreviousPosition = false;
            _hasPreviousLocalPosition = false;
            ClearParticles();
            if (_overlayCanvas != null)
                _overlayCanvas.gameObject.SetActive(false);
            enabled = false;
        }

        public void TriggerClickBurst(Vector2 screenPosition)
        {
            if (!_isPlaying || _profile == null || !_profile.Enabled || _overlayRect == null || !IsFinite(screenPosition))
                return;

            int burstCount = Mathf.Clamp(_profile.ClickBurstCount, 0, 12);
            if (burstCount <= 0)
                return;

            if (!TryScreenToOverlayLocal(screenPosition, out Vector2 localPosition))
                return;

            float baseAngle = Next01() * Mathf.PI * 2f;
            float angleStep = (Mathf.PI * 2f) / burstCount;
            float speedBase = Mathf.Max(20f, _profile.ClickBurstSpeed);

            for (int i = 0; i < burstCount; i++)
            {
                float angle = baseAngle + angleStep * i + Mathf.Lerp(-0.25f, 0.25f, Next01());
                float speed = speedBase * Mathf.Lerp(0.65f, 1.25f, Next01());
                Vector2 velocity = new Vector2(Mathf.Cos(angle) * speed, Mathf.Sin(angle) * speed);
                Color color = Color.Lerp(_profile.BurstAccentColor, _profile.SecondaryColor, Next01() * 0.5f);
                EmitSingle(localPosition, _profile, velocityOverride: velocity, colorOverride: color, sizeScale: 1.15f);
            }
        }

        private void LateUpdate()
        {
            if (!_isPlaying || _profile == null || !_profile.Enabled || _overlayCanvas == null)
                return;

            CursorPointerSample sample = SamplePointer();
            Step(Time.unscaledDeltaTime, sample, Application.isFocused);
        }

        /// <summary>
        /// Deterministic simulation step callable directly from EditMode tests or custom host loops.
        /// </summary>
        public void Step(float unscaledDeltaTime, CursorPointerSample pointerSample, bool applicationFocused = true)
        {
            if (!_isPlaying || _profile == null || !_profile.Enabled || _overlayCanvas == null)
                return;

            if (float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime) || unscaledDeltaTime < 0f)
                return;

            UpdateParticles(unscaledDeltaTime);

            if (!applicationFocused || !pointerSample.IsAvailable || !IsScreenPositionWithinBounds(pointerSample.ScreenPosition))
            {
                _hasPreviousPosition = false;
                _hasPreviousLocalPosition = false;
                return;
            }

            Vector2 screenPos = pointerSample.ScreenPosition;
            if (pointerSample.PrimaryPressedThisFrame)
                TriggerClickBurst(screenPos);

            float moveDistance = _hasPreviousPosition ? Vector2.Distance(screenPos, _previousScreenPosition) : 0f;
            _previousScreenPosition = screenPos;
            _hasPreviousPosition = true;

            bool isStationary = moveDistance < StationaryPixelThreshold;
            if (!TryScreenToOverlayLocal(screenPos, out Vector2 localPosition))
                return;

            Vector2 pointerVelocity = UpdatePointerVelocity(localPosition, isStationary, unscaledDeltaTime);
            if (isStationary && _profile.IdleSpawnMultiplier <= 0.0001f)
                return;

            float effectiveInterval = ComputeEffectiveSpawnInterval(_profile, moveDistance, unscaledDeltaTime, isStationary);
            _spawnCooldown -= unscaledDeltaTime;
            if (_spawnCooldown > 0f)
                return;

            float dustMix = Next01() < 0.30f ? Mathf.Lerp(0.56f, 0.76f, Next01()) : Mathf.Lerp(0.90f, 1.14f, Next01());
            float trailScale = (isStationary ? 0.80f : 1f) * dustMix;
            EmitSingle(localPosition, _profile, velocityOverride: null, colorOverride: null, sizeScale: trailScale, pointerVelocity: pointerVelocity);
            _spawnCooldown = effectiveInterval;
        }

        private static bool IsScreenPositionWithinBounds(Vector2 screenPos)
        {
            if (!IsFinite(screenPos))
                return false;
            if (Screen.width <= 0 || Screen.height <= 0)
                return true;
            return screenPos.x >= 0f && screenPos.x <= Screen.width && screenPos.y >= 0f && screenPos.y <= Screen.height;
        }

        private static bool IsFinite(Vector2 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) && !float.IsNaN(value.y) && !float.IsInfinity(value.y);

        private Vector2 UpdatePointerVelocity(Vector2 localPosition, bool isStationary, float unscaledDeltaTime)
        {
            Vector2 velocity = Vector2.zero;
            if (_hasPreviousLocalPosition && !isStationary && unscaledDeltaTime > 0.0001f)
                velocity = Vector2.ClampMagnitude((localPosition - _previousLocalPosition) / unscaledDeltaTime, MaxPointerCarrySpeed);
            _previousLocalPosition = localPosition;
            _hasPreviousLocalPosition = true;
            return velocity;
        }

        public static float ComputeEffectiveSpawnInterval(
            CursorParticleProfile profile,
            float moveDistancePx,
            float deltaTime,
            bool isStationary)
        {
            float baseInterval = Mathf.Max(MinimumEffectiveSpawnInterval, profile.SpawnInterval);
            if (isStationary)
            {
                float idleMul = Mathf.Clamp(profile.IdleSpawnMultiplier, 0.05f, 1f);
                return baseInterval / idleMul;
            }

            float speed = deltaTime > 0.0001f ? moveDistancePx / deltaTime : 0f;
            float speedT = Mathf.Clamp01(speed / ReferenceFastSpeedPxPerSec);
            float rateMultiplier = 1f + speedT * Mathf.Max(0f, profile.SpeedEmissionBoost);
            return Mathf.Max(MinimumEffectiveSpawnInterval, baseInterval / rateMultiplier);
        }

        private CursorPointerSample SamplePointer()
        {
            if (PointerSampleProvider != null)
                return PointerSampleProvider();

#if ENABLE_LEGACY_INPUT_MANAGER
            return new CursorPointerSample(
                true,
                Input.mousePosition,
                Input.GetMouseButtonDown(0),
                Input.GetMouseButton(0));
#else
            return default;
#endif
        }

        private bool TryScreenToOverlayLocal(Vector2 screenPosition, out Vector2 localPosition)
        {
            if (_overlayRect == null)
            {
                localPosition = Vector2.zero;
                return false;
            }

            return RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _overlayRect,
                screenPosition,
                null,
                out localPosition);
        }

        private void EnsureOverlay(int poolSize)
        {
            if (_overlayCanvas != null)
                return;

            var overlayObject = new GameObject(
                "CursorParticleOverlay",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(CanvasGroup));
            overlayObject.transform.SetParent(transform, false);

            _overlayRect = (RectTransform)overlayObject.transform;
            _overlayCanvas = overlayObject.GetComponent<Canvas>();
            _overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _overlayCanvas.sortingOrder = OverlaySortingOrder;

            CanvasScaler scaler = overlayObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = DefaultReferenceResolution;
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            CanvasGroup canvasGroup = overlayObject.GetComponent<CanvasGroup>();
            canvasGroup.blocksRaycasts = false;
            canvasGroup.interactable = false;

            _particles = new ParticleView[Mathf.Clamp(poolSize, 16, 64)];
            for (int i = 0; i < _particles.Length; i++)
            {
                var particleObject = new GameObject(
                    $"CursorParticle_{i}",
                    typeof(RectTransform),
                    typeof(CanvasRenderer),
                    typeof(Image));
                particleObject.transform.SetParent(_overlayRect, false);

                var particleRect = (RectTransform)particleObject.transform;
                particleRect.anchorMin = new Vector2(0.5f, 0.5f);
                particleRect.anchorMax = new Vector2(0.5f, 0.5f);
                particleRect.pivot = new Vector2(0.5f, 0.5f);

                Image image = particleObject.GetComponent<Image>();
                image.raycastTarget = false;
                image.preserveAspect = true;
                image.enabled = false;

                _particles[i] = new ParticleView(particleRect, image);
            }
        }

        private void ApplySpriteToExistingParticles(Sprite sprite)
        {
            if (_particles == null) return;
            for (int i = 0; i < _particles.Length; i++)
            {
                if (_particles[i]?.Image != null)
                    _particles[i].Image.sprite = sprite;
            }
        }

        private void EmitSingle(
            Vector2 cursorPosition,
            CursorParticleProfile profile,
            Vector2? velocityOverride,
            Color? colorOverride,
            float sizeScale,
            Vector2 pointerVelocity = default)
        {
            if (_particles == null || _particles.Length == 0)
                return;

            ParticleView particle = _particles[_nextParticleIndex];
            _nextParticleIndex = (_nextParticleIndex + 1) % _particles.Length;

            float size = Mathf.Lerp(profile.MinSize, profile.MaxSize, Next01()) * sizeScale;
            float scatterAngle = Next01() * Mathf.PI * 2f;
            float scatterRadius = Mathf.Sqrt(Next01()) * profile.Jitter;
            particle.Position = cursorPosition + profile.Offset + new Vector2(
                Mathf.Cos(scatterAngle) * scatterRadius,
                Mathf.Sin(scatterAngle) * scatterRadius);

            if (velocityOverride.HasValue)
            {
                particle.Velocity = velocityOverride.Value;
            }
            else
            {
                Vector2 baseVel = new Vector2(
                    Mathf.Lerp(profile.MinVelocity.x, profile.MaxVelocity.x, Next01()),
                    Mathf.Lerp(profile.MinVelocity.y, profile.MaxVelocity.y, Next01()));
                float wakeFactor = profile.AlignToVelocity ? 0.22f : -0.10f;
                particle.Velocity = baseVel + pointerVelocity * wakeFactor;
            }
            particle.Gravity = profile.Gravity;
            particle.Drift = profile.Drift;
            particle.Phase = Next01() * Mathf.PI * 2f;
            particle.Age = 0f;
            particle.Lifetime = profile.Lifetime * Mathf.Lerp(0.85f, 1.15f, Next01());
            particle.StartSize = size;
            particle.EndSize = size * profile.EndSizeMultiplier;
            particle.HeightMultiplier = profile.HeightMultiplier;
            particle.Color = colorOverride ?? Color.Lerp(profile.PrimaryColor, profile.SecondaryColor, Next01());
            particle.AlignToVelocity = profile.AlignToVelocity;

            if (profile.AlignToVelocity && particle.Velocity.sqrMagnitude > 0.01f)
            {
                particle.Rotation = Mathf.Atan2(particle.Velocity.y, particle.Velocity.x) * Mathf.Rad2Deg;
                particle.RotationSpeed = 0f;
            }
            else
            {
                particle.Rotation = profile.StartRotation +
                                    Mathf.Lerp(-profile.RotationJitter, profile.RotationJitter, Next01());
                particle.RotationSpeed = Mathf.Lerp(-profile.MaxRotationSpeed, profile.MaxRotationSpeed, Next01());
            }

            particle.FadeInFraction = profile.FadeInFraction;
            particle.Image.sprite = _spriteOverride;
            particle.Image.enabled = true;
            particle.Rect.anchoredPosition = particle.Position;
            particle.Rect.sizeDelta = new Vector2(size, size * particle.HeightMultiplier);
            particle.Rect.localRotation = Quaternion.Euler(0f, 0f, particle.Rotation);

            Color initialColor = particle.Color;
            initialColor.a = profile.FadeInFraction <= 0f ? particle.Color.a : 0f;
            particle.Image.color = initialColor;
        }

        private void UpdateParticles(float deltaTime)
        {
            if (_particles == null) return;
            for (int i = 0; i < _particles.Length; i++)
            {
                ParticleView particle = _particles[i];
                if (particle == null || particle.Image == null || !particle.Image.enabled)
                    continue;

                particle.Age += deltaTime;
                if (particle.Age >= particle.Lifetime)
                {
                    particle.Image.enabled = false;
                    continue;
                }

                float normalizedAge = particle.Age / particle.Lifetime;
                float drag = Mathf.Exp(-VelocityDragPerSecond * deltaTime);
                particle.Velocity *= drag;
                particle.Velocity.y += particle.Gravity * deltaTime;
                particle.Position += particle.Velocity * deltaTime;
                particle.Position.x +=
                    Mathf.Sin(normalizedAge * Mathf.PI * 2f + particle.Phase) * particle.Drift * deltaTime;

                if (particle.AlignToVelocity && particle.Velocity.sqrMagnitude > 0.01f)
                    particle.Rotation = Mathf.Atan2(particle.Velocity.y, particle.Velocity.x) * Mathf.Rad2Deg;
                else
                    particle.Rotation += particle.RotationSpeed * deltaTime;

                float size = Mathf.Lerp(particle.StartSize, particle.EndSize, normalizedAge * normalizedAge);
                float fadeIn = particle.FadeInFraction <= 0f
                    ? 1f
                    : Mathf.SmoothStep(0f, 1f, normalizedAge / particle.FadeInFraction);
                float fadeOut = 1f - Mathf.SmoothStep(0.45f, 1f, normalizedAge);
                Color color = particle.Color;
                color.a *= fadeIn * fadeOut;

                particle.Rect.anchoredPosition = particle.Position;
                particle.Rect.sizeDelta = new Vector2(size, size * particle.HeightMultiplier);
                particle.Rect.localRotation = Quaternion.Euler(0f, 0f, particle.Rotation);
                particle.Image.color = color;
            }
        }

        private void ClearParticles()
        {
            if (_particles == null) return;
            for (int i = 0; i < _particles.Length; i++)
            {
                if (_particles[i]?.Image != null)
                    _particles[i].Image.enabled = false;
            }
            _nextParticleIndex = 0;
        }

        private float Next01()
        {
            _randomState ^= _randomState << 13;
            _randomState ^= _randomState >> 17;
            _randomState ^= _randomState << 5;
            return (_randomState & 0x00ffffffu) / 16777215f;
        }

        private sealed class ParticleView
        {
            internal ParticleView(RectTransform rect, Image image)
            {
                Rect = rect;
                Image = image;
            }

            internal readonly RectTransform Rect;
            internal readonly Image Image;
            internal Vector2 Position;
            internal Vector2 Velocity;
            internal Color Color;
            internal float Gravity;
            internal float Drift;
            internal float Phase;
            internal float Age;
            internal float Lifetime;
            internal float StartSize;
            internal float EndSize;
            internal float HeightMultiplier;
            internal float Rotation;
            internal float RotationSpeed;
            internal float FadeInFraction;
            internal bool AlignToVelocity;
        }
    }
}
