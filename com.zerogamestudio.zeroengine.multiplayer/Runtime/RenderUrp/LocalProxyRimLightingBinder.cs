#if ZE_MULTIPLAYER_HAS_RENDER_URP
using System;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Multiplayer.RenderUrp
{
    /// <summary>
    /// Zero-network local helper that binds <see cref="SpriteRimLighting"/> onto replicated actor
    /// proxies (remote players and enemies) so they receive identical pixel rim lighting from local
    /// room lights without sending any per-frame lighting traffic.
    /// </summary>
    public sealed class LocalProxyRimLightingBinder : IDisposable
    {
        private SpriteRimLighting _component;
        private bool _addedComponent;
        private bool _disposed;

        public SpriteRimLighting Component => _component;
        public bool IsBound => _component != null && _component.TargetCount > 0;

        public void Bind(GameObject host, Renderer[] renderers, SpriteRimLightingProfile profile = null)
        {
            if (_disposed || !host) return;

            if (renderers == null || renderers.Length == 0)
            {
                Unbind();
                return;
            }

            if (!_component || _component.gameObject != host)
            {
                Unbind();
                if (!host.TryGetComponent(out _component))
                {
                    _component = host.AddComponent<SpriteRimLighting>();
                    _addedComponent = true;
                }
                else
                {
                    _addedComponent = false;
                }
            }

            _component.enabled = true;
            _component.Configure(renderers, profile ? profile : SpriteRimLighting.DefaultProfile);
        }

        public void Unbind()
        {
            if (_component)
            {
                _component.Configure(Array.Empty<Renderer>(), null);
                if (_addedComponent)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(_component);
                    else UnityEngine.Object.DestroyImmediate(_component);
                }
            }

            _component = null;
            _addedComponent = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unbind();
        }
    }
}
#endif
