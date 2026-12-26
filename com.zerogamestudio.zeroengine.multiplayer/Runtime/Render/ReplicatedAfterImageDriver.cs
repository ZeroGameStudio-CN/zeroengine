#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    public readonly struct AfterImagePreset
    {
        public Color Tint { get; }
        public float DurationSeconds { get; }
        public float DistanceInterval { get; }
        public float TimeIntervalSeconds { get; }
        public int SortingOrderOffset { get; }

        public AfterImagePreset(
            Color tint,
            float durationSeconds = 0.22f,
            float distanceInterval = 0.35f,
            float timeIntervalSeconds = 0.045f,
            int sortingOrderOffset = -1)
        {
            Tint = tint;
            DurationSeconds = Mathf.Max(0.02f, durationSeconds);
            DistanceInterval = Mathf.Max(0.01f, distanceInterval);
            TimeIntervalSeconds = Mathf.Max(0.01f, timeIntervalSeconds);
            SortingOrderOffset = sortingOrderOffset;
        }

        public static readonly AfterImagePreset Default = new(new Color(0.55f, 0.72f, 1f, 0.55f));
    }

    /// <summary>
    /// Shared local &amp; remote sprite afterimage driver backed by fixed-capacity
    /// <see cref="SpritePoseHistory"/> pools (separate body &amp; weapon pools).
    /// Ordinary dash/skill/weapon trails derive locally from synced poses at 0 network bytes;
    /// independent bursts accept compact 4-byte <see cref="ReplicatedAfterImageCue"/> triggers.
    /// </summary>
    public sealed class ReplicatedAfterImageDriver : IDisposable
    {
        private readonly SpritePoseHistory _bodyHistory;
        private readonly SpritePoseHistory _weaponHistory;
        private readonly GameObject _poolRoot;
        private readonly Func<byte, AfterImagePreset> _resolvePreset;

        private AfterImagePreset _activePreset = AfterImagePreset.Default;
        private byte _activeSourceMask;
        private float _windowRemainingSeconds;
        private float _timeSinceLastBody;
        private float _timeSinceLastWeapon;
        private Vector3 _lastBodyPos;
        private Vector3 _lastWeaponPos;
        private bool _hasLastBodyPos;
        private bool _hasLastWeaponPos;
        private bool _disposed;

        public ReplicatedAfterImageDriver(
            int bodyCapacity = 8,
            int weaponCapacity = 6,
            Transform poolParent = null,
            Func<byte, AfterImagePreset> resolvePreset = null)
        {
            _resolvePreset = resolvePreset ?? (_ => AfterImagePreset.Default);
            _poolRoot = new GameObject("ZE_AfterImagePool") { hideFlags = HideFlags.DontSave };
            if (poolParent) _poolRoot.transform.SetParent(poolParent, false);

            if (bodyCapacity > 0)
                _bodyHistory = new SpritePoseHistory(CreatePoolRenderers(_poolRoot.transform, "BodyGhost", bodyCapacity));
            if (weaponCapacity > 0)
                _weaponHistory = new SpritePoseHistory(CreatePoolRenderers(_poolRoot.transform, "WeaponGhost", weaponCapacity));
        }

        public int ActiveBodyCount => _bodyHistory?.ActiveCount ?? 0;
        public int ActiveWeaponCount => _weaponHistory?.ActiveCount ?? 0;
        public bool IsWindowActive => _windowRemainingSeconds > 0f && _activeSourceMask != 0;

        /// <summary>
        /// Triggers a timed trail window from a compact 4-byte cue (or locally at 0 bytes).
        /// </summary>
        public void TriggerCue(in ReplicatedAfterImageCue cue, float tickDurationSeconds = 0.02f)
        {
            if (_disposed || !cue.IsValid) return;
            _activePreset = _resolvePreset(cue.PresetId);
            _activeSourceMask = cue.SourceMask;
            _windowRemainingSeconds = Mathf.Max(_windowRemainingSeconds, cue.DurationTicks * Mathf.Max(0.005f, tickDurationSeconds));
            _timeSinceLastBody = _activePreset.TimeIntervalSeconds;
            _timeSinceLastWeapon = _activePreset.TimeIntervalSeconds;
            _hasLastBodyPos = false;
            _hasLastWeaponPos = false;
        }

        /// <summary>
        /// Activates or deactivates a continuous state-derived trail window (e.g. while Dash state is active).
        /// </summary>
        public void SetContinuousTrail(bool active, byte presetId = 0, byte sourceMask = ReplicatedAfterImageCue.SourceBody)
        {
            if (_disposed) return;
            if (!active)
            {
                _windowRemainingSeconds = 0f;
                _activeSourceMask = 0;
                return;
            }
            _activePreset = _resolvePreset(presetId);
            _activeSourceMask = sourceMask;
            _windowRemainingSeconds = Mathf.Max(_windowRemainingSeconds, 0.1f);
        }

        public bool CaptureOnce(SpriteRenderer source, bool isWeapon, byte presetId = 0)
        {
            if (_disposed || !source || !source.enabled || !source.sprite || source.drawMode != SpriteDrawMode.Simple)
                return false;
            SpritePoseHistory target = isWeapon ? _weaponHistory : _bodyHistory;
            if (target == null) return false;
            AfterImagePreset preset = _resolvePreset(presetId);
            return target.TryCapture(
                source,
                preset.DurationSeconds,
                preset.Tint,
                replaceOldest: true,
                sortingOrderOffset: preset.SortingOrderOffset);
        }

        /// <summary>
        /// Advances existing ghost fades and captures new poses when a trail window is active.
        /// Call in LateUpdate after animation/transform interpolation has settled.
        /// </summary>
        public void Tick(float deltaTime, SpriteRenderer bodyRenderer, SpriteRenderer weaponRenderer = null)
        {
            if (_disposed) return;
            float dt = float.IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
            _bodyHistory?.Advance(dt);
            _weaponHistory?.Advance(dt);

            if (_windowRemainingSeconds <= 0f || _activeSourceMask == 0)
                return;

            _windowRemainingSeconds = Mathf.Max(0f, _windowRemainingSeconds - dt);

            if ((_activeSourceMask & ReplicatedAfterImageCue.SourceBody) != 0 && _bodyHistory != null)
            {
                _timeSinceLastBody += dt;
                if (ShouldSample(bodyRenderer, ref _lastBodyPos, ref _hasLastBodyPos, ref _timeSinceLastBody, _activePreset))
                {
                    _bodyHistory.TryCapture(
                        bodyRenderer,
                        _activePreset.DurationSeconds,
                        _activePreset.Tint,
                        replaceOldest: true,
                        sortingOrderOffset: _activePreset.SortingOrderOffset);
                }
            }

            if ((_activeSourceMask & ReplicatedAfterImageCue.SourceWeapon) != 0 && _weaponHistory != null)
            {
                _timeSinceLastWeapon += dt;
                if (ShouldSample(weaponRenderer, ref _lastWeaponPos, ref _hasLastWeaponPos, ref _timeSinceLastWeapon, _activePreset))
                {
                    _weaponHistory.TryCapture(
                        weaponRenderer,
                        _activePreset.DurationSeconds,
                        _activePreset.Tint,
                        replaceOldest: true,
                        sortingOrderOffset: _activePreset.SortingOrderOffset);
                }
            }
        }

        public void Clear()
        {
            _windowRemainingSeconds = 0f;
            _activeSourceMask = 0;
            _hasLastBodyPos = false;
            _hasLastWeaponPos = false;
            _bodyHistory?.Clear();
            _weaponHistory?.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            if (_poolRoot)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_poolRoot);
                else UnityEngine.Object.DestroyImmediate(_poolRoot);
            }
        }

        private static bool ShouldSample(
            SpriteRenderer source,
            ref Vector3 lastPos,
            ref bool hasLastPos,
            ref float elapsed,
            in AfterImagePreset preset)
        {
            if (!source || !source.enabled || !source.sprite || source.drawMode != SpriteDrawMode.Simple)
                return false;

            Vector3 pos = source.transform.position;
            bool distanceMet = !hasLastPos || Vector3.Distance(pos, lastPos) >= preset.DistanceInterval;
            bool timeMet = elapsed >= preset.TimeIntervalSeconds;
            if (!distanceMet && !timeMet)
                return false;

            lastPos = pos;
            hasLastPos = true;
            elapsed = 0f;
            return true;
        }

        private static SpriteRenderer[] CreatePoolRenderers(Transform parent, string prefix, int count)
        {
            var renderers = new SpriteRenderer[count];
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject($"{prefix}_{i}") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(parent, false);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.enabled = false;
                renderers[i] = sr;
            }
            return renderers;
        }
    }
}
#endif
