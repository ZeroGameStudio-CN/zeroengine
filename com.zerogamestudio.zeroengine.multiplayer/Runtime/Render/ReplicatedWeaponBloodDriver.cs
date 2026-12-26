#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    /// <summary>
    /// StateDerived bridge driving <see cref="BloodFormation"/> weapon blood coating/disperse on any
    /// synced weapon <see cref="SpriteRenderer"/>. Releases surface caches cleanly on weapon swaps and
    /// suppresses finished disperse replay during reconnect baseline restoration.
    /// </summary>
    public sealed class ReplicatedWeaponBloodDriver : IDisposable
    {
        private readonly Func<BloodFormation> _getSession;
        private readonly Func<Sprite, BodyVisualSample[]> _resolveContour;
        private readonly Func<byte, BloodFormation.Profile> _resolveProfile;
        private readonly Func<float> _getClockSeconds;

        private readonly BloodFormation.Pose _pose = new();
        private BloodFormation _boundSession;
        private BloodFormation.SurfaceCache _surfaceCache;
        private SpriteRenderer _boundRenderer;
        private BloodFormation.Arrival _activeArrival;
        private ReplicatedWeaponBloodState _lastState;
        private uint _serial = 1u;
        private bool _disposed;

        public ReplicatedWeaponBloodDriver(
            Func<BloodFormation> getSession,
            Func<Sprite, BodyVisualSample[]> resolveContour,
            Func<byte, BloodFormation.Profile> resolveProfile,
            Func<float> getClockSeconds = null)
        {
            _getSession = getSession ?? throw new ArgumentNullException(nameof(getSession));
            _resolveContour = resolveContour ?? throw new ArgumentNullException(nameof(resolveContour));
            _resolveProfile = resolveProfile ?? throw new ArgumentNullException(nameof(resolveProfile));
            _getClockSeconds = getClockSeconds ?? (() => Time.time);
        }

        public ReplicatedWeaponBloodState LastState => _lastState;

        public void BindRenderer(SpriteRenderer weaponRenderer)
        {
            if (_boundRenderer == weaponRenderer)
                return;
            ClearActive();
            _boundRenderer = weaponRenderer;
        }

        public void ApplyState(
            ReplicatedWeaponBloodState state,
            uint seed,
            float gatherDurationSeconds = 0.28f,
            bool isBaselineRestore = false)
        {
            if (_disposed) return;

            if (!state.IsActive)
            {
                ClearActive();
                _lastState = default;
                return;
            }

            if (isBaselineRestore && state.Stage == ReplicatedWeaponBloodStage.Dispersing)
            {
                // Never replay an already-dispersing burst during reconnect restoration.
                ClearActive();
                _lastState = default;
                return;
            }

            if (state == _lastState && _boundRenderer != null)
                return;

            BloodFormation session = _getSession();
            if (session == null || !_boundRenderer || !_boundRenderer.sprite)
            {
                _lastState = state;
                return;
            }

            BodyVisualSample[] samples = _resolveContour(_boundRenderer.sprite);
            if (samples == null || samples.Length == 0)
            {
                _lastState = state;
                return;
            }

            EnsureCache(session);
            _pose.Read(_boundRenderer);
            if (!BloodFormation.Supports(_pose))
            {
                _lastState = state;
                return;
            }

            float now = _getClockSeconds();
            Vector3 origin = _boundRenderer.transform.position;

            if (state.Stage == ReplicatedWeaponBloodStage.Gathering ||
                state.Stage == ReplicatedWeaponBloodStage.Coated)
            {
                BloodFormation.Profile profile = _resolveProfile(state.PresetId);
                if (profile != null)
                {
                    float duration = state.Stage == ReplicatedWeaponBloodStage.Coated
                        ? 0.05f
                        : Mathf.Max(0.05f, gatherDurationSeconds);
                    float started = state.Stage == ReplicatedWeaponBloodStage.Coated ? now - duration : now;
                    _activeArrival = session.Gather(
                        _pose,
                        samples,
                        _serial++,
                        started,
                        origin,
                        profile,
                        _surfaceCache,
                        outline: default,
                        seconds: duration,
                        compact: false);
                }
            }
            else if (state.Stage == ReplicatedWeaponBloodStage.Dispersing)
            {
                session.Disperse(_pose, samples, seed == 0u ? _serial++ : seed, now, origin, compact: false);
                _activeArrival = null;
            }

            _lastState = state;
        }

        public void ClearActive()
        {
            _activeArrival = null;
            _surfaceCache?.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ClearActive();
            _surfaceCache = null;
            _boundSession = null;
            _boundRenderer = null;
            _lastState = default;
        }

        private void EnsureCache(BloodFormation session)
        {
            if (_boundSession == session && _surfaceCache != null)
                return;
            _surfaceCache?.Clear();
            _boundSession = session;
            _surfaceCache = session.CreateCache();
        }
    }
}
#endif
