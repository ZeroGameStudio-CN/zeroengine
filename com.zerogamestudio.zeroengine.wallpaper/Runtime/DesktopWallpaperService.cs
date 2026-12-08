using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Core;
using ZeroEngine.Display;

namespace ZeroEngine.Wallpaper
{
    public sealed class UnsupportedWallpaperController : IDesktopWallpaperService
    {
        public bool IsSupported => false;
        public bool IsAttached => false;
        public bool IsTransitioning => false;
        public bool IsFallbackMode => false;
        public WallpaperInputMode InputMode { get; set; } = WallpaperInputMode.Interactive;

        public event Action<bool> AttachedChanged
        {
            add { }
            remove { }
        }

        public bool Attach(WallpaperOptions options = null) => false;
        public Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public void Detach() { }
        public void Tick() { }
    }

    public static class DesktopWallpaperServiceFactory
    {
        public static IDesktopWallpaperService CreateDefault(IDisplayService displayService = null)
        {
            displayService ??= ServiceRegistry.ResolveOrNull<IDisplayService>();

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            return new Win32WallpaperController(displayService);
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            return new MacWallpaperController(displayService);
#else
            return new UnsupportedWallpaperController();
#endif
        }
    }

    /// <summary>
    /// Optional single main-thread runtime host that drives IDesktopWallpaperService.Tick()
    /// and guarantees Detach() on application quit or host destruction.
    /// </summary>
    public sealed class WallpaperRuntimeHost : MonoBehaviour
    {
        private static WallpaperRuntimeHost _instance;
        private IDesktopWallpaperService _service;

        public static WallpaperRuntimeHost Instance => _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            _instance = null;
        }

        public static WallpaperRuntimeHost EnsureCreated(IDesktopWallpaperService service)
        {
            if (!Application.isPlaying || service == null)
                return null;

            if (_instance != null)
            {
                _instance._service = service;
                return _instance;
            }

            var go = new GameObject("ZeroEngineWallpaperRuntimeHost");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<WallpaperRuntimeHost>();
            _instance._service = service;
            return _instance;
        }

        private IDesktopWallpaperService ResolveService() =>
            _service ?? ServiceRegistry.ResolveOrNull<IDesktopWallpaperService>();

        private void Update()
        {
            ResolveService()?.Tick();
        }

        private void OnApplicationQuit()
        {
            ResolveService()?.Detach();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
