using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Zero-GC, single-draw-call ScreenSpaceOverlay uGUI particle trail &amp; click-burst presenter for custom cursors.
    /// Renders all pooled particles through one <see cref="MaskableGraphic"/> (0 child GameObjects/Images) with identical
    /// pixel-crisp sprite visuals, velocity-modulated emission density, idle sparkle, and radial click bursts.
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

        private ParticleSlot[] _particles;
        private int _activeCount;
        private Canvas _overlayCanvas;
        private RectTransform _overlayRect;
        private CursorParticleBatchGraphic _batchGraphic;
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

        internal bool DrivenByHost { get; set; }
        public Func<CursorPointerSample> PointerSampleProvider { get; set; }
        public bool IsPlaying => _isPlaying;
        public Sprite ActiveSprite => _spriteOverride;
        public int PoolCapacity => _particles?.Length ?? 0;
        public int ActiveParticleCount => _activeCount;

        public void Play(CursorParticleProfile profile, Sprite spriteOverride = null)
        {
            if (profile == null || !profile.Enabled) { Stop(); return; }
            EnsureOverlay(DefaultPoolSize);
            bool sameProfile = _isPlaying && ReferenceEquals(_profile, profile);
            bool spriteChanged = _spriteOverride != spriteOverride;

            _profile = profile;
            _spriteOverride = spriteOverride;
            _isPlaying = true;
            enabled = !DrivenByHost;
            _overlayCanvas.gameObject.SetActive(true);
            _batchGraphic.SetSprite(spriteOverride);

            if (sameProfile)
            {
                if (spriteChanged && _activeCount > 0) _batchGraphic.MarkMeshDirty();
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
            if (_batchGraphic != null) _batchGraphic.SetSprite(null);
            if (_overlayCanvas != null) _overlayCanvas.gameObject.SetActive(false);
            enabled = false;
        }

        public void TriggerClickBurst(Vector2 screenPosition)
        {
            if (!_isPlaying || _profile == null || !_profile.Enabled || _overlayRect == null || !IsFinite(screenPosition))
                return;

            int burstCount = Mathf.Clamp(_profile.ClickBurstCount, 0, 12);
            if (burstCount <= 0 || !TryScreenToOverlayLocal(screenPosition, out Vector2 localPosition))
                return;

            float baseAngle = Next01() * Mathf.PI * 2f;
            float angleStep = (Mathf.PI * 2f) / burstCount;
            float speedBase = Mathf.Max(20f, _profile.ClickBurstSpeed);
            for (int i = 0; i < burstCount; i++)
            {
                float angle = baseAngle + angleStep * i + Mathf.Lerp(-0.25f, 0.25f, Next01());
                float speed = speedBase * Mathf.Lerp(0.65f, 1.25f, Next01());
                Color color = Color.Lerp(_profile.BurstAccentColor, _profile.SecondaryColor, Next01() * 0.5f);
                EmitSingle(localPosition, _profile, new Vector2(Mathf.Cos(angle) * speed, Mathf.Sin(angle) * speed), color, 1.15f);
            }
            if (_activeCount > 0 && _batchGraphic != null) _batchGraphic.MarkMeshDirty();
        }

        private void LateUpdate()
        {
            if (DrivenByHost || !_isPlaying || _profile == null || !_profile.Enabled || _overlayCanvas == null)
                return;
            Step(Time.unscaledDeltaTime, SamplePointer(), Application.isFocused);
        }

        public void Step(float unscaledDeltaTime, CursorPointerSample pointerSample, bool applicationFocused = true)
        {
            if (!_isPlaying || _profile == null || !_profile.Enabled || _overlayCanvas == null)
                return;
            if (float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime) || unscaledDeltaTime < 0f)
                return;

            bool meshDirty = UpdateParticles(unscaledDeltaTime);
            if (!applicationFocused || !pointerSample.IsAvailable || !IsScreenPositionWithinBounds(pointerSample.ScreenPosition))
            {
                _hasPreviousPosition = false;
                _hasPreviousLocalPosition = false;
                if (meshDirty && _batchGraphic != null) _batchGraphic.MarkMeshDirty();
                return;
            }

            if (StepPointerEmission(unscaledDeltaTime, pointerSample))
                meshDirty = true;

            if (meshDirty && _batchGraphic != null)
                _batchGraphic.MarkMeshDirty();
        }

        private bool StepPointerEmission(float unscaledDeltaTime, CursorPointerSample pointerSample)
        {
            bool emitted = false;
            Vector2 screenPos = pointerSample.ScreenPosition;
            if (pointerSample.PrimaryPressedThisFrame) { TriggerClickBurst(screenPos); emitted = true; }

            float moveDistance = _hasPreviousPosition ? Vector2.Distance(screenPos, _previousScreenPosition) : 0f;
            _previousScreenPosition = screenPos;
            _hasPreviousPosition = true;

            bool isStationary = moveDistance < StationaryPixelThreshold;
            if (!TryScreenToOverlayLocal(screenPos, out Vector2 localPosition))
                return emitted;

            Vector2 pointerVelocity = UpdatePointerVelocity(localPosition, isStationary, unscaledDeltaTime);
            if (isStationary && _profile.IdleSpawnMultiplier <= 0.0001f)
                return emitted;

            float effectiveInterval = ComputeEffectiveSpawnInterval(_profile, moveDistance, unscaledDeltaTime, isStationary);
            _spawnCooldown -= unscaledDeltaTime;
            if (_spawnCooldown > 0f)
                return emitted;

            float dustMix = Next01() < 0.30f ? Mathf.Lerp(0.56f, 0.76f, Next01()) : Mathf.Lerp(0.90f, 1.14f, Next01());
            EmitSingle(localPosition, _profile, null, null, (isStationary ? 0.80f : 1f) * dustMix, pointerVelocity);
            _spawnCooldown = effectiveInterval;
            return true;
        }

        private static bool IsScreenPositionWithinBounds(Vector2 screenPos) =>
            IsFinite(screenPos) && (Screen.width <= 0 || Screen.height <= 0 || (screenPos.x >= 0f && screenPos.x <= Screen.width && screenPos.y >= 0f && screenPos.y <= Screen.height));

        private static bool IsFinite(Vector2 v) => !float.IsNaN(v.x) && !float.IsInfinity(v.x) && !float.IsNaN(v.y) && !float.IsInfinity(v.y);

        private Vector2 UpdatePointerVelocity(Vector2 localPosition, bool isStationary, float unscaledDeltaTime)
        {
            Vector2 velocity = Vector2.zero;
            if (_hasPreviousLocalPosition && !isStationary && unscaledDeltaTime > 0.0001f)
                velocity = Vector2.ClampMagnitude((localPosition - _previousLocalPosition) / unscaledDeltaTime, MaxPointerCarrySpeed);
            _previousLocalPosition = localPosition;
            _hasPreviousLocalPosition = true;
            return velocity;
        }

        public static float ComputeEffectiveSpawnInterval(CursorParticleProfile profile, float moveDistancePx, float deltaTime, bool isStationary)
        {
            float baseInterval = Mathf.Max(MinimumEffectiveSpawnInterval, profile.SpawnInterval);
            if (isStationary) return baseInterval / Mathf.Clamp(profile.IdleSpawnMultiplier, 0.05f, 1f);
            float speed = deltaTime > 0.0001f ? moveDistancePx / deltaTime : 0f;
            float rateMultiplier = 1f + Mathf.Clamp01(speed / ReferenceFastSpeedPxPerSec) * Mathf.Max(0f, profile.SpeedEmissionBoost);
            return Mathf.Max(MinimumEffectiveSpawnInterval, baseInterval / rateMultiplier);
        }

        private CursorPointerSample SamplePointer()
        {
            if (PointerSampleProvider != null) return PointerSampleProvider();
#if ENABLE_LEGACY_INPUT_MANAGER
            return new CursorPointerSample(true, Input.mousePosition, Input.GetMouseButtonDown(0), Input.GetMouseButton(0));
#else
            return default;
#endif
        }

        private bool TryScreenToOverlayLocal(Vector2 screenPosition, out Vector2 localPosition)
        {
            if (_overlayRect == null) { localPosition = Vector2.zero; return false; }
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(_overlayRect, screenPosition, null, out localPosition);
        }

        private void EnsureOverlay(int poolSize)
        {
            if (_overlayCanvas != null) return;

            var overlayObject = new GameObject("CursorParticleOverlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));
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

            CanvasGroup cg = overlayObject.GetComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.interactable = false;

            _particles = new ParticleSlot[Mathf.Clamp(poolSize, 16, 64)];
            var batchObject = new GameObject("CursorParticleBatch", typeof(RectTransform), typeof(CanvasRenderer), typeof(CursorParticleBatchGraphic));
            batchObject.transform.SetParent(_overlayRect, false);
            var batchRect = (RectTransform)batchObject.transform;
            batchRect.anchorMin = batchRect.anchorMax = batchRect.pivot = new Vector2(0.5f, 0.5f);
            batchRect.anchoredPosition = batchRect.sizeDelta = Vector2.zero;
            _batchGraphic = batchObject.GetComponent<CursorParticleBatchGraphic>();
            _batchGraphic.Bind(_particles);
        }

        private void EmitSingle(Vector2 cursorPosition, CursorParticleProfile profile, Vector2? velocityOverride, Color? colorOverride, float sizeScale, Vector2 pointerVelocity = default)
        {
            if (_particles == null || _particles.Length == 0) return;

            ref ParticleSlot p = ref _particles[_nextParticleIndex];
            _nextParticleIndex = (_nextParticleIndex + 1) % _particles.Length;
            if (!p.Active) { p.Active = true; _activeCount++; }

            float size = Mathf.Lerp(profile.MinSize, profile.MaxSize, Next01()) * sizeScale;
            float scatterAngle = Next01() * Mathf.PI * 2f;
            float scatterRadius = Mathf.Sqrt(Next01()) * profile.Jitter;
            p.Position = cursorPosition + profile.Offset + new Vector2(Mathf.Cos(scatterAngle) * scatterRadius, Mathf.Sin(scatterAngle) * scatterRadius);

            if (velocityOverride.HasValue)
            {
                p.Velocity = velocityOverride.Value;
            }
            else
            {
                Vector2 baseVel = new Vector2(Mathf.Lerp(profile.MinVelocity.x, profile.MaxVelocity.x, Next01()), Mathf.Lerp(profile.MinVelocity.y, profile.MaxVelocity.y, Next01()));
                p.Velocity = baseVel + pointerVelocity * (profile.AlignToVelocity ? 0.22f : -0.10f);
            }

            p.Gravity = profile.Gravity;
            p.Drift = profile.Drift;
            p.Phase = Next01() * Mathf.PI * 2f;
            p.Age = 0f;
            p.Lifetime = profile.Lifetime * Mathf.Lerp(0.85f, 1.15f, Next01());
            p.StartSize = size;
            p.EndSize = size * profile.EndSizeMultiplier;
            p.CurrentSize = size;
            p.HeightMultiplier = profile.HeightMultiplier;
            p.Color = colorOverride ?? Color.Lerp(profile.PrimaryColor, profile.SecondaryColor, Next01());
            p.AlignToVelocity = profile.AlignToVelocity;

            if (profile.AlignToVelocity && p.Velocity.sqrMagnitude > 0.01f)
            {
                p.Rotation = Mathf.Atan2(p.Velocity.y, p.Velocity.x) * Mathf.Rad2Deg;
                p.RotationSpeed = 0f;
            }
            else
            {
                p.Rotation = profile.StartRotation + Mathf.Lerp(-profile.RotationJitter, profile.RotationJitter, Next01());
                p.RotationSpeed = Mathf.Lerp(-profile.MaxRotationSpeed, profile.MaxRotationSpeed, Next01());
            }

            p.FadeInFraction = profile.FadeInFraction;
            Color init = p.Color;
            init.a = profile.FadeInFraction <= 0f ? p.Color.a : 0f;
            p.RenderColor = init;
        }

        private bool UpdateParticles(float deltaTime)
        {
            if (_particles == null || _activeCount == 0) return false;
            float drag = Mathf.Exp(-VelocityDragPerSecond * deltaTime);
            for (int i = 0; i < _particles.Length; i++)
            {
                ref ParticleSlot p = ref _particles[i];
                if (!p.Active) continue;

                p.Age += deltaTime;
                if (p.Age >= p.Lifetime) { p.Active = false; _activeCount--; continue; }

                float t = p.Age / p.Lifetime;
                p.Velocity *= drag;
                p.Velocity.y += p.Gravity * deltaTime;
                p.Position += p.Velocity * deltaTime;
                p.Position.x += Mathf.Sin(t * Mathf.PI * 2f + p.Phase) * p.Drift * deltaTime;

                if (p.AlignToVelocity && p.Velocity.sqrMagnitude > 0.01f)
                    p.Rotation = Mathf.Atan2(p.Velocity.y, p.Velocity.x) * Mathf.Rad2Deg;
                else if (p.RotationSpeed != 0f)
                    p.Rotation += p.RotationSpeed * deltaTime;

                p.CurrentSize = Mathf.Lerp(p.StartSize, p.EndSize, t * t);
                float fadeIn = p.FadeInFraction <= 0f ? 1f : Mathf.SmoothStep(0f, 1f, t / p.FadeInFraction);
                float fadeOut = 1f - Mathf.SmoothStep(0.45f, 1f, t);
                Color c = p.Color;
                c.a *= fadeIn * fadeOut;
                p.RenderColor = c;
            }
            return true;
        }

        private void ClearParticles()
        {
            if (_particles == null) return;
            bool hadActive = _activeCount > 0;
            for (int i = 0; i < _particles.Length; i++) _particles[i].Active = false;
            _activeCount = 0;
            _nextParticleIndex = 0;
            if (hadActive && _batchGraphic != null) _batchGraphic.MarkMeshDirty();
        }

        private float Next01()
        {
            _randomState ^= _randomState << 13;
            _randomState ^= _randomState >> 17;
            _randomState ^= _randomState << 5;
            return (_randomState & 0x00ffffffu) / 16777215f;
        }

        internal struct ParticleSlot
        {
            internal bool Active;
            internal Vector2 Position;
            internal Vector2 Velocity;
            internal Color Color;
            internal Color32 RenderColor;
            internal float Gravity, Drift, Phase, Age, Lifetime;
            internal float StartSize, EndSize, CurrentSize, HeightMultiplier;
            internal float Rotation, RotationSpeed, FadeInFraction;
            internal bool AlignToVelocity;
        }

        internal sealed class CursorParticleBatchGraphic : MaskableGraphic
        {
            private ParticleSlot[] _slots;
            private Sprite _sprite;
            private Rect _uvRect = new Rect(0f, 0f, 1f, 1f);
            private float _spriteAspect = 1f;

            public override Texture mainTexture => _sprite != null && _sprite.texture != null ? _sprite.texture : s_WhiteTexture;
            protected override void Awake() { base.Awake(); raycastTarget = false; maskable = false; }
            internal void Bind(ParticleSlot[] slots) => _slots = slots;
            internal void MarkMeshDirty() => SetVerticesDirty();

            internal void SetSprite(Sprite sprite)
            {
                if (_sprite == sprite) return;
                _sprite = sprite;
                if (_sprite != null && _sprite.texture != null && _sprite.texture.width > 0 && _sprite.texture.height > 0)
                {
                    Vector4 uv = UnityEngine.Sprites.DataUtility.GetOuterUV(_sprite);
                    _uvRect = Rect.MinMaxRect(uv.x, uv.y, uv.z, uv.w);
                    Rect tr = _sprite.textureRect;
                    _spriteAspect = tr.height > 0f ? tr.width / tr.height : 1f;
                }
                else
                {
                    _uvRect = new Rect(0f, 0f, 1f, 1f);
                    _spriteAspect = 1f;
                }
                SetMaterialDirty();
                SetVerticesDirty();
            }

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (_slots == null) return;
                Vector2 uv00 = new Vector2(_uvRect.xMin, _uvRect.yMin);
                Vector2 uv01 = new Vector2(_uvRect.xMin, _uvRect.yMax);
                Vector2 uv11 = new Vector2(_uvRect.xMax, _uvRect.yMax);
                Vector2 uv10 = new Vector2(_uvRect.xMax, _uvRect.yMin);
                UIVertex v = UIVertex.simpleVert;

                for (int i = 0; i < _slots.Length; i++)
                {
                    ref ParticleSlot p = ref _slots[i];
                    if (!p.Active || p.RenderColor.a == 0) continue;

                    float boxW = p.CurrentSize, boxH = p.CurrentSize * p.HeightMultiplier;
                    if (_sprite != null && boxH > 0.0001f)
                    {
                        float boxAspect = boxW / boxH;
                        if (_spriteAspect > boxAspect) boxH = boxW / _spriteAspect;
                        else boxW = boxH * _spriteAspect;
                    }

                    float hw = boxW * 0.5f, hh = boxH * 0.5f;
                    int idx = vh.currentVertCount;
                    v.color = p.RenderColor;
                    if (Mathf.Abs(p.Rotation) < 0.001f)
                    {
                        EmitQuad(vh, ref v, idx,
                            new Vector3(p.Position.x - hw, p.Position.y - hh, 0f),
                            new Vector3(p.Position.x - hw, p.Position.y + hh, 0f),
                            new Vector3(p.Position.x + hw, p.Position.y + hh, 0f),
                            new Vector3(p.Position.x + hw, p.Position.y - hh, 0f),
                            uv00, uv01, uv11, uv10);
                    }
                    else
                    {
                        float rad = p.Rotation * Mathf.Deg2Rad;
                        float c = Mathf.Cos(rad), s = Mathf.Sin(rad);
                        float cx = hw * c, sx = hw * s, sy = hh * s, cy = hh * c;
                        EmitQuad(vh, ref v, idx,
                            new Vector3(p.Position.x - cx + sy, p.Position.y - sx - cy, 0f),
                            new Vector3(p.Position.x - cx - sy, p.Position.y - sx + cy, 0f),
                            new Vector3(p.Position.x + cx - sy, p.Position.y + sx + cy, 0f),
                            new Vector3(p.Position.x + cx + sy, p.Position.y + sx - cy, 0f),
                            uv00, uv01, uv11, uv10);
                    }
                }
            }

            private static void EmitQuad(VertexHelper vh, ref UIVertex v, int idx, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3)
            {
                v.position = p0; v.uv0 = uv0; vh.AddVert(v);
                v.position = p1; v.uv0 = uv1; vh.AddVert(v);
                v.position = p2; v.uv0 = uv2; vh.AddVert(v);
                v.position = p3; v.uv0 = uv3; vh.AddVert(v);
                vh.AddTriangle(idx, idx + 1, idx + 2);
                vh.AddTriangle(idx, idx + 2, idx + 3);
            }
        }
    }
}
