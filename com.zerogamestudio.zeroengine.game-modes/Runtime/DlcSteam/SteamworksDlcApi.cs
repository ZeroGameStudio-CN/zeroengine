#if STEAMWORKS_NET && !UNITY_IOS && !UNITY_ANDROID
using System;
using Steamworks;

#nullable enable

namespace ZeroEngine.Dlc.Steam
{
    /// <summary>
    /// Steamworks.NET adapter for DLC ownership/installation checks and live <see cref="DlcInstalled_t"/> callbacks.
    /// Desktop-only; does not auto-initialize Steam and does not hardcode any project AppID.
    /// </summary>
    public sealed class SteamworksDlcApi : ISteamDlcApi
    {
        private readonly Func<bool> _isSteamInitialized;
        private Callback<DlcInstalled_t>? _dlcInstalledCallback;
        private bool _disposed;

        public event Action<uint>? DlcInstalled;

        public SteamworksDlcApi(Func<bool>? isSteamInitialized = null)
        {
            _isSteamInitialized = isSteamInitialized ?? DefaultIsSteamInitialized;
            TryRegisterCallback();
        }

        public bool IsReady
        {
            get
            {
                if (_disposed)
                    return false;
                bool ready = _isSteamInitialized();
                if (ready && _dlcInstalledCallback == null)
                    TryRegisterCallback();
                return ready;
            }
        }

        public bool IsSubscribedApp(uint appId)
        {
            if (appId == 0u || !IsReady)
                return false;
            return SteamApps.BIsSubscribedApp(new AppId_t(appId));
        }

        public bool IsDlcInstalled(uint appId)
        {
            if (appId == 0u || !IsReady)
                return false;
            return SteamApps.BIsDlcInstalled(new AppId_t(appId));
        }

        public bool TryOpenStoreOverlay(uint appId)
        {
            if (appId == 0u || !IsReady)
                return false;
            if (!SteamUtils.IsOverlayEnabled())
                return false;
            SteamFriends.ActivateGameOverlayToStore(new AppId_t(appId), EOverlayToStoreFlag.k_EOverlayToStoreFlag_None);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _dlcInstalledCallback?.Dispose();
            _dlcInstalledCallback = null;
        }

        private void TryRegisterCallback()
        {
            if (_disposed || _dlcInstalledCallback != null || !_isSteamInitialized())
                return;

            try
            {
                _dlcInstalledCallback = Callback<DlcInstalled_t>.Create(OnDlcInstalled);
            }
            catch
            {
                _dlcInstalledCallback = null;
            }
        }

        private void OnDlcInstalled(DlcInstalled_t data)
        {
            if (_disposed)
                return;
            DlcInstalled?.Invoke(data.m_nAppID.m_AppId);
        }

        private static bool DefaultIsSteamInitialized()
        {
            try
            {
                return SteamAPI.IsSteamRunning() && SteamUser.BLoggedOn();
            }
            catch
            {
                return false;
            }
        }
    }
}
#endif
