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

        event Action<bool> AttachedChanged;

        bool Attach(WallpaperOptions options = null);
        Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default);
        void Detach();
        void Tick();
    }
}
