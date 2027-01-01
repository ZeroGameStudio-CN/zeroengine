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
        private readonly WallpaperVisibilityEvaluator _visibility = new();

        public UnsupportedWallpaperController()
        {
            _visibility.SnapshotChanged += s => VisibilityChanged?.Invoke(s);
            _visibility.WakeRequested += r => WakeRequested?.Invoke(r);
        }

        public bool IsSupported => false;
        public bool IsAttached => false;
        public bool IsTransitioning => false;
        public bool IsFallbackMode => false;
        public WallpaperInputMode InputMode { get; set; } = WallpaperInputMode.Interactive;
        public int AttachGeneration => 0;
        public WallpaperVisibilityPolicy VisibilityPolicy => _visibility.Policy;
        public WallpaperVisibilitySnapshot Visibility => _visibility.Current;

        public event Action<bool> AttachedChanged
        {
            add { }
            remove { }
        }

        public event Action<WallpaperVisibilitySnapshot> VisibilityChanged;
        public event Action<WallpaperVisibilityReason> WakeRequested;

        public bool Attach(WallpaperOptions options = null) => false;
        public Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public void Detach() { }
        public void Tick() => _visibility.Evaluate(Time.unscaledTimeAsDouble);
        public void BeginVisibilityMonitoring() { }
        public void EndVisibilityMonitoring() { }
        public void SetVisibilityPolicy(WallpaperVisibilityPolicy policy) => _visibility.SetPolicy(policy, Time.unscaledTimeAsDouble);
        public void RequestImmediateWake(WallpaperVisibilityReason reason = WallpaperVisibilityReason.TransitionOrWakePending) =>
            _visibility.RequestImmediateWake(Time.unscaledTimeAsDouble, reason);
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
    /// Single main-thread runtime host that drives IDesktopWallpaperService.Tick()
    /// and guarantees clean teardown (EndVisibilityMonitoring + Detach) on application quit or host destruction.
    /// </summary>
    public sealed class WallpaperRuntimeHost : MonoBehaviour
    {
        private static WallpaperRuntimeHost _instance;
        private IDesktopWallpaperService _service;
        private bool _ownsGameObject;

        public static WallpaperRuntimeHost Instance => _instance;

        private static void DestroyHostTarget(WallpaperRuntimeHost target)
        {
            if (target == null) return;
            UnityEngine.Object toDestroy = target._ownsGameObject ? (UnityEngine.Object)target.gameObject : target;
            if (Application.isPlaying)
                Destroy(toDestroy);
            else
                DestroyImmediate(toDestroy);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            var existing = _instance;
            _instance = null;
            if (existing != null)
                DestroyHostTarget(existing);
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
            go.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild;
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<WallpaperRuntimeHost>();
            _instance._ownsGameObject = true;
            _instance._service = service;
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && !ReferenceEquals(_instance, this))
            {
                DestroyHostTarget(this);
                return;
            }

            _instance = this;
        }

        private IDesktopWallpaperService ResolveService() =>
            _service ?? ServiceRegistry.ResolveOrNull<IDesktopWallpaperService>();

        private void Update()
        {
            if (!ReferenceEquals(_instance, this))
            {
                DestroyHostTarget(this);
                return;
            }

            ResolveService()?.Tick();
        }

        private void OnApplicationQuit()
        {
            if (!ReferenceEquals(_instance, this)) return;
            IDesktopWallpaperService svc = ResolveService();
            if (svc == null) return;
            svc.EndVisibilityMonitoring();
            svc.Detach();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
        }
    }
}
