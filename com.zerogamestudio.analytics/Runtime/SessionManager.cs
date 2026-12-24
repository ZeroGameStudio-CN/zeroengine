using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// Session 管理器 - 跟踪会话生命周期（幂等订阅、支持显式停止与移动暂停刷新）
    /// </summary>
    public class SessionManager
    {
        private const int FocusFlushPersistenceBudgetMs = 250;

        private static SessionManager _instance;
        public static SessionManager Instance => _instance ??= new SessionManager();

        private ZGSServerProvider _serverProvider;
        private bool _subscribed;

        internal bool IsSubscribed => _subscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            _instance?.StopSession();
            _instance = null;
        }

        /// <summary>
        /// 开始会话（重复调用不会重复注册应用生命周期回调）
        /// </summary>
        public void StartSession(ZGSServerProvider provider)
        {
            _serverProvider = provider;
            if (provider == null)
            {
                StopSession();
                return;
            }

            if (!_subscribed)
            {
                Application.quitting += OnApplicationQuit;
                Application.focusChanged += OnFocusChanged;
                _subscribed = true;
            }
        }

        /// <summary>
        /// 停止会话监听并解除生命周期回调
        /// </summary>
        public void StopSession()
        {
            if (_subscribed)
            {
                Application.quitting -= OnApplicationQuit;
                Application.focusChanged -= OnFocusChanged;
                _subscribed = false;
            }

            _serverProvider = null;
        }

        /// <summary>
        /// 移动端/主机切后台暂停时由生命周期宿主触发有界持久化刷新
        /// </summary>
        internal void HandleApplicationPause(bool paused)
        {
            if (!paused || _serverProvider == null)
                return;

            _serverProvider.FlushPersistence(FocusFlushPersistenceBudgetMs);
            _serverProvider.Flush();
        }

        /// <summary>
        /// 获取当前会话时长（秒）- 使用 SessionInfo.SessionDurationSeconds
        /// </summary>
        public int GetSessionDurationSeconds() => SessionInfo.SessionDurationSeconds;

        private void OnApplicationQuit()
        {
            ZGSServerProvider provider = _serverProvider;
            StopSession();
            provider?.EndSession(GetSessionDurationSeconds());
        }

        private void OnFocusChanged(bool hasFocus)
        {
            if (!hasFocus && _serverProvider != null)
            {
                _serverProvider.FlushPersistence(FocusFlushPersistenceBudgetMs);
                _serverProvider.Flush();
            }
        }
    }
}
