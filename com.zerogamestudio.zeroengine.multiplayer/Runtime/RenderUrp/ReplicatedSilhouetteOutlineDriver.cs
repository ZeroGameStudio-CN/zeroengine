#if ZE_MULTIPLAYER_HAS_RENDER_URP
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Multiplayer.RenderUrp
{
    public readonly struct ReplicatedOutlineStyle
    {
        public Color Color { get; }
        public int PixelWidth { get; }
        public bool Lit { get; }
        public float ColorScale { get; }

        public ReplicatedOutlineStyle(Color color, int pixelWidth = 1, bool lit = false, float colorScale = 1f)
        {
            Color = color;
            PixelWidth = pixelWidth;
            Lit = lit;
            ColorScale = colorScale;
        }

        public bool IsVisible => PixelWidth > 0 && Color.a > 0.001f && ColorScale > 0.0001f;
    }

    /// <summary>
    /// Pluggable outline backend so the same priority-arbitrated 2-byte <see cref="ReplicatedOutlineState"/>
    /// drives <see cref="SpriteSilhouetteOutlineRegistry"/> for opaque/multi-part Spine renderers AND
    /// custom per-renderer shader/MPB outlines for transparent-queue single-sprite actors.
    /// </summary>
    public interface IReplicatedOutlineApplier
    {
        void Apply(Renderer renderer, in ReplicatedOutlineStyle style);
        void Clear(Renderer renderer);
    }

    public sealed class SilhouetteRegistryOutlineApplier : IReplicatedOutlineApplier
    {
        public static readonly SilhouetteRegistryOutlineApplier Shared = new();

        public void Apply(Renderer renderer, in ReplicatedOutlineStyle style)
        {
            if (!renderer) return;
            if (!style.IsVisible)
            {
                SpriteSilhouetteOutlineRegistry.ClearOutline(renderer);
                return;
            }
            SpriteSilhouetteOutlineRegistry.SetOutline(renderer, style.Color, style.PixelWidth, style.Lit, style.ColorScale);
        }

        public void Clear(Renderer renderer)
        {
            if (renderer)
                SpriteSilhouetteOutlineRegistry.ClearOutline(renderer);
        }
    }

    /// <summary>
    /// Applies compact 2-byte <see cref="ReplicatedOutlineState"/> (body + weapon) to bound renderers
    /// while cleanly clearing every previously bound renderer on swap, disable, or pool return.
    /// </summary>
    public sealed class ReplicatedSilhouetteOutlineDriver : IDisposable
    {
        private readonly Func<byte, ReplicatedOutlineStyle> _resolveStyle;
        private readonly IReplicatedOutlineApplier _applier;
        private readonly List<Renderer> _bodyRenderers = new(2);
        private readonly List<Renderer> _weaponRenderers = new(2);

        private ReplicatedOutlineState _appliedState;
        private bool _disposed;

        public ReplicatedSilhouetteOutlineDriver(
            Func<byte, ReplicatedOutlineStyle> resolveStyle,
            IReplicatedOutlineApplier applier = null)
        {
            _resolveStyle = resolveStyle ?? throw new ArgumentNullException(nameof(resolveStyle));
            _applier = applier ?? SilhouetteRegistryOutlineApplier.Shared;
        }

        public ReplicatedOutlineState AppliedState => _appliedState;

        public bool HasActiveOutline(Renderer renderer)
        {
            if (_disposed || !renderer || _appliedState.IsEmpty)
                return false;
            if (_appliedState.BodyStyleId != 0 && ContainsRenderer(_bodyRenderers, renderer))
                return _resolveStyle(_appliedState.BodyStyleId).IsVisible;
            if (_appliedState.WeaponStyleId != 0 && ContainsRenderer(_weaponRenderers, renderer))
                return _resolveStyle(_appliedState.WeaponStyleId).IsVisible;
            return false;
        }

        public void Reapply()
        {
            if (_disposed) return;
            ApplyRenderers(_appliedState);
        }

        public void BindRenderers(IReadOnlyList<Renderer> bodyRenderers, IReadOnlyList<Renderer> weaponRenderers = null)
        {
            if (_disposed) return;
            bool bodySame = MatchesValid(bodyRenderers, _bodyRenderers);
            bool weaponSame = MatchesValid(weaponRenderers, _weaponRenderers);
            if (bodySame && weaponSame)
                return;

            if (!bodySame)
                ClearRemoved(_bodyRenderers, bodyRenderers);
            if (!weaponSame)
                ClearRemoved(_weaponRenderers, weaponRenderers);

            if (!bodySame)
                CopyValid(bodyRenderers, _bodyRenderers);
            if (!weaponSame)
                CopyValid(weaponRenderers, _weaponRenderers);

            if (!_appliedState.IsEmpty)
            {
                if (!bodySame)
                    ApplyList(_bodyRenderers, _appliedState.BodyStyleId);
                if (!weaponSame)
                    ApplyList(_weaponRenderers, _appliedState.WeaponStyleId);
            }
        }

        public void ApplyState(ReplicatedOutlineState state)
        {
            if (_disposed) return;
            if (state == _appliedState)
                return;
            _appliedState = state;
            ApplyRenderers(state);
        }

        public void Clear()
        {
            _appliedState = default;
            ClearManagedRenderers();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            _bodyRenderers.Clear();
            _weaponRenderers.Clear();
        }

        private void ApplyRenderers(ReplicatedOutlineState state)
        {
            ApplyList(_bodyRenderers, state.BodyStyleId);
            ApplyList(_weaponRenderers, state.WeaponStyleId);
        }

        private void ApplyList(List<Renderer> renderers, byte styleId)
        {
            ReplicatedOutlineStyle style = styleId != 0 ? _resolveStyle(styleId) : default;
            for (int i = 0; i < renderers.Count; i++)
            {
                Renderer r = renderers[i];
                if (!r) continue;
                if (styleId != 0 && style.IsVisible)
                    _applier.Apply(r, in style);
                else
                    _applier.Clear(r);
            }
        }

        private void ClearManagedRenderers()
        {
            for (int i = 0; i < _bodyRenderers.Count; i++)
                if (_bodyRenderers[i]) _applier.Clear(_bodyRenderers[i]);
            for (int i = 0; i < _weaponRenderers.Count; i++)
                if (_weaponRenderers[i]) _applier.Clear(_weaponRenderers[i]);
        }

        private static bool MatchesValid(IReadOnlyList<Renderer> incoming, List<Renderer> current)
        {
            int matched = 0;
            if (incoming != null)
            {
                for (int i = 0; i < incoming.Count; i++)
                {
                    Renderer r = incoming[i];
                    if (!r) continue;
                    if (matched >= current.Count || !ReferenceEquals(current[matched], r))
                        return false;
                    matched++;
                }
            }

            return matched == current.Count;
        }

        private void ClearRemoved(List<Renderer> existing, IReadOnlyList<Renderer> incoming)
        {
            for (int i = 0; i < existing.Count; i++)
            {
                Renderer r = existing[i];
                if (!r) continue;
                if (!ContainsRenderer(incoming, r))
                    _applier.Clear(r);
            }
        }

        private static bool ContainsRenderer(IReadOnlyList<Renderer> list, Renderer target)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], target))
                    return true;
            }
            return false;
        }

        private static void CopyValid(IReadOnlyList<Renderer> src, List<Renderer> dst)
        {
            dst.Clear();
            if (src == null) return;
            for (int i = 0; i < src.Count; i++)
            {
                if (src[i]) dst.Add(src[i]);
            }
        }
    }
}
#endif
