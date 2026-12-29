using System;

#nullable enable

namespace ZeroEngine.Dlc.Steam
{
    /// <summary>
    /// Adapts <see cref="ISteamDlcApi"/> to <see cref="IStorePageOverlayProvider"/> so
    /// <see cref="StorePageLauncher"/> opens Steam's native store overlay when available
    /// and transparently falls back to HTTPS web store URLs when offline or on non-Steam platforms.
    /// </summary>
    public sealed class SteamStorePageOverlayProvider : IStorePageOverlayProvider
    {
        private readonly ISteamDlcApi _api;

        public SteamStorePageOverlayProvider(ISteamDlcApi api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
        }

        public StorePlatformKind Platform => StorePlatformKind.Steam;

        public bool IsAvailable
        {
            get
            {
                try
                {
                    return _api.IsReady;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool TryOpenOverlay(in StorePageTarget target)
        {
            if (target.SteamAppId == 0u || !IsAvailable)
                return false;

            try
            {
                return _api.TryOpenStoreOverlay(target.SteamAppId);
            }
            catch
            {
                return false;
            }
        }
    }
}
