#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    /// <summary>
    /// Deterministic local catalog mapping <c>(BodyVisualKind, presetId)</c> to a locally owned
    /// <see cref="BodyVisualSettings"/> template so <see cref="Material"/> references never cross the network.
    /// </summary>
    public sealed class BodyVisualAppearanceCatalog
    {
        private readonly Dictionary<int, Func<BodyVisualSettings>> _factories = new();

        public void Register(BodyVisualKind kind, byte presetId, Func<BodyVisualSettings> settingsFactory)
        {
            if (settingsFactory == null) throw new ArgumentNullException(nameof(settingsFactory));
            _factories[MakeKey(kind, presetId)] = settingsFactory;
        }

        public BodyVisualSettings Resolve(BodyVisualKind kind, ReplicatedBodyVisualSlot slot)
        {
            BodyVisualSettings settings = _factories.TryGetValue(MakeKey(kind, slot.AppearancePresetId), out var factory)
                ? factory()?.Copy()
                : null;
            settings ??= BodyVisualSettings.For(kind);
            settings.Kind = kind;
            settings.Intensity = Mathf.Clamp(slot.Intensity, 0f, ReplicatedBodyVisualSlot.MaxIntensity);
            settings.IncludeWeapons = slot.IncludeWeapons;
            settings.SmallParticles = slot.SmallParticles;
            return settings;
        }

        private static int MakeKey(BodyVisualKind kind, byte presetId) => ((int)kind << 8) | presetId;
    }

    /// <summary>
    /// Unified client-side visual driver mapping full 10-bit <see cref="ReplicatedBodyVisualState"/>
    /// snapshots directly onto <see cref="BodyVisualHost"/> for both players and enemies.
    /// Performs lease diffing per <see cref="BodyVisualKind"/>, pre-advances the 0.65s freeze ramp-in
    /// on baseline restore, and cleanly releases all leases on disable/pool/room exit.
    /// </summary>
    public sealed class ReplicatedBodyVisualDriver : IDisposable
    {
        public const float FreezeRampInSeconds = 0.65f;

        private readonly BodyVisualAppearanceCatalog _catalog;
        private readonly BodyVisualHost.Lease[] _leases = new BodyVisualHost.Lease[ReplicatedBodyVisualState.KindCount];
        private readonly ReplicatedBodyVisualSlot[] _appliedSlots = new ReplicatedBodyVisualSlot[ReplicatedBodyVisualState.KindCount];
        private readonly bool[] _appliedActive = new bool[ReplicatedBodyVisualState.KindCount];

        private BodyVisualHost _host;
        private ReplicatedBodyVisualState _lastState;
        private float _clockOffsetSeconds;
        private bool _disposed;

        public ReplicatedBodyVisualDriver(BodyVisualAppearanceCatalog catalog = null)
        {
            _catalog = catalog ?? new BodyVisualAppearanceCatalog();
        }

        public BodyVisualHost Host => _host;
        public ReplicatedBodyVisualState LastState => _lastState;
        public int ActiveLeaseCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _leases.Length; i++)
                    if (_leases[i] != null && _leases[i].IsActive) n++;
                return n;
            }
        }

        public void BindHost(BodyVisualHost host)
        {
            if (_host == host) return;
            ReleaseAllLeases();
            _host = host;
            if (_host != null && !_lastState.IsEmpty)
                ApplyState(_lastState, isBaselineRestore: true);
        }

        public void ApplyState(in ReplicatedBodyVisualState state, bool isBaselineRestore = false)
        {
            if (_disposed) return;
            _lastState = state;

            if (_host == null)
                return;

            bool needsFreezePreAdvance = false;

            for (int kindIndex = 0; kindIndex < ReplicatedBodyVisualState.KindCount; kindIndex++)
            {
                bool nextActive = state.TryGetSlot(kindIndex, out ReplicatedBodyVisualSlot nextSlot);
                bool prevActive = _appliedActive[kindIndex];
                BodyVisualHost.Lease prevLease = _leases[kindIndex];

                if (!nextActive)
                {
                    if (prevLease != null)
                    {
                        prevLease.Dispose();
                        _leases[kindIndex] = null;
                    }
                    _appliedActive[kindIndex] = false;
                    _appliedSlots[kindIndex] = default;
                    continue;
                }

                if (prevActive && prevLease != null && prevLease.IsActive && _appliedSlots[kindIndex] == nextSlot)
                    continue;

                if (prevLease != null)
                {
                    prevLease.Dispose();
                    _leases[kindIndex] = null;
                }

                var kind = (BodyVisualKind)kindIndex;
                BodyVisualSettings settings = _catalog.Resolve(kind, nextSlot);
                Func<float> clockOverride = isBaselineRestore && settings.IsIce
                    ? () => Time.time + _clockOffsetSeconds
                    : null;

                BodyVisualHost.Lease lease = _host.Play(settings, duration: 0f, retainResources: null, clockOverride: clockOverride);
                if (lease != null && lease.IsActive)
                {
                    _leases[kindIndex] = lease;
                    _appliedActive[kindIndex] = true;
                    _appliedSlots[kindIndex] = nextSlot;
                    if (isBaselineRestore && settings.IsIce)
                        needsFreezePreAdvance = true;
                }
                else
                {
                    _appliedActive[kindIndex] = false;
                    _appliedSlots[kindIndex] = default;
                }
            }

            if (needsFreezePreAdvance)
            {
                _clockOffsetSeconds += FreezeRampInSeconds;
                _host.Advance();
            }
        }

        public void Tick()
        {
            if (_disposed || _host == null) return;
            _host.Advance();
        }

        public void Clear()
        {
            ReleaseAllLeases();
            _lastState = default;
            _host?.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAllLeases();
            _lastState = default;
            _host = null;
        }

        private void ReleaseAllLeases()
        {
            for (int i = 0; i < _leases.Length; i++)
            {
                if (_leases[i] != null)
                {
                    _leases[i].Dispose();
                    _leases[i] = null;
                }
                _appliedActive[i] = false;
                _appliedSlots[i] = default;
            }
        }
    }
}
#endif
