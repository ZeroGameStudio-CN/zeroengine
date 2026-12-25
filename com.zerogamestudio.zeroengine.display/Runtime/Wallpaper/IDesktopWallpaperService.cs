using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Wallpaper
{
    public interface IDesktopWallpaperService
    {
        bool IsSupported { get; }
        bool IsAttached { get; }
        bool IsTransitioning { get; }
        bool IsFallbackMode { get; }
        WallpaperInputMode InputMode { get; set; }

        int AttachGeneration { get; }
        WallpaperVisibilityPolicy VisibilityPolicy { get; }
        WallpaperVisibilitySnapshot Visibility { get; }

        event Action<bool> AttachedChanged;
        event Action<WallpaperVisibilitySnapshot> VisibilityChanged;
        event Action<WallpaperVisibilityReason> WakeRequested;

        bool Attach(WallpaperOptions options = null);
        Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default);
        void Detach();
        void Tick();

        void BeginVisibilityMonitoring();
        void EndVisibilityMonitoring();
        void SetVisibilityPolicy(WallpaperVisibilityPolicy policy);
        void RequestImmediateWake(WallpaperVisibilityReason reason = WallpaperVisibilityReason.TransitionOrWakePending);
    }
}
